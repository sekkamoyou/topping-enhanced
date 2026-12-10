using ToppingEnhanced.App;
using ToppingEnhanced.Core.Dsp;
using Xunit;

namespace ToppingEnhanced.Core.Tests;

public sealed class DspMeteringTests
{
    [Fact]
    public void InteractiveStartupAndReconnectEnableMetersOnEachNewConnection()
    {
        using var first = new MockMixerBackend();
        var routing = new PlaybackRouting(first);
        var metering = new DspMetering(readOnly: false);

        Assert.Equal((true, null), metering.Refresh(routing, now: 10, newConnection: true, requested: false));
        Assert.Equal(1, first.MeterWriteCount);
        Assert.All(routing.ReadMeters().Channels, level => Assert.True(level.Left > DspMixerProtocol.MeterFloor));
        Assert.Equal((true, null), metering.Refresh(routing, now: 1300, newConnection: false, requested: false));
        Assert.Equal(1, first.MeterWriteCount);
        Assert.Equal(0, first.RouteWriteCount);

        using var second = new MockMixerBackend();
        Assert.Equal((true, null), metering.Refresh(new PlaybackRouting(second), now: 1301, newConnection: true, requested: false));
        Assert.Equal(1, second.MeterWriteCount);
    }

    [Fact]
    public void ReadOnlyStartupPollAndManualRequestNeverWrite()
    {
        using var backend = new MockMixerBackend();
        var routing = new PlaybackRouting(backend);
        var metering = new DspMetering(readOnly: true);

        Assert.Equal((false, null), metering.Refresh(routing, now: 10, newConnection: true, requested: false));
        Assert.Equal((false, null), metering.Refresh(routing, now: 20, newConnection: false, requested: true));
        Assert.Equal((false, null), metering.Refresh(routing, now: 1400, newConnection: false, requested: false));
        Assert.Equal(0, backend.MeterWriteCount);
        Assert.Equal(0, backend.RouteWriteCount);
    }

    [Fact]
    public void ExistingMeteringIsReadWithoutClaimingOwnership()
    {
        using var backend = new MockMixerBackend();
        backend.SetMetering(true);
        var routing = new PlaybackRouting(backend);

        Assert.Equal((true, null), new DspMetering(readOnly: true).Refresh(routing, 10, true, false));
        Assert.Equal((true, null), new DspMetering(readOnly: false).Refresh(routing, 10, true, false));
        Assert.Equal(1, backend.MeterWriteCount);
    }
}
