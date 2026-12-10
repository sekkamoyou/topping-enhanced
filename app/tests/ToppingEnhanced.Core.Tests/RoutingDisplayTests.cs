using ToppingEnhanced.Core.Dsp;
using ToppingEnhanced.Core.Endpoints;
using ToppingEnhanced.Core.Models;
using ToppingEnhanced.Core.Storage;
using Xunit;

namespace ToppingEnhanced.Core.Tests;

public sealed class RoutingDisplayTests
{
    [Fact]
    public void VirtualPlaybackAndCaptureDefaultToNumberedHardwareNames()
    {
        string[] playback = ["Virt Out 1/2", "Virt Out 3/4", "Virt Out 5/6", "Virt Out 7/8", "Virt Out 9/10", "Virt Out 11/12"];
        string[] capture = ["Virt In 1/2", "Virt In 3/4", "Virt In 5/6", "Virt In 7/8", "Virt In 9/10", "Virt In 11/12"];
        var channels = ChannelConfiguration.Default();
        Assert.Equal(playback, MixerState.Starter().Channels.Select(channel => channel.Label));
        Assert.Equal(playback, PlaybackState.Starter().Channels.Select(channel => channel.Name));
        for (int i = 0; i < playback.Length; i++)
        {
            Assert.Equal(playback[i], channels.EndpointName(EndpointKey.VirtualPlayback(i)));
            Assert.Equal(capture[i], channels.EndpointName(EndpointKey.VirtualCapture(i)));
            Assert.Equal(capture[i], RoutingDisplay.StreamEndpoint(i));
        }
    }

    [Fact]
    public void BadgesUseTheSelectedPairsAndPauseAnOverlappingLoopback()
    {
        var state = MixerState.Starter() with { MonitorOutputPair = 1, StreamOutputPair = 1 };
        var badges = RoutingDisplay.Badges(state, 1);

        Assert.Equal("Virt Out 3/4", RoutingDisplay.PlaybackEndpoint(1));
        Assert.Equal("Virt Out 11/12", RoutingDisplay.PlaybackEndpoint(5));
        Assert.Equal(new("MON → Playback 3/4", RouteActivity.Active), badges.Monitor);
        Assert.Equal(new("STR → Virt In 3/4 · MUTED", RouteActivity.Muted), badges.Stream);
        Assert.Equal(new("DIR ⏸ Paused", RouteActivity.Paused), badges.Direct);
        Assert.Equal("Monitor Bus → E2x2 OTG Playback 3/4 (DevOut 2/3)", RoutingDisplay.MonitorSummary(1));
        Assert.Equal("Stream Bus → Virt In 3/4 (VirtOut 2/3)", RoutingDisplay.StreamSummary(1));

        Assert.Equal(new("DIR → Virt In 3/4", RouteActivity.Active),
            RoutingDisplay.Badges(state with { StreamOutputPair = 0 }, 1).Direct);
        Assert.Null(RoutingDisplay.Badges(state, 0).Direct);
    }

    [Fact]
    public void FaderBottomIsZeroGainAndTheFiniteMinimumAndMuteStayDistinct()
    {
        var state = MixerState.Starter().WithFaderPosition(MixBus.Monitor, 0, DspMixerProtocol.FaderOffPosition);
        state.Validate();
        Assert.Equal(0u, state.Channels[0].Monitor.Gain);
        Assert.False(state.Channels[0].Monitor.Muted);
        Assert.Equal(new("MON → Playback 1/2 · OFF", RouteActivity.Off), RoutingDisplay.Badges(state, 0).Monitor);
        using var backend = new MockMixerBackend();
        var mixer = new MixerRouting(backend);
        mixer.Apply(state);
        Assert.True(mixer.Sync(state).Channels[0].Monitor.Off);

        var finite = state.WithFaderPosition(MixBus.Monitor, 0, 0);
        Assert.Equal(DspMixerProtocol.MinFaderDb, finite.Channels[0].Monitor.Db);
        Assert.True(finite.Channels[0].Monitor.Gain > 0);
        Assert.Equal(RouteActivity.Active, RoutingDisplay.Badges(finite, 0).Monitor.Activity);
        var mutedMaster = finite with { MonitorMaster = FaderState.Unity with { Muted = true } };
        Assert.Equal(RouteActivity.Muted, RoutingDisplay.Badges(mutedMaster, 0).Monitor.Activity);
    }

    [Fact]
    public void KernelMapUsesFreshWeightsAndShowsExactIndicesZeroesAndCrossRoutes()
    {
        using var backend = new MockMixerBackend();
        var mixer = new MixerRouting(backend);
        var state = MixerState.Starter() with { MonitorOutputPair = 1 };
        mixer.Apply(state);
        var firstSnapshot = mixer.ReadRouteWeights();
        var left = new MatrixRoute(new(ChannelGroup.Virtual, 2), new(ChannelGroup.Device, 2));
        var cross = new MatrixRoute(new(ChannelGroup.Virtual, 2), new(ChannelGroup.Device, 3));
        var external = new MatrixRoute(new(ChannelGroup.Virtual, 3), new(ChannelGroup.App, 8));
        backend.WriteRoutes([left, cross, external], [0, DspMixerProtocol.Unity, DspMixerProtocol.Unity]);
        var reread = mixer.ReadRouteWeights();
        Assert.Equal(360, reread.Length);
        Assert.Equal(0x00203A7Eu, Assert.Single(firstSnapshot, entry => entry.Route == left).Gain);
        Assert.Equal(0u, Assert.Single(reread, entry => entry.Route == left).Gain);

        var map = RoutingDisplay.KernelMap(state, reread);
        Assert.Equal(6, map.Length);
        var source = map[1];
        Assert.Equal("Virt Out 3/4", source.Name);
        var physical = Assert.Single(source.Destinations, entry => entry.Name == "Playback 3/4 [DevOut 2/3]");
        Assert.Equal(new("L 2 → L 2", "-∞ · 0x00000000"), physical.Channels[0]);
        Assert.Equal(new("R 3 → R 3", "-18 dB · 0x00203A7E"), physical.Channels[1]);
        Assert.Equal(new("L 2 → R 3", "0 dB · 0x01000000"), physical.Channels[2]);
        var stream = Assert.Single(source.Destinations, entry => entry.Name == "Virt In 1/2 [VirtOut 0/1]");
        Assert.All(stream.Channels, channel => Assert.Equal("-∞ · 0x00000000", channel.Level));
        Assert.Contains(source.Destinations, entry => entry.Name == "Virt In 3/4 [VirtOut 2/3]");
        var application = Assert.Single(source.Destinations, entry => entry.Name == "App Out 9/10 [AppOut 8/9]");
        Assert.Contains(new("R 3 → L 8", "0 dB · 0x01000000"), application.Channels);
    }
}
