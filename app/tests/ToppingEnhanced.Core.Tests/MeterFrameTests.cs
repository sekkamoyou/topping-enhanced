using ToppingEnhanced.App;
using ToppingEnhanced.Core.Hardware;
using ToppingEnhanced.Core.Models;
using ToppingEnhanced.Core.Storage;
using Xunit;

namespace ToppingEnhanced.Core.Tests;

public sealed class MeterFrameTests
{
    [Theory]
    [InlineData(true, false, 34, 65, true)]
    [InlineData(true, true, 34, 65, true)]
    [InlineData(false, true, 34, 65, true)]
    [InlineData(false, false, 250, 250, false)]
    public void OnlyBackgroundMixersWithoutDeckSkipMeterReads(bool visible, bool deck, int dsp, int hardware, bool sample) =>
        Assert.Equal((dsp, hardware, sample), MainWindow.Polling(visible, deck));

    [Fact]
    public void LedRowsMatchTheDisplayedPeakAndKeepStereoSidesIndependent()
    {
        Assert.Equal((0, 0), LedMeter.LitRows(-120, -56, true));
        Assert.Equal((1, 2), LedMeter.LitRows(-52, -51.99, true));
        Assert.Equal((14, 0), LedMeter.LitRows(12, -60, true));
        Assert.Equal((0, 14), LedMeter.LitRows(-60, 0, true));
        Assert.Equal((12, 0), LedMeter.LitRows(-10, -30, false));
        Assert.Equal(LedMeter.LitRows(-10, -30, false), LedMeter.LitRows(-75, -9, false));
    }

    [Fact]
    public void MeterChangesAndExpiryLeaveControlsAloneButHardwareChangesDoNot()
    {
        using var driver = new MockHardwareDriver();
        var values = new Dictionary<ushort, int> { [1] = 12, [2] = 0 };
        var workspace = new HardwareWorkspace("mix", [], [], [], values);
        var original = new HardwareSnapshot("mock", true, false, driver.Read(), workspace, values,
            new Dictionary<ushort, int> { [3] = -24 });
        var next = original with
        {
            Values = new Dictionary<ushort, int> { [2] = 0, [1] = 12 },
            Meters = new Dictionary<ushort, int> { [3] = -3 }
        };
        bool Same(HardwareSnapshot sample) => HardwareWorkspaceView.SameControls(original, sample);
        Assert.True(Same(next));
        Assert.True(Same(next with { Meters = new Dictionary<ushort, int>() }));
        Assert.False(Same(next with { Armed = true }));
        Assert.False(Same(next with { Connected = false }));
        Assert.False(Same(next with { DevicePath = "other" }));
        Assert.False(Same(next with { Driver = next.Driver with { SampleRate = 48000 } }));
        Assert.False(Same(next with { Workspace = workspace with { Name = "another" } }));
        Assert.False(Same(next with { Values = new Dictionary<ushort, int>(values) { [1] = 13 } }));
        Assert.False(Same(next with { Observed = new Dictionary<ushort, int> { [2] = 0 } }));
    }

    [Fact]
    public void ReuseRequiresTheSameEditsDeviceStateSlotsTopologyAndStreamConfirmation()
    {
        var config = ChannelConfiguration.Default(12);
        var baseline = config.Playback;
        var model = baseline with { StreamMix = baseline.StreamMix with { Enabled = true } };
        var plan = MainWindow.ExchangePlan.Prepare(null, model, baseline, config, 12, true, true);
        Assert.Same(plan, MainWindow.ExchangePlan.Prepare(plan, model, baseline, config, 12, true, true));
        Assert.True(plan.Changed);
        Assert.False(MainWindow.ExchangePlan.Prepare(plan, model, plan.Requested, config, 12, true, true).Changed);
        Assert.False(MainWindow.ExchangePlan.Prepare(plan, model, baseline, config, 12, false, true).Requested.StreamMix.Enabled);
        Assert.False(MainWindow.ExchangePlan.Prepare(plan, model, baseline, config, 12, true, false).Requested.StreamMix.Enabled);
        var moved = MainWindow.ExchangePlan.Prepare(plan, model.Move(0, 2), baseline, config, 12, true, true);
        Assert.Equal(2, moved.Requested.Channels[0].Bus);
        var sparse = config with { ActiveVirtualSlots = [1, 10] };
        var reduced = MainWindow.ExchangePlan.Prepare(plan, model, baseline, sparse, 12, true, true);
        Assert.True(reduced.Requested.Channels[0].Gain.Muted);
        var resized = MainWindow.ExchangePlan.Prepare(reduced, model, baseline, sparse, 6, true, true);
        Assert.Equal(new[] { 1, 10 }, resized.DesiredSlots);
        Assert.Equal(new[] { 1 }, resized.VisibleSlots);
        Assert.Equal(6, resized.Requested.Channels.Length);
    }
}
