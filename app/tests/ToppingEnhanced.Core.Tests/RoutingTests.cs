using ToppingEnhanced.Core.Dsp;
using ToppingEnhanced.Core.Models;
using ToppingEnhanced.Core.Storage;
using Xunit;

namespace ToppingEnhanced.Core.Tests;

public sealed class RoutingTests
{
    [Fact]
    public void LinkedFadersPreserveOffsetAtBothStops()
    {
        var channel = new ChannelState("Game", new(-18, false), new(-6, false), true, true);
        var raised = channel.WithLevel(MixBus.Monitor, 12);
        Assert.Equal(12, raised.Stream.Db - raised.Monitor.Db, 8);
        Assert.Equal(DspMixerProtocol.MaxFaderDb, raised.Stream.Db, 8);
        var lowered = channel.WithLevel(MixBus.Stream, -72);
        Assert.Equal(-72, lowered.Monitor.Db);
        Assert.Equal(-60, lowered.Stream.Db);
    }

    [Fact]
    public void MonitorStreamAndDirectLoopbacksRemainIndependent()
    {
        using var backend = new MockMixerBackend();
        var router = new MixerRouting(backend);
        var state = MixerState.Starter().Balanced();
        var game = state.Channels[1];
        state = state.WithChannel(1, game with { Monitor = game.Monitor with { Muted = true } });
        router.Apply(state);

        MatrixRoute monitor = Route(2, ChannelGroup.Device, 0);
        MatrixRoute stream = Route(2, ChannelGroup.Virtual, 0);
        MatrixRoute direct = Route(2, ChannelGroup.Virtual, 2);
        Assert.Equal([0, DspMixerProtocol.DbToGain(-6), DspMixerProtocol.Unity], backend.ReadRoutes([monitor, stream, direct]));
        int writes = backend.RouteWriteCount;
        router.Apply(state);
        Assert.Equal(writes, backend.RouteWriteCount);

        var shared = state with { StreamOutputPair = 1 };
        router.Apply(shared);
        Assert.Equal([0, DspMixerProtocol.DbToGain(-6)], backend.ReadRoutes([stream, direct]));
        var muted = shared.WithChannel(1, shared.Channels[1] with { Stream = new(-6, true) });
        router.Apply(muted);
        Assert.Equal(0u, backend.ReadRoutes([direct])[0]);
        router.Apply(state);
        Assert.Equal(DspMixerProtocol.Unity, backend.ReadRoutes([direct])[0]);
    }

    [Fact]
    public void MasterMovesRestorePreviousPairAndSyncDoesNotWrite()
    {
        using var backend = new MockMixerBackend();
        var router = new MixerRouting(backend);
        var first = MixerRouting.Address(ChannelGroup.Device, 0);
        var third = MixerRouting.Address(ChannelGroup.Device, 2);
        backend.WriteOutputs([first], [DspMixerProtocol.DbToGain(-9)]);
        var state = MixerState.Starter();
        router.Sync(state);
        Assert.Equal(0, backend.RouteWriteCount);
        var muted = state with { MonitorMaster = new(0, true) };
        router.Apply(muted);
        Assert.Equal(0u, backend.ReadOutputs([first])[0]);
        router.Apply(muted with { MonitorOutputPair = 1 });
        Assert.Equal([DspMixerProtocol.DbToGain(-9), 0], backend.ReadOutputs([first, third]));
    }

    [Fact]
    public void StateAndNamedPresetsRoundTripAndRejectPaths()
    {
        string root = Path.Combine(Path.GetTempPath(), "ToppingEnhancedTests-" + Guid.NewGuid().ToString("N"));
        try
        {
            var storage = new PresetStore(root);
            Assert.Null(storage.LoadState());
            var state = MixerState.Starter().Balanced();
            state = state.WithChannel(2, state.Channels[2] with { Label = "Voice chat", Linked = true });
            state = state.WithFaderPosition(MixBus.Monitor, 1, DspMixerProtocol.FaderOffPosition);
            storage.SaveState(state);
            storage.SavePreset("Session", state);
            storage.SavePreferences(new(true, false));
            Assert.Equal("Voice chat", storage.LoadState()!.Channels[2].Label);
            Assert.True(storage.LoadState()!.Channels[1].Monitor.Off);
            Assert.Equal(state.Channels, storage.LoadPreset("Session").Channels);
            Assert.Equal(["Session"], storage.ListPresets());
            Assert.True(storage.LoadPreferences().StartWithWindows);
            Assert.Throws<ArgumentException>(() => storage.SavePreset("../Escape", state));
            Assert.Throws<ArgumentException>(() => storage.SavePreset("CON.json", state));
        }
        finally { if (Path.Exists(root)) Directory.Delete(root, true); }
    }

    private static MatrixRoute Route(int source, ChannelGroup group, int output) =>
        new(MixerRouting.Address(ChannelGroup.Virtual, source), MixerRouting.Address(group, output));
}
