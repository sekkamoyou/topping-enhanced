using ToppingEnhanced.App;
using ToppingEnhanced.Core.Dsp;
using ToppingEnhanced.Core.Endpoints;
using ToppingEnhanced.Core.Models;
using ToppingEnhanced.Core.Storage;
using Xunit;

namespace ToppingEnhanced.Core.Tests;

public sealed class VirtualEndpointVisibilityTests
{
    private const string Instance = @"USB\VID_152A&PID_8756\TEST";

    [Fact]
    public async Task FreshConfigurationStartsWithPlaybackOnlyAndFirstLoopbackEnableUsesUnityGain()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var store = new ChannelConfigStore(directory.FullName);
            var fresh = store.Load();
            Assert.Equal(6, fresh.Playback.Channels.Length);
            var config = fresh.EnsurePairs(12);
            Assert.All(config.Playback.Channels, channel =>
            {
                Assert.False(channel.LoopbackEnabled);
                Assert.Equal(FaderState.Unity, channel.Loopback);
            });

            int[] active = config.VisibleSlots(12);
            Assert.Equal(new[] { 0, 1, 2, 3, 4, 5 }, active);
            using var backend = new MockMixerBackend(12);
            var routing = new PlaybackRouting(backend);
            var controller = new FakeController(12);
            var sync = Interactive(controller);
            var startup = routing.RestoreActiveLoopbacks(routing.Read(config.Playback), config.Playback, active);
            await sync.Schedule(Instance, startup, active, reconcileAll: true);
            foreach (int slot in Enumerable.Range(0, 12))
                AssertPair(controller, slot, render: slot < 6, capture: false);

            const int index = 5;
            var capture = EndpointKey.VirtualCapture(index);
            MatrixRoute[] direct = [
                new(new(ChannelGroup.Virtual, 10), new(ChannelGroup.Virtual, 10)),
                new(new(ChannelGroup.Virtual, 11), new(ChannelGroup.Virtual, 11))];
            Assert.Equal(new uint[] { 0, 0 }, backend.ReadRoutes(direct));
            var enabled = startup.WithChannel(index, startup.Channels[index] with { LoopbackEnabled = true });
            controller.Calls.Clear();
            controller.BeforeWrite = (key, visible) =>
            {
                Assert.Equal((capture, true), (key, visible));
                Assert.Equal(new[] { DspMixerProtocol.Unity, DspMixerProtocol.Unity }, backend.ReadRoutes(direct));
            };
            routing.ApplyChanges(startup, enabled);
            Assert.Equal(capture, Assert.Single(await sync.Schedule(Instance, enabled, active)));
            Assert.Equal((capture, true), Assert.Single(controller.Calls));

            store.Save(config.SaveActivePlayback(enabled));
            var saved = store.Load();
            Assert.True(saved.Playback.Channels[index].LoopbackEnabled);
            Assert.Equal(FaderState.Unity, saved.Playback.Channels[index].Loopback);
            string presetPath = Path.Combine(directory.FullName, "loopback.json");
            PortablePreset.Export(presetPath, saved);
            var imported = PortablePreset.Import(presetPath, fresh);
            Assert.Equal(saved.Playback.Channels.Select(channel => channel.LoopbackEnabled),
                imported.Playback.Channels.Select(channel => channel.LoopbackEnabled));
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public async Task StartupReconcilesSixActiveAndSixInactivePairsAndLeavesPhysicalEndpointsAlone()
    {
        var controller = new FakeController(12);
        for (int slot = 0; slot < 6; slot++) controller.SeedPair(slot, EndpointState.Disabled);
        var sync = Interactive(controller);
        var playback = WithLoopback(PlaybackState.Starter(12), [0, 2, 4, 8], enabled: true);
        int[] active = [0, 1, 2, 3, 4, 5];
        await sync.Schedule(Instance, playback, active);

        Assert.Equal(Instance, Assert.Single(controller.RequestedInstances));
        Assert.Equal(21, controller.Calls.Count);
        foreach (int slot in Enumerable.Range(0, 12))
            AssertPair(controller, slot, slot < 6, slot is 0 or 2 or 4);
        Assert.Equal(EndpointState.Active, controller.States[EndpointKey.Bus(0)]);
        Assert.Equal(EndpointState.Active, controller.States[EndpointKey.Analog]);
        Assert.Equal(EndpointState.Active, controller.States[EndpointKey.Loopback(0)]);

        controller.Calls.Clear();
        await sync.Schedule(Instance, playback, active);
        Assert.Empty(controller.Calls);
    }

    [Fact]
    public async Task RemoveMutesDspAndDisablesBothEndpointsAndAddingFindsThemEvenWhenDisabled()
    {
        var controller = new FakeController(12);
        var sync = Interactive(controller);
        using var backend = new MockMixerBackend(12);
        var routing = new PlaybackRouting(backend);
        var desired = ChannelConfiguration.Default().EnsurePairs(12);
        desired = desired.SaveActivePlayback(WithLoopback(desired.Playback, [2], enabled: true));
        await sync.Schedule(Instance, desired.Playback, desired.VisibleSlots(12));
        controller.Calls.Clear();
        var removed = desired.WithActiveSlot(desired.Playback, 2, false);
        Assert.True(removed.Playback.Channels[2].LoopbackEnabled);
        MatrixRoute route = new(new(ChannelGroup.Virtual, 4), new(ChannelGroup.Device, 0));
        backend.WriteRoutes([route], [DspMixerProtocol.Unity]);
        routing.MuteInactivePairs(removed.VisibleSlots(12));
        controller.BeforeWrite = (key, visible) =>
        {
            if (!visible && key.VirtualChannel == 2) Assert.Equal(0u, Assert.Single(backend.ReadRoutes([route])));
        };
        await sync.Schedule(Instance, removed.Playback, removed.VisibleSlots(12));
        Assert.Equal(2, controller.Calls.Count);
        AssertPair(controller, 2, render: false, capture: false);

        controller.Calls.Clear();
        var readded = removed.WithActiveSlot(removed.Playback, 2, true)
            .WithActiveSlot(removed.Playback, 6, true);
        await sync.Schedule(Instance, readded.Playback, readded.VisibleSlots(12));
        Assert.Equal(3, controller.Calls.Count);
        AssertPair(controller, 2, render: true, capture: true);
        AssertPair(controller, 6, render: true, capture: false);
    }

    [Fact]
    public async Task AccessDeniedDoesNotBlockTheAppOrChangeUnprovisionedSlots()
    {
        var controller = new FakeController(12) { SetResult = unchecked((int)0x80070005) };
        var desired = ChannelConfiguration.Default().EnsurePairs(12);
        desired = desired.WithActiveSlot(desired.Playback, 2, false);
        var playback = WithLoopback(desired.Playback.WithPairCount(6), [0, 1, 2, 3, 4, 5], enabled: true);
        await Interactive(controller).Schedule(Instance, playback, desired.VisibleSlots(6));
        Assert.Equal(new[] { 0, 1, 3, 4, 5 }, desired.VisibleSlots(6));
        Assert.Equal(2, controller.Calls.Count);
        Assert.All(controller.Calls, call => Assert.Equal(2, call.Key.VirtualChannel));
        AssertPair(controller, 2, render: true, capture: true);
        AssertPair(controller, 11, render: true, capture: true);
    }

    [Theory]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, true)]
    public async Task OfflineAndReadOnlyModesMakeNoVisibilityCalls(bool readOnly, bool preview, bool mock)
    {
        var controller = new FakeController(12);
        var sync = new VirtualEndpointVisibility(controller, readOnly, preview, mock);
        await sync.Schedule(Instance, PlaybackState.Starter(12), []);
        Assert.Empty(controller.RequestedInstances);
        Assert.Empty(controller.Calls);
    }

    [Fact]
    public async Task NewestSelectionWinsIfAnOlderWriteIsAlreadyInFlight()
    {
        var controller = new FakeController(1);
        var sync = Interactive(controller);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var finish = new ManualResetEventSlim();
        controller.BeforeWrite = (_, visible) =>
        {
            if (visible) return;
            started.TrySetResult();
            Assert.True(finish.Wait(TimeSpan.FromSeconds(5)));
        };
        var playback = WithLoopback(PlaybackState.Starter(1), [0], enabled: true);
        var old = sync.Schedule(Instance, playback, []);
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var latest = sync.Schedule(Instance, playback, [0]);
            finish.Set();
            await Task.WhenAll(old, latest);
            AssertPair(controller, 0, render: true, capture: true);
            Assert.Collection(controller.Calls,
                write => Assert.False(write.Visible), write => Assert.True(write.Visible));
        }
        finally { finish.Set(); }
    }

    [Fact]
    public async Task LoopbackOnlyTogglesCaptureAfterTheDspRouteChanges()
    {
        const int slot = 1;
        var controller = new FakeController(2);
        var sync = Interactive(controller);
        using var backend = new MockMixerBackend(2);
        var routing = new PlaybackRouting(backend);
        var capture = EndpointKey.VirtualCapture(slot);
        var enabled = WithLoopback(PlaybackState.Starter(2), [slot], enabled: true);
        var disabled = WithLoopback(enabled, [slot], enabled: false);
        int[] active = [0, 1];
        routing.ApplyChanges(disabled, enabled);
        await sync.Schedule(Instance, enabled, active);

        MatrixRoute[] direct = [
            new(new(ChannelGroup.Virtual, 2), new(ChannelGroup.Virtual, 2)),
            new(new(ChannelGroup.Virtual, 3), new(ChannelGroup.Virtual, 3))];
        controller.BeforeWrite = (key, visible) =>
        {
            Assert.Equal(capture, key);
            uint expected = visible ? enabled.Channels[slot].Loopback.Gain : 0;
            Assert.Equal(new[] { expected, expected }, backend.ReadRoutes(direct));
        };
        controller.Calls.Clear();
        routing.ApplyChanges(enabled, disabled);
        await sync.Schedule(Instance, disabled, active);
        Assert.Equal((capture, false), Assert.Single(controller.Calls));
        AssertPair(controller, slot, render: true, capture: false);

        controller.Calls.Clear();
        controller.States[EndpointKey.VirtualPlayback(slot)] = EndpointState.Disabled;
        routing.ApplyChanges(disabled, enabled);
        Assert.Equal(capture, Assert.Single(await sync.Schedule(Instance, enabled, active)));
        Assert.Equal((capture, true), Assert.Single(controller.Calls));
        AssertPair(controller, slot, render: false, capture: true);
    }

    [Fact]
    public async Task ReconnectAndPortablePresetUsePersistedActiveAndLoopbackSelections()
    {
        var controller = new FakeController(3);
        var sync = Interactive(controller);
        using var backend = new MockMixerBackend(3);
        var router = new PlaybackRouting(backend);
        var stock = WithLoopback(PlaybackState.Starter(3), [0, 1, 2], enabled: true);
        router.ApplyChanges(PlaybackState.Starter(3), stock);
        var saved = WithLoopback(stock, [0], enabled: false);
        var restored = router.RestoreActiveLoopbacks(router.Read(stock), saved, [0, 1]);
        Assert.False(router.Read(restored).Channels[0].LoopbackEnabled);
        Assert.True(router.Read(restored).Channels[1].LoopbackEnabled);
        await sync.Schedule(Instance, restored, [0, 1], reconcileAll: true);
        AssertPair(controller, 0, render: true, capture: false);
        AssertPair(controller, 1, render: true, capture: true);
        AssertPair(controller, 2, render: false, capture: false);

        var directory = Directory.CreateTempSubdirectory();
        try
        {
            string path = Path.Combine(directory.FullName, "portable.json");
            var preset = ChannelConfiguration.Default(3).SaveActivePlayback(saved) with { ActiveVirtualSlots = [0, 2] };
            PortablePreset.Export(path, preset);
            var imported = PortablePreset.Import(path, ChannelConfiguration.Default(3));
            await sync.Schedule(Instance, imported.Playback, imported.VisibleSlots(3), reconcileAll: true);
            AssertPair(controller, 0, render: true, capture: false);
            AssertPair(controller, 1, render: false, capture: false);
            AssertPair(controller, 2, render: true, capture: true);
        }
        finally { directory.Delete(recursive: true); }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SyncedCaptureNameSurvivesDisabledEndpointAndCanBeRetriedWithoutElevation(bool canRenameWhileDisabled)
    {
        var controller = new FakeController(1) { CanRenameWhileDisabled = canRenameWhileDisabled };
        var sync = Interactive(controller);
        var playback = PlaybackState.Starter(1);
        var render = EndpointKey.VirtualPlayback(0);
        var capture = EndpointKey.VirtualCapture(0);
        var renamer = new WindowsAudioEndpointRenamer(controller);
        await sync.Schedule(Instance, playback, [0]);

        var targets = EndpointNameEdit.Targets(render, "Game", inlineEdit: true);
        var config = EndpointNameEdit.Save(ChannelConfiguration.Default(1), targets, inlineEdit: true);
        var outcomes = await EndpointNameEdit.ApplyAsync(targets, (key, name) => renamer.RenameAsync(key, name));
        config = EndpointNameEdit.ClearApplied(config, outcomes);
        Assert.Equal(EndpointState.Disabled, controller.States[capture]);
        Assert.Equal("Game", controller.Names[render]);
        Assert.Equal("Game", config.EndpointName(capture));
        Assert.True(config.ApplyNameOnEnable(capture));
        Assert.Equal(!canRenameWhileDisabled, config.IsNamePending(capture));

        var enabled = WithLoopback(playback, [0], enabled: true);
        var enabledKey = Assert.Single(await sync.Schedule(Instance, enabled, [0]));
        Assert.Equal(capture, enabledKey);
        Assert.Equal(EndpointRenameResult.LiveOnly,
            await renamer.RenameAsync(enabledKey, config.EndpointName(enabledKey), allowElevation: false));
        Assert.Equal("Game", controller.Names[capture]);
    }

    private static PlaybackState WithLoopback(PlaybackState playback, int[] slots, bool enabled)
    {
        foreach (int slot in slots)
            playback = playback.WithChannel(slot, playback.Channels[slot] with { LoopbackEnabled = enabled, Loopback = new(-6, false) });
        return playback;
    }

    private static VirtualEndpointVisibility Interactive(FakeController controller) =>
        new(controller, readOnly: false, preview: false, mock: false);

    private static void AssertPair(FakeController controller, int slot, bool render, bool capture)
    {
        Assert.Equal(render ? EndpointState.Active : EndpointState.Disabled, controller.States[EndpointKey.VirtualPlayback(slot)]);
        Assert.Equal(capture ? EndpointState.Active : EndpointState.Disabled, controller.States[EndpointKey.VirtualCapture(slot)]);
    }

    private sealed class FakeController : IEndpointVisibilityController, IAudioEndpointAccess
    {
        public Dictionary<EndpointKey, EndpointState> States { get; } = new()
        {
            [EndpointKey.Bus(0)] = EndpointState.Active,
            [EndpointKey.Analog] = EndpointState.Active,
            [EndpointKey.Loopback(0)] = EndpointState.Active
        };
        public List<(EndpointKey Key, bool Visible)> Calls { get; } = [];
        public List<string> RequestedInstances { get; } = [];
        public int SetResult { get; init; }
        public bool IsElevated => false;
        public bool CanRenameWhileDisabled { get; init; }
        public Dictionary<EndpointKey, string> Names { get; } = [];
        public Action<EndpointKey, bool>? BeforeWrite { get; set; }

        public FakeController(int pairs)
        {
            for (int slot = 0; slot < pairs; slot++) SeedPair(slot, EndpointState.Active);
        }

        public void SeedPair(int slot, EndpointState state)
        {
            States[EndpointKey.VirtualPlayback(slot)] = state;
            States[EndpointKey.VirtualCapture(slot)] = state;
        }

        public IReadOnlyList<VirtualEndpointState> ReadVirtualEndpoints(string deviceInstance)
        {
            RequestedInstances.Add(deviceInstance);
            return States.Select(entry => new VirtualEndpointState(Fixture(entry.Key), entry.Value)).ToArray();
        }

        public int SetVisibility(AudioEndpoint endpoint, bool visible)
        {
            var key = endpoint.Key!.Value;
            BeforeWrite?.Invoke(key, visible);
            Calls.Add((key, visible));
            if (SetResult == 0) States[key] = visible ? EndpointState.Active : EndpointState.Disabled;
            return SetResult;
        }

        public IReadOnlyList<AudioEndpoint> ReadEndpoints() => States.Keys.Select(Fixture).ToArray();

        public EndpointWriteResult SetDescription(AudioEndpoint endpoint, string name)
        {
            var key = endpoint.Key!.Value;
            if (States[key] == EndpointState.Disabled && !CanRenameWhileDisabled)
                return new(unchecked((int)0x80070490));
            Names[key] = name;
            return new(0, 0);
        }

        public bool PersistDescription(AudioEndpoint endpoint, string name) => throw new InvalidOperationException("Unexpected registry write.");
        public Task<EndpointRenameResult> ElevateAsync(EndpointRenameCommand command) => throw new InvalidOperationException("Unexpected UAC.");

        private AudioEndpoint Fixture(EndpointKey key)
        {
            bool render = key.Flow == AudioFlow.Render;
            int index = key.VirtualChannel ?? key.Profile - 1;
            string id = $"{{0.0.{(render ? 0 : 1)}.00000000}}.{{11111111-1111-1111-1111-{key.Profile:000000000000}}}";
            string path = $@"{{2}}.\\?\tusbaudio_enum#vid_152a&pid_8756&ks#fixture#{{6994ad04-93ef-11d0-a3cc-00a0c9223196}}\pcm_{(render ? "out" : "in")}_01_{(key.VirtualChannel.HasValue ? "v" : "c")}_{index * 2:00}_{key.ProfileKey}_48000";
            return new(id, Names.GetValueOrDefault(key, key.HardwareLabel), null, null, null, @"{2}.TUSBAUDIO_ENUM\VID_152A&PID_8756&KS\fixture", path);
        }
    }
}
