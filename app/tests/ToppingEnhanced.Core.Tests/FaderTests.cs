using ToppingEnhanced.Core.Dsp;
using ToppingEnhanced.Core.Models;
using Xunit;

namespace ToppingEnhanced.Core.Tests;

public sealed class FaderTests
{
    [Theory]
    [InlineData(MixBus.Monitor)]
    [InlineData(MixBus.Stream)]
    public void MasterDragFromMinus18ThroughUnityReachesTheExactMax(MixBus bus)
    {
        var state = MixerState.Starter();
        foreach (double position in DragPositions())
        {
            state = state.WithFaderPosition(bus, null, position);
            state.Validate();
        }

        var master = bus == MixBus.Monitor ? state.MonitorMaster : state.StreamMaster;
        Assert.Equal(DspMixerProtocol.MaxFaderDb, master.Db);
        Assert.Equal(DspMixerProtocol.MaxGain, master.Gain);
        Assert.Equal(1, DspMixerProtocol.DbToSlider(master.Db));
    }

    [Fact]
    public void LinkedFadersStayWithinTheStopsAfterApplyingTheSharedDelta()
    {
        var state = MixerState.Starter();
        var first = state.Channels[0] with { Stream = new(-18, false), Linked = true };
        state = state.WithChannel(0, first).WithFaderPosition(MixBus.Monitor, 0, 1);
        state.Validate();
        Assert.Equal(DspMixerProtocol.MaxFaderDb, state.Channels[0].Monitor.Db);
        Assert.Equal(DspMixerProtocol.MaxFaderDb, state.Channels[0].Stream.Db);
    }

    [Fact]
    public async Task RapidMonitorDragKeepsRoutesAndMasterValidDuringMeterPolling()
    {
        using var backend = new MockMixerBackend();
        using var start = new Barrier(2);
        var router = new MixerRouting(backend);
        var initial = MixerState.Starter();
        backend.SetMetering(true);
        var route = new MatrixRoute(new(ChannelGroup.Virtual, 0), new(ChannelGroup.Device, 0));

        var poll = Task.Run(() =>
        {
            start.SignalAndWait();
            for (int i = 0; i < 256; i++)
            {
                var meters = router.ReadMeters(initial);
                Assert.Equal(6, meters.Inputs.Length);
                Assert.True(double.IsFinite(meters.Monitor.Left));
                Thread.Yield();
            }
        });
        var drag = Task.Run(() =>
        {
            var state = initial;
            start.SignalAndWait();
            foreach (double position in DragPositions())
            {
                state = state.WithFaderPosition(MixBus.Monitor, 0, position)
                    .WithFaderPosition(MixBus.Monitor, null, position);
                router.Apply(state);
                uint expected = DspMixerProtocol.DbToGain(DspMixerProtocol.SliderToDb(position));
                Assert.Equal(expected, backend.ReadRoutes([route])[0]);
                Assert.Equal(expected, backend.ReadOutputs([route.Output])[0]);
                Thread.Yield();
            }
        });

        await Task.WhenAll(drag, poll);
        Assert.Equal(DspMixerProtocol.MaxGain, backend.ReadRoutes([route])[0]);
        Assert.Equal(DspMixerProtocol.MaxGain, backend.ReadOutputs([route.Output])[0]);
        Assert.Equal(DspMixerProtocol.Unity, backend.ReadOutputs([new(ChannelGroup.Virtual, 0)])[0]);
    }

    private static IEnumerable<double> DragPositions()
    {
        double start = DspMixerProtocol.DbToSlider(-18);
        double unity = DspMixerProtocol.DbToSlider(0);
        for (int i = 0; i < 128; i++) yield return start + (unity - start) * i / 128;
        for (int i = 0; i < 128; i++) yield return unity + (1 - unity) * i / 128;
        yield return 1;
    }
}
