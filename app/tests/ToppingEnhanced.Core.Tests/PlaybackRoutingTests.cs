using ToppingEnhanced.Core.Dsp;
using ToppingEnhanced.Core.Models;
using ToppingEnhanced.Core.Storage;
using Xunit;
using static ToppingEnhanced.Core.Dsp.DspMixerProtocol;
using static ToppingEnhanced.Core.Dsp.MixerRouting;

namespace ToppingEnhanced.Core.Tests;

public sealed class PlaybackRoutingTests
{
    [Theory]
    [InlineData(12, 12, 6)]
    [InlineData(16, 16, 8)]
    [InlineData(24, 24, 12)]
    [InlineData(25, 23, 11)]
    [InlineData(26, 26, 12)]
    [InlineData(2, 3, 1)]
    public void DiscoveryUsesOnlyCompletePairsInBothDirections(int inputs, int outputs, int expected)
    {
        Assert.Equal(expected, VirtualChannels.Detect(inputs, outputs));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void DawModeClearsEveryVirtualCrosspointAndRelocatesTheStereoChannel(int bus)
    {
        using var backend = new MockMixerBackend();
        var router = new PlaybackRouting(backend);
        int fallback = bus == 0 ? 1 : 0;
        var physical = new[] { Route(1, 0, bus, 0), Route(1, 1, bus, 1), Route(5, 1, bus, 0) };
        var direct = PlaybackRouting.Passthrough(bus);
        var unrelatedApp = new MatrixRoute(Address(ChannelGroup.App, bus * 2), Address(ChannelGroup.Device, fallback * 2));
        backend.WriteRoutes([.. physical, .. direct, unrelatedApp], [Unity, Unity / 2, 1, Unity, Unity / 2, 99]);
        var before = PlaybackState.Starter().Move(1, bus);
        var active = before.SetDaw(bus, true);
        Assert.Equal(fallback, active.Channels[1].Bus);
        Assert.DoesNotContain(active.Channels, channel => channel.Bus == bus);
        Assert.Throws<InvalidOperationException>(() => active.Move(1, bus));
        Assert.Throws<InvalidOperationException>(() => active.WithChannel(1, active.Channels[1] with { Bus = bus }));
        router.ApplyChanges(before, active);
        Assert.All(backend.ReadRoutes(physical), gain => Assert.Equal(0u, gain));
        Assert.Equal([Unity, Unity / 2], backend.ReadRoutes([Route(1, 0, fallback, 0), Route(1, 1, fallback, 1)]));
        Assert.Equal([Unity, Unity, 99u], backend.ReadRoutes([.. direct, unrelatedApp]));
        Assert.True(router.ReadDawIsolation(active)[bus]);

        var muted = active.WithMaster(bus, FaderState.Unity with { Muted = true });
        router.ApplyChanges(active, muted);
        Assert.Equal([0u, 0u], backend.ReadOutputs(direct.Select(route => route.Output).ToArray()));
        Assert.Equal([Unity, Unity], backend.ReadRoutes(direct));
        var unlocked = muted.SetDaw(bus, false);
        router.ApplyChanges(muted, unlocked);
        Assert.Equal(bus, unlocked.Move(1, bus).Channels[1].Bus);
        Assert.Equal([Unity, Unity], backend.ReadRoutes(direct));
    }

    [Fact]
    public void SavedDawLockDetectsExternalLeakageWithNoStartupWrites()
    {
        using var backend = new MockMixerBackend();
        var router = new PlaybackRouting(backend);
        var saved = PlaybackState.Starter().SetDaw(3, true);
        var leaking = Route(1, 0, 3, 1);
        backend.WriteRoutes([leaking, .. PlaybackRouting.Passthrough(3)], [Unity, Unity, Unity]);
        var writes = backend.RouteWriteCount;
        var synced = router.Read(saved);
        Assert.True(synced.IsDaw(3));
        Assert.False(router.ReadDawIsolation(synced)[3]);
        Assert.Equal(writes, backend.RouteWriteCount);
        Assert.DoesNotContain(synced.Channels, channel => channel.Bus == 3);
        router.ApplyChanges(synced, synced, applyLayout: true);
        Assert.True(router.ReadDawIsolation(synced)[3]);
    }

    [Fact]
    public void IsolatedAndAliasedBusesRoundTripAndParkingWorksWhenAllAreLocked()
    {
        var start = PlaybackState.Starter();
        var renamed = start.SetAlias(3, "Cantabile 마이크");
        using var backend = new MockMixerBackend();
        new PlaybackRouting(backend).ApplyChanges(start, renamed);
        Assert.Equal(0, backend.RouteWriteCount);
        var allDaw = Enumerable.Range(0, PlaybackState.BusCount).Aggregate(renamed, (state, i) => state.SetDaw(i, true));
        Assert.All(allDaw.Channels, channel => Assert.Equal(-1, channel.Bus));
        var json = System.Text.Json.JsonSerializer.Serialize(ChannelConfiguration.Default() with { Playback = allDaw, HasLayout = true });
        var restored = System.Text.Json.JsonSerializer.Deserialize<ChannelConfiguration>(json)!;
        restored.Validate();
        Assert.True(restored.Playback.IsDaw(3));
        Assert.Equal("Cantabile 마이크", restored.Playback.BusSettings(3).Alias);
        Assert.Equal(-1, restored.Playback.VirtualDestination(0));
    }

    [Fact]
    public void OnlyInteractiveStartupEnablesMeteringOnTheConnection()
    {
        using var backend = new MockMixerBackend();
        var router = new PlaybackRouting(backend);
        Assert.False(router.RefreshMetering(enableIfDisabled: false));
        Assert.False(backend.ReadMetering());
        Assert.True(router.RefreshMetering(enableIfDisabled: true));
        Assert.True(backend.ReadMetering());
        Assert.True(router.RefreshMetering(enableIfDisabled: false));
    }

    [Fact]
    public void ConnectAndReconnectReadTheActualMatrixWithoutAnyWrites()
    {
        using var backend = new MockMixerBackend();
        var left = Route(2, 0, 3, 0);
        var right = Route(2, 1, 3, 1);
        backend.WriteRoutes([left, right], [Unity, Unity]);
        backend.WriteOutputs([Address(ChannelGroup.Device, 6), Address(ChannelGroup.Device, 7)], [Unity * 2, Unity * 2]);
        int originalWrites = backend.RouteWriteCount;

        var router = new PlaybackRouting(backend);
        var fallback = PlaybackState.Starter().Move(2, 1).Move(3, 2);
        var synced = router.Read(fallback);
        Assert.Equal(3, synced.Channels[2].Bus);
        Assert.Equal(FaderState.Unity, synced.Channels[2].Gain);
        Assert.Equal(2, synced.Channels[3].Bus);
        Assert.True(synced.Channels[3].Gain.Muted);
        Assert.Equal(6.0205999, synced.Masters[3].Db, precision: 6);
        var reconnected = new PlaybackRouting(backend);
        Assert.Equal(synced.Channels, reconnected.Read(fallback).Channels);
        Assert.False(backend.ReadMetering());
        Assert.Equal(originalWrites, backend.RouteWriteCount);
        Assert.Equal(new uint[] { Unity * 2, Unity * 2 }, backend.ReadOutputs([left.Output, right.Output]));
    }

    [Fact]
    public void MoveClearsAllOldPhysicalCrosspointsAndPreservesStereoAndUnrelatedRoutes()
    {
        using var backend = new MockMixerBackend();
        var oldLeft = Route(1, 0, 0, 0);
        var oldRight = Route(1, 1, 0, 1);
        var stray = Route(1, 0, 1, 1);
        var other = Route(4, 1, 1, 1);
        var loopback = new MatrixRoute(Address(ChannelGroup.Virtual, 2), Address(ChannelGroup.Virtual, 2));
        var capture = new MatrixRoute(Address(ChannelGroup.Virtual, 2), Address(ChannelGroup.Virtual, 4));
        backend.WriteRoutes([oldLeft, oldRight, stray, other, loopback, capture], [Unity, Unity / 2, 1, 24, 42, 91]);
        var router = new PlaybackRouting(backend);
        var before = router.Read(PlaybackState.Starter());
        router.ApplyChanges(before, before.Move(1, 3));
        Assert.Equal(new uint[] { 0, 0, 0, 24, 42, 91, Unity, Unity / 2 },
            backend.ReadRoutes([oldLeft, oldRight, stray, other, loopback, capture, Route(1, 0, 3, 0), Route(1, 1, 3, 1)]));
    }

    [Fact]
    public void IndividualLoopbackIncludesTheFirstChannelAndUsesItsOwnGainAndMute()
    {
        using var backend = new MockMixerBackend();
        var router = new PlaybackRouting(backend);
        var start = PlaybackState.Starter();
        var enabled = start.WithChannel(0, start.Channels[0] with { LoopbackEnabled = true, Loopback = new(3, false) });
        router.ApplyChanges(start, enabled);
        MatrixRoute[] addresses = [new(Address(ChannelGroup.Virtual, 0), Address(ChannelGroup.Virtual, 0)),
            new(Address(ChannelGroup.Virtual, 1), Address(ChannelGroup.Virtual, 1)), Route(0, 0, 0, 0)];
        Assert.Equal(new uint[] { DbToGain(3), DbToGain(3), 0 }, backend.ReadRoutes(addresses));
        var muted = enabled.WithChannel(0, enabled.Channels[0] with { Loopback = new(3, true) });
        router.ApplyChanges(enabled, muted);
        Assert.Equal(new uint[] { 0, 0, 0 }, backend.ReadRoutes(addresses));
        Assert.True(router.Read(muted).Channels[0].LoopbackEnabled);
    }

    [Theory]
    [InlineData(-100, MinFaderDb)]
    [InlineData(500, 12.041199826559248)]
    public void BusMasterSliderIsBoundedAndWritesOnlyItsStereoPair(double position, double expected)
    {
        using var backend = new MockMixerBackend();
        var router = new PlaybackRouting(backend);
        var before = PlaybackState.Starter();
        var next = PlaybackState.AtPosition(before.Masters[1], position);
        Assert.Equal(expected, next.Db, precision: 10);
        var after = before.WithMaster(1, next);
        after.Validate();
        router.ApplyChanges(before, after);
        var addresses = Enumerable.Range(0, 8).Select(i => Address(ChannelGroup.Device, i)).ToArray();
        Assert.Equal(new uint[] { Unity, Unity, next.Gain, next.Gain, Unity, Unity, Unity, Unity }, backend.ReadOutputs(addresses));
        Assert.Equal(0, backend.RouteWriteCount);
        Assert.Throws<InvalidDataException>(() => before.WithMaster(1, new(double.NaN, false)).Validate());
        Assert.Throws<InvalidDataException>(() => before.WithMaster(1, new(MaxFaderDb + 1, false)).Validate());
    }

    [Fact]
    public void NameChangesDoNotTouchDsp()
    {
        using var backend = new MockMixerBackend();
        var router = new PlaybackRouting(backend);
        var before = PlaybackState.Starter();
        router.ApplyChanges(before, before.WithChannel(0, before.Channels[0] with { Name = "Game / 音声" }));
        Assert.Equal(0, backend.RouteWriteCount);
        Assert.False(backend.ReadMetering());
    }

    [Fact]
    public void ApplyingPresetClearsSecondaryPhysicalRoutesEvenWhenTheLaneDoesNotChange()
    {
        using var backend = new MockMixerBackend();
        var primary = Route(2, 0, 0, 0);
        var secondary = Route(2, 0, 3, 0);
        backend.WriteRoutes([primary, secondary], [Unity, Unity / 2]);
        var router = new PlaybackRouting(backend);
        var before = router.Read(PlaybackState.Starter());
        router.ApplyChanges(before, before, applyLayout: true);
        Assert.Equal(new uint[] { Unity, 0 }, backend.ReadRoutes([primary, secondary]));
    }

    private static MatrixRoute Route(int inputPair, int inputSide, int bus, int outputSide) =>
        new(Address(ChannelGroup.Virtual, inputPair * 2 + inputSide), Address(ChannelGroup.Device, bus * 2 + outputSide));
}
