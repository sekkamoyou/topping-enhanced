using System.Text.Json.Nodes;
using ToppingEnhanced.Core.Dsp;
using ToppingEnhanced.Core.Endpoints;
using ToppingEnhanced.Core.Models;
using ToppingEnhanced.Core.Native;
using ToppingEnhanced.Core.Storage;
using Xunit;

namespace ToppingEnhanced.Core.Tests;

public sealed class StreamMixTests
{
    private static ChannelAddress Virtual(int channel) => new(ChannelGroup.Virtual, (byte)channel);
    private static MatrixRoute Send(int input, int output) => new(Virtual(input), Virtual(output));
    private static readonly ChannelAddress[] Master = [Virtual(24), Virtual(25)];
    private const uint Unity = DspMixerProtocol.Unity;

    [Theory]
    [InlineData(24, 26, true)]
    [InlineData(24, 24, false)]
    [InlineData(12, 12, false)]
    [InlineData(22, 26, false)]
    [InlineData(26, 26, false)]
    [InlineData(24, 25, false)]
    public void CapabilityRequiresExactCaptureOnlyTopology(int inputs, int outputs, bool available)
    {
        Assert.Equal(available, VirtualChannels.HasStreamMix(inputs, outputs));
        Assert.InRange(VirtualChannels.Detect(inputs, outputs), 1, 12);
    }

    [Theory]
    [InlineData(6)]
    [InlineData(12)]
    public void LegacyDriverRunsOrdinaryPairsAndNeverAccessesReservedOutput(int pairs)
    {
        using var driver = new ObservedBackend(new MockMixerBackend(pairs));
        var router = new PlaybackRouting(driver);
        var state = PlaybackState.Starter(pairs);
        Assert.False(state.StreamMix.Enabled);
        Assert.All(state.StreamMix.Sends, send => Assert.True(send.Muted));
        var preferred = state with { StreamMix = state.StreamMix.WithSend(0, FaderState.Unity) with { Enabled = true } };

        Assert.True(router.Read(preferred).StreamMix.Enabled);
        Assert.True(router.RestoreActiveLoopbacks(state, preferred, [0]).StreamMix.Enabled);
        router.ApplyChanges(state, preferred);
        router.MuteInactivePairs([0]);
        Assert.False(router.StreamMixAvailable);
        Assert.Equal(pairs, router.PairCount);
        Assert.Null(router.ReadMeters().StreamMix);
        Assert.Empty(driver.RouteWrites);
        Assert.Empty(driver.MasterWrites);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OptionalMeterRejectionFallsBackOncePerConnection(bool truncatedResponse)
    {
        using var driver = new ObservedBackend(new MockMixerBackend(12, streamMix: true))
        {
            MeterResponse = selectors =>
            {
                if (selectors.Count == 56 || truncatedResponse) return ObservedBackend.Levels(selectors.Take(56));
                throw new TusbAudioException("GetProperty", 0xEE000001);
            }
        };
        var router = new PlaybackRouting(driver);
        var fallback = router.ReadMeters();
        Assert.Equal(new[] { 58, 56 }, driver.MeterRequests);
        Assert.Null(fallback.StreamMix);
        Assert.True(router.StreamMixAvailable);
        Assert.Equal(12, fallback.Channels.Length);
        Assert.Equal(4, fallback.Buses.Length);
        Assert.Equal(12, fallback.Loopbacks.Length);
        Assert.Equal(new StereoLevel(-22, -23), fallback.Loopbacks[^1]);

        driver.MeterResponse = null;
        Assert.Null(router.ReadMeters().StreamMix);
        Assert.Equal(new[] { 58, 56, 56 }, driver.MeterRequests);
        Assert.Equal(new StereoLevel(-24, -25), new PlaybackRouting(driver).ReadMeters().StreamMix);
        Assert.Equal(new[] { 58, 56, 56, 58 }, driver.MeterRequests);
    }

    [Fact]
    public void MeterDisconnectPropagatesWithoutRetry()
    {
        var disconnect = new TusbAudioException("GetProperty", 0xEE000048);
        using var driver = new ObservedBackend(new MockMixerBackend(12, streamMix: true))
        {
            MeterResponse = _ => throw disconnect
        };
        var router = new PlaybackRouting(driver);
        Assert.Same(disconnect, Assert.Throws<TusbAudioException>(() => router.ReadMeters()));
        Assert.Equal(new[] { 58 }, driver.MeterRequests);
    }

    [Fact]
    public void OrdinaryMeterFailureStillPropagatesDuringAndAfterFallback()
    {
        var unavailable = new IOException("Meter property failed.");
        using var driver = new ObservedBackend(new MockMixerBackend(12, streamMix: true))
        {
            MeterResponse = selectors => selectors.Count == 58 ? throw new InvalidDataException() : throw unavailable
        };
        var router = new PlaybackRouting(driver);
        Assert.Same(unavailable, Assert.Throws<IOException>(() => router.ReadMeters()));
        Assert.Equal(new[] { 58, 56 }, driver.MeterRequests);

        driver.MeterResponse = selectors => selectors.Count == 58 ? throw new InvalidDataException() : ObservedBackend.Levels(selectors);
        Assert.Null(router.ReadMeters().StreamMix);
        Assert.Equal(new[] { 58, 56, 58, 56 }, driver.MeterRequests);

        driver.MeterResponse = _ => throw unavailable;
        Assert.Same(unavailable, Assert.Throws<IOException>(() => router.ReadMeters()));
        Assert.Equal(new[] { 58, 56, 58, 56, 56 }, driver.MeterRequests);
    }

    [Fact]
    public void StereoSendsUseOnlyTheReservedCaptureAndPreserveEveryLoopbackAndDawBus()
    {
        using var driver = new ObservedBackend(new MockMixerBackend(12, streamMix: true));
        var router = new PlaybackRouting(driver);
        var state = PlaybackState.Starter(12).SetDaw(3, true).WithMaster(0, new(-14, false));
        for (int i = 0; i < 12; i++)
            state = state.WithChannel(i, state.Channels[i] with { Gain = new(-19, true), LoopbackEnabled = true });
        router.ApplyChanges(state, state, restorePreset: true);
        var direct = Enumerable.Range(0, 24).Select(i => Send(i, i)).ToArray();
        var cross = Send(0, 25);
        var device = new MatrixRoute(new(ChannelGroup.Device, 0), Virtual(24));
        var app = new MatrixRoute(new(ChannelGroup.App, 0), Virtual(25));
        driver.WriteRoutes([cross, device, app], [Unity, Unity, Unity]);
        driver.RouteWrites.Clear();
        driver.MasterWrites.Clear();

        var mix = state.StreamMix.WithSend(0, new(-3, false)).WithSend(11, FaderState.Unity) with
        {
            Enabled = true, Master = new(-6, false)
        };
        var enabled = state with { StreamMix = mix };
        router.ApplyChanges(state, VirtualChannels.ForDriver(enabled, 12, Enumerable.Range(0, 12).ToArray()));

        Assert.True(router.StreamMixAvailable);
        Assert.Equal(12, router.PairCount);
        Assert.True(router.ReadDawIsolation(enabled)[3]);
        Assert.All(driver.ReadRoutes(direct), gain => Assert.Equal(Unity, gain));
        Assert.Equal(new uint[] { mix.Sends[0].Gain, mix.Sends[0].Gain, Unity, Unity, 0, 0, 0, 0 },
            driver.ReadRoutes([Send(0, 24), Send(1, 25), Send(22, 24), Send(23, 25), cross, device, app, Send(2, 24)]));
        Assert.All(driver.RouteWrites, route => Assert.Contains(route.Output, Master));
        Assert.Equal(Master, driver.MasterWrites);
        Assert.Equal(new[] { mix.Master.Gain, mix.Master.Gain }, driver.ReadOutputs(Master));
        var meters = router.ReadMeters();
        Assert.Equal(12, meters.Channels.Length);
        Assert.Equal(4, meters.Buses.Length);
        Assert.Equal(12, meters.Loopbacks.Length);
        Assert.Equal(new StereoLevel(-24, -25), meters.StreamMix);

        var muted = enabled with { StreamMix = mix with { Master = mix.Master with { Muted = true } } };
        router.ApplyChanges(enabled, muted);
        Assert.Equal(new uint[] { 0, 0 }, driver.ReadOutputs(Master));
        Assert.Equal(new[] { mix.Sends[0].Gain, Unity }, driver.ReadRoutes([Send(0, 24), Send(22, 24)]));

        var disabled = enabled with { StreamMix = mix with { Enabled = false } };
        router.ApplyChanges(muted, disabled);
        Assert.All(driver.ReadRoutes([Send(0, 24), Send(1, 25), Send(22, 24), Send(23, 25)]), gain => Assert.Equal(0u, gain));
        Assert.Equal(enabled.StreamMix.Sends, disabled.StreamMix.Sends);
        Assert.Equal(enabled.StreamMix.Master, disabled.StreamMix.Master);
    }

    [Fact]
    public void StartupAndReconnectClearStaleDisabledRoutesAndSuppressInactiveSendsWithoutForgettingThem()
    {
        using var driver = new ObservedBackend(new MockMixerBackend(12, streamMix: true));
        var router = new PlaybackRouting(driver);
        var state = PlaybackState.Starter(12);
        driver.WriteRoutes([Send(0, 24), Send(0, 25), Send(22, 24)], [Unity, Unity, Unity]);
        driver.RouteWrites.Clear();
        var read = router.Read(state);
        Assert.Empty(driver.RouteWrites);
        Assert.Empty(driver.MasterWrites);

        router.RestoreActiveLoopbacks(read, state, [0]);
        Assert.Equal(3, driver.RouteWrites.Count);
        driver.RouteWrites.Clear();
        router.RestoreActiveLoopbacks(read, state, [0]);
        Assert.Empty(driver.RouteWrites);
        Assert.Empty(driver.MasterWrites);

        var send = new FaderState(-7, false);
        var enabled = state with
        {
            StreamMix = state.StreamMix.WithSend(0, FaderState.Unity).WithSend(11, send) with { Enabled = true }
        };
        var restored = router.RestoreActiveLoopbacks(router.Read(enabled), enabled, [0]);
        Assert.Equal(send, restored.StreamMix.Sends[11]);
        Assert.Equal(new uint[] { Unity, 0 }, driver.ReadRoutes([Send(0, 24), Send(22, 24)]));
        var inactive = VirtualChannels.ForDriver(restored, 12, [0]);
        Assert.Equal(send with { Muted = true }, inactive.StreamMix.Sends[11]);
        router.ApplyChanges(inactive, VirtualChannels.ForDriver(restored, 12, [0, 11]));
        Assert.Equal(send.Gain, driver.ReadRoutes([Send(22, 24)])[0]);

        router.MuteInactivePairs([0]);
        Assert.Equal(new uint[] { Unity, 0 }, driver.ReadRoutes([Send(0, 24), Send(22, 24)]));
        Assert.Equal(send, restored.StreamMix.Sends[11]);
    }

    [Fact]
    public void ConfigAndPresetPreservePreferencesAndDormantSendsAcrossResizingAndLegacyLoads()
    {
        var directory = Directory.CreateTempSubdirectory("ToppingStreamMix-");
        try
        {
            var store = new ChannelConfigStore(directory.FullName);
            var config = ChannelConfiguration.Default(12) with { ActiveVirtualSlots = [0, 11] };
            var mix = config.Playback.StreamMix.WithSend(11, new(-5, false)) with { Enabled = true, Master = new(-12, true) };
            config = config.SaveActivePlayback(config.Playback with { StreamMix = mix });
            store.Save(config.SaveActivePlayback(config.Playback.WithPairCount(6)));
            var saved = store.Load();
            Assert.True(saved.Playback.StreamMix.Enabled);
            Assert.Equal(mix.Master, saved.Playback.StreamMix.Master);
            Assert.Equal(mix.Sends, saved.Playback.StreamMix.Sends);
            Assert.Equal(new[] { 0, 11 }, saved.VisibleSlots(12));
            Assert.All(saved.Playback.WithPairCount(6).WithPairCount(12).StreamMix.Sends, send => Assert.True(send.Muted));

            string preset = Path.Combine(directory.FullName, "preset.json");
            PortablePreset.Export(preset, saved);
            var restored = PortablePreset.Import(preset, ChannelConfiguration.Default());
            Assert.True(restored.Playback.StreamMix.Enabled);
            Assert.Equal(mix.Master, restored.Playback.StreamMix.Master);
            Assert.Equal(mix.Sends, restored.Playback.StreamMix.Sends);
            Assert.DoesNotContain(EndpointKey.StreamMix, PortablePreset.KeysFor(12));
            var profile = JsonNode.Parse(File.ReadAllText(preset))!.AsObject();
            Assert.IsType<JsonArray>(profile["streamMix"]!["sends"]).RemoveAt(11);
            File.WriteAllText(preset, profile.ToJsonString());
            Assert.Throws<InvalidDataException>(() => PortablePreset.Import(preset, config));

            profile["version"] = 2;
            profile.Remove("streamMix");
            File.WriteAllText(preset, profile.ToJsonString());
            var oldPreset = PortablePreset.Import(preset, config).Playback.StreamMix;
            Assert.False(oldPreset.Enabled);
            Assert.All(oldPreset.Sends, send => Assert.True(send.Muted));

            string configFile = Path.Combine(directory.FullName, "channel-config.json");
            var oldConfig = JsonNode.Parse(File.ReadAllText(configFile))!;
            oldConfig["Playback"]!.AsObject().Remove("StreamMix");
            File.WriteAllText(configFile, oldConfig.ToJsonString());
            var legacy = store.Load().Playback.StreamMix;
            Assert.False(legacy.Enabled);
            Assert.Equal(12, legacy.Sends.Length);
            Assert.All(legacy.Sends, send => Assert.True(send.Muted));
            oldConfig["Playback"]!["StreamMix"] = null;
            File.WriteAllText(configFile, oldConfig.ToJsonString());
            Assert.Throws<InvalidDataException>(() => store.Load());
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public async Task ReservedCaptureIdentityIsVisibleIndependentlyAndNeverRenameable()
    {
        const string captureId = "{0.0.1.00000000}.{11111111-1111-4111-8111-111111111111}";
        const string instance = @"{1}.TUSBAUDIO_ENUM\VID_152A&PID_8756&KS\MOCK_UNIT";
        const string pin = @"{2}.\\?\tusbaudio_enum#vid_152a&pid_8756&ks#MOCK_UNIT#{6994ad04-93ef-11d0-a3cc-00a0c9223196}\pcm_in_01_v_24_sd18_48000";
        var endpoint = new AudioEndpoint(captureId, "Reserved", null, null, null, instance, pin);
        var key = EndpointKey.StreamMix;
        Assert.Equal(key, endpoint.Key);
        Assert.Equal("rec/sd18", key.StorageKey);
        Assert.Equal("Stream Mix", endpoint.DisplayName);
        Assert.Null(key.VirtualChannel);
        Assert.False(EndpointKey.VirtualCapture(12).IsValid);
        Assert.Null(AudioEndpointMatcher.Match(captureId, instance, pin.Replace("_24_", "_22_")));
        Assert.False(EndpointRenameCommand.TryParse(["--rename-endpoint", captureId, "Other", "--sd-key", "sd18"], out _));
        var renamer = new WindowsAudioEndpointRenamer(new ReservedEndpointAccess(endpoint));
        Assert.Empty(renamer.ReadEndpoints());
        Assert.Equal(EndpointRenameResult.InvalidCommand, await renamer.RenameAsync(key, "Other"));
        Assert.Equal(EndpointRenameResult.NotFound, renamer.RunHelper(new(captureId, "Other", null)));

        var configuration = ChannelConfiguration.Default(12);
        Assert.Same(configuration, configuration.WithLiveName(key, "Other"));
        Assert.Throws<ArgumentException>(() => configuration.WithLocalName(key, "Other"));
        var playback = configuration.Playback;
        Assert.DoesNotContain(key, VirtualEndpointTargets.ForPlayback(playback, [], streamMixEnabled: true));
        Assert.False(VirtualEndpointTargets.ForPlayback(playback, [0], streamMixAvailable: true)[key]);
        var targets = VirtualEndpointTargets.ForPlayback(playback, [], streamMixEnabled: true, streamMixAvailable: true);
        Assert.Equal(25, targets.Count);
        Assert.True(targets[key]);
        Assert.All(targets.Where(target => target.Key != key), target => Assert.False(target.Value));
    }

    private sealed class ReservedEndpointAccess(AudioEndpoint endpoint) : IAudioEndpointAccess
    {
        public bool IsElevated => true;
        public IReadOnlyList<AudioEndpoint> ReadEndpoints() => [endpoint];
        public EndpointWriteResult SetDescription(AudioEndpoint target, string name) => throw new InvalidOperationException();
        public bool PersistDescription(AudioEndpoint target, string name) => throw new InvalidOperationException();
        public Task<EndpointRenameResult> ElevateAsync(EndpointRenameCommand command) => throw new InvalidOperationException();
    }

    [Fact]
    public void SparseLaneMovesReadOneBatchAndMapsStillReflectExternalChanges()
    {
        using var driver = new ObservedBackend(new MockMixerBackend());
        var routing = new PlaybackRouting(driver);
        var before = PlaybackState.Starter();
        MatrixRoute Lane(int input, int output) => new(Virtual(input), new(ChannelGroup.Device, (byte)output));
        driver.WriteRoutes([Lane(0, 0), Lane(1, 1), Lane(6, 0), Lane(7, 1)], [1, 2, 3, 4]);
        var after = before.Move(0, 1).Move(3, 2);
        routing.ApplyChanges(before, after);
        Assert.Equal(new[] { 4 }, driver.RouteReads);
        Assert.Equal(new uint[] { 1, 2, 3, 4 }, driver.ReadRoutes([Lane(0, 2), Lane(1, 3), Lane(6, 4), Lane(7, 5)]));
        Assert.Contains(routing.ReadMap(), w => w.Route == Lane(0, 2) && w.Gain == 1);
        driver.WriteRoutes([Lane(0, 2)], [0]);
        Assert.DoesNotContain(routing.ReadMap(), w => w.Route == Lane(0, 2));
    }

    private sealed class ObservedBackend(MockMixerBackend inner) : IMixerBackend
    {
        public string InstanceId => inner.InstanceId;
        public string DriverVersion => inner.DriverVersion;
        public ulong ProtocolVersion => inner.ProtocolVersion;
        public MixerCounts Counts => inner.Counts;
        public List<int> RouteReads { get; } = [];
        public List<MatrixRoute> RouteWrites { get; } = [];
        public List<ChannelAddress> MasterWrites { get; } = [];
        public List<int> MeterRequests { get; } = [];
        public Func<IReadOnlyList<MeterAddress>, double[]>? MeterResponse { get; set; }

        public uint[] ReadRoutes(IReadOnlyList<MatrixRoute> routes)
        {
            Check(routes.Select(route => route.Input), output: false);
            Check(routes.Select(route => route.Output), output: true);
            RouteReads.Add(routes.Count);
            return inner.ReadRoutes(routes);
        }

        public void WriteRoutes(IReadOnlyList<MatrixRoute> routes, IReadOnlyList<uint> gains)
        {
            Check(routes.Select(route => route.Input), output: false);
            Check(routes.Select(route => route.Output), output: true);
            RouteWrites.AddRange(routes);
            inner.WriteRoutes(routes, gains);
        }

        public uint[] ReadOutputs(IReadOnlyList<ChannelAddress> outputs)
        {
            Check(outputs, output: true);
            return inner.ReadOutputs(outputs);
        }

        public void WriteOutputs(IReadOnlyList<ChannelAddress> outputs, IReadOnlyList<uint> gains)
        {
            Check(outputs, output: true);
            MasterWrites.AddRange(outputs);
            inner.WriteOutputs(outputs, gains);
        }

        public bool ReadMetering() => inner.ReadMetering();
        public void SetMetering(bool enabled) => inner.SetMetering(enabled);
        public double[] ReadMeters(IReadOnlyList<MeterAddress> addresses)
        {
            Check(addresses.Where(meter => meter.Output).Select(meter => meter.Channel), output: true);
            Check(addresses.Where(meter => !meter.Output).Select(meter => meter.Channel), output: false);
            MeterRequests.Add(addresses.Count);
            return MeterResponse?.Invoke(addresses) ?? Levels(addresses);
        }

        public static double[] Levels(IEnumerable<MeterAddress> addresses) =>
            addresses.Select(meter => -(double)meter.Channel.Index).ToArray();

        private void Check(IEnumerable<ChannelAddress> addresses, bool output) => Assert.All(
            addresses.Where(address => address.Group == ChannelGroup.Virtual),
            address => Assert.InRange<int>(address.Index, 0, (output ? Counts.VirtOut : Counts.VirtIn) - 1));

        public void Dispose() => inner.Dispose();
    }
}
