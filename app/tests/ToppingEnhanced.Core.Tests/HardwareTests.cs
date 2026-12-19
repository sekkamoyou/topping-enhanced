using System.Text.Json;
using ToppingEnhanced.App;
using ToppingEnhanced.Core.Hardware;
using Xunit;
using static ToppingEnhanced.Core.Hardware.E2x2OtgHidProtocol;

namespace ToppingEnhanced.Core.Tests;

public sealed class HardwareTests
{
    [Fact]
    public async Task ReadOnlyConnectionRejectsArmingAndHardwareWrites()
    {
        var hid = new MockHidTransport();
        await using var device = new ToppingE2x2OtgHardwareBackend(hid, new MockHardwareDriver(), readOnly: true);
        await device.RefreshAsync();
        Assert.Throws<InvalidOperationException>(() => device.Arm(true));
        await Assert.ThrowsAsync<InvalidOperationException>(() => device.EditAsync(
            new(HardwareSection.Output, HardwareField.PhoneGain, 1)).AsTask());
        Assert.False(device.Read().Armed);
        Assert.Empty(hid.Writes);
    }

    [Theory]
    [InlineData(HardwareInput.Analog1, HardwareInputSwitch.Phantom, 0x2102, "0022332001012102000000010000667700")]
    [InlineData(HardwareInput.Analog2, HardwareInputSwitch.Phantom, 0x2302, "0022332001012302000000010000667700")]
    [InlineData(HardwareInput.Analog1, HardwareInputSwitch.Instrument, 0x2103, "0022332001012103000000010000667700")]
    [InlineData(HardwareInput.Analog2, HardwareInputSwitch.Instrument, 0x2303, "0022332001012303000000010000667700")]
    [InlineData(HardwareInput.Analog1, HardwareInputSwitch.Monitor, 0x2101, "0022332001012101000000010000667700")]
    [InlineData(HardwareInput.Mobile, HardwareInputSwitch.Monitor, 0x2201, "0022332001012201000000010000667700")]
    [InlineData(HardwareInput.Analog2, HardwareInputSwitch.Monitor, 0x2301, "0022332001012301000000010000667700")]
    public void InputSwitchesHaveExactWireBytes(HardwareInput input, HardwareInputSwitch control, int id, string bytes)
    {
        ushort selector = InputSwitch(input, control);
        Assert.Equal(id, selector);
        Assert.Equal(bytes, Convert.ToHexString(Encode(new(selector, 1))));
    }

    [Fact]
    public void GainUsesSignedVendorCoefficientsAndPanIsPerDestination()
    {
        Assert.Equal(UnityGain, LinearGain(0));
        Assert.Equal(-UnityGain, LinearGain(0, phase: true));
        Assert.Equal(0, LinearGain(OffDb));
        Assert.Equal(33554400, MatrixGain(0, 100, 0, 0, false));
        Assert.Equal(335544 * 25, MatrixGain(0, 75, 1, 0, false));
        Assert.Equal(-335544 * 75, MatrixGain(0, 75, 1, 1, true));
        Assert.Equal("0022332001012305FE0000000000667700",
            Convert.ToHexString(Encode(new(InputGain(HardwareInput.Analog2), LinearGain(0, true)))));
        Assert.Throws<ArgumentOutOfRangeException>(() => InputSwitch(HardwareInput.Mobile, HardwareInputSwitch.Phantom));
        Assert.Throws<ArgumentOutOfRangeException>(() => InputSwitch(HardwareInput.Mobile, HardwareInputSwitch.Instrument));
    }

    [Fact]
    public void EveryMatrixAddressIsUniqueAndMatchesBothLanesOfAllFourBuses()
    {
        var all = new HashSet<ushort>();
        for (int bus = 0; bus < 4; bus++)
        for (int source = 0; source < 6; source++)
        for (int lane = 0; lane < 2; lane++)
        for (int destination = 0; destination < 2; destination++)
        {
            var id = MixGain(bus, source, lane, destination);
            Assert.Equal(((0x61 + bus * 2 + destination) << 8) | (source * 2 + lane + 1), id);
            Assert.True(all.Add(id));
        }
        Assert.Equal(96, all.Count);
    }

    [Theory]
    [InlineData(HardwareOutput.Main, 0x3501, 0x3103, 0x3203)]
    [InlineData(HardwareOutput.Mobile, 0x3601, 0x3303, 0x3403)]
    [InlineData(HardwareOutput.Loopback12, 0x5701, 0x5103, 0x5203)]
    [InlineData(HardwareOutput.Loopback34, 0x5801, 0x5303, 0x5403)]
    [InlineData(HardwareOutput.Loopback56, 0x5901, 0x5503, 0x5603)]
    public async Task OutputSourceLinkedFaderAndMuteAreExplicitAndScoped(HardwareOutput output, int sourceId, int left, int right)
    {
        var hid = new MockHidTransport();
        await using var backend = new ToppingE2x2OtgHardwareBackend(hid, new MockHardwareDriver());
        backend.Import(Workspace());
        backend.Arm(true);
        int index = (int)output;
        await backend.EditAsync(new(HardwareSection.Output, HardwareField.Source, 12, index));
        Assert.Equal(new HidMessage((ushort)sourceId, 12), Assert.Single(Decode(hid.Writes)));
        await backend.EditAsync(new(HardwareSection.Output, HardwareField.Link, 1, index));
        int gainStart = IsLoopbackOutput(output) ? 1 : 3;
        Assert.Equal(gainStart, hid.Writes.Length);
        if (!IsLoopbackOutput(output))
            Assert.Equal(new HidMessage[] { new((ushort)left, UnityGain), new((ushort)right, UnityGain) },
                Decode(hid.Writes).Skip(1));
        await backend.EditAsync(new(HardwareSection.Output, HardwareField.Level, -6, index));
        await backend.EditAsync(new(HardwareSection.Output, HardwareField.Mute, 1, index));
        await backend.EditAsync(new(HardwareSection.Output, HardwareField.Mute, 0, index));
        Assert.Equal(
            [new((ushort)left, LinearGain(-6)), new((ushort)right, LinearGain(-6)), new((ushort)left, 0), new((ushort)right, 0),
             new((ushort)left, LinearGain(-6)), new((ushort)right, LinearGain(-6))],
            Decode(hid.Writes).Skip(gainStart));
    }

    [Fact]
    public async Task GuardAndPhantomConfirmationPreventWritesOnConnectImportArmAndReconnect()
    {
        var hid = new MockHidTransport();
        await using var backend = new ToppingE2x2OtgHardwareBackend(hid, new MockHardwareDriver());
        var edit = new HardwareEdit(HardwareSection.Input, HardwareField.Phantom, 1, (int)HardwareInput.Analog2);
        await backend.RefreshAsync();
        backend.Import(Workspace());
        Assert.Empty(hid.Writes);
        await Assert.ThrowsAsync<InvalidOperationException>(() => backend.EditAsync(edit with { Confirmed = true }).AsTask());
        backend.Arm(true);
        await Assert.ThrowsAsync<InvalidOperationException>(() => backend.EditAsync(edit).AsTask());
        Assert.Empty(hid.Writes);
        await backend.EditAsync(edit with { Confirmed = true });
        Assert.Equal(new HidMessage(0x2302, 1), Assert.Single(Decode(hid.Writes)));
        hid.Disconnect();
        await WaitFor(() => !backend.Read().Connected);
        Assert.False(backend.Read().Armed);
        var next = new MockHidTransport();
        await using var reconnected = new ToppingE2x2OtgHardwareBackend(next, new MockHardwareDriver());
        Assert.False(reconnected.Read().Armed);
        Assert.Empty(next.Writes);
    }

    [Fact]
    public async Task InputMuteSoloPhaseAndAuxiliaryControlsHaveCorrectScope()
    {
        var hid = new MockHidTransport();
        await using var backend = new ToppingE2x2OtgHardwareBackend(hid, new MockHardwareDriver());
        backend.Import(Workspace());
        backend.Arm(true);
        await backend.EditAsync(new(HardwareSection.Input, HardwareField.Monitor, 1, (int)HardwareInput.Mobile));
        await backend.EditAsync(new(HardwareSection.Input, HardwareField.Instrument, 1, (int)HardwareInput.Analog1));
        await backend.EditAsync(new(HardwareSection.Input, HardwareField.Phase, 1, (int)HardwareInput.Analog2));
        await backend.EditAsync(new(HardwareSection.Input, HardwareField.Solo, 1, (int)HardwareInput.Mobile));
        await backend.EditAsync(new(HardwareSection.Input, HardwareField.Solo, 0, (int)HardwareInput.Mobile));
        await backend.EditAsync(new(HardwareSection.Input, HardwareField.Mute, 1, (int)HardwareInput.Analog1));
        await backend.EditAsync(new(HardwareSection.Output, HardwareField.PhoneGain, 1));
        await backend.EditAsync(new(HardwareSection.Output, HardwareField.Headphones, 0));
        await backend.EditAsync(new(HardwareSection.Output, HardwareField.LineOut, 1));
        await backend.EditAsync(new(HardwareSection.Output, HardwareField.Aux, 0));
        Assert.Equal([new(0x2201, 1), new(0x2103, 1), new(0x2305, -UnityGain), new(0x2105, 0), new(0x2305, 0),
            new(0x2105, UnityGain), new(0x2305, -UnityGain), new(0x2105, 0), new(0x3502, 1),
            new(0x3701, 0), new(0x3703, 1), new(0x3705, 0)], Decode(hid.Writes));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task MixEditsOnlyEmitChangedCoefficientsOnSelectedBus(int bus)
    {
        var hid = new MockHidTransport();
        await using var backend = new ToppingE2x2OtgHardwareBackend(hid, new MockHardwareDriver());
        backend.Import(Workspace());
        backend.Arm(true);
        var address = new HardwareEdit(HardwareSection.Mix, HardwareField.Pan, 60, Index: 2, Side: 0, Bus: bus);
        await backend.EditAsync(address);
        ushort left = MixGain(bus, 2, 0, 0), right = MixGain(bus, 2, 0, 1);
        Assert.Equal([new(left, MatrixGain(0, 60, 0, 0, false)), new(right, MatrixGain(0, 60, 0, 1, false))], Decode(hid.Writes));
        await backend.EditAsync(address with { Field = HardwareField.Phase, Value = 1 });
        await backend.EditAsync(address with { Field = HardwareField.Mute, Value = 1 });
        Assert.Equal([new(left, 0), new(right, 0)], Decode(hid.Writes).TakeLast(2));
        int before = hid.Writes.Length;
        await backend.EditAsync(address with { Field = HardwareField.Solo, Value = 1 });
        var affected = Decode(hid.Writes).Skip(before).ToArray();
        Assert.All(affected, packet => Assert.Contains(packet.Selector >> 8, new[] { 0x61 + bus * 2, 0x62 + bus * 2 }));
        Assert.Equal(11, affected.Length);
        await backend.EditAsync(address with { Field = HardwareField.Link, Value = 1 });
        int afterLink = hid.Writes.Length;
        Assert.Equal(before + affected.Length, afterLink);
        await backend.EditAsync(address with { Field = HardwareField.Level, Value = -8 });
        Assert.Equal(-8, backend.Read().Workspace!.Mixes[bus][2].Right.Db);
        Assert.Equal(-8, backend.Read().Workspace!.Mixes[bus][2].Left.Db);
    }

    [Fact]
    public async Task DawShortcutsRequireArmingAndMixMuteWinsOverSolo()
    {
        var hid = new MockHidTransport();
        await using var hardware = new ToppingE2x2OtgHardwareBackend(hid, new MockHardwareDriver());
        hardware.Import(Workspace());
        var loopback = new HardwareEdit(HardwareSection.Output, HardwareField.Source, 10, Index: (int)HardwareOutput.Loopback56);
        var monitor = new HardwareEdit(HardwareSection.Mix, HardwareField.Mute, 1, Index: 5, Side: -1, Bus: 0);
        await Assert.ThrowsAsync<InvalidOperationException>(() => hardware.EditAsync(loopback).AsTask());
        await Assert.ThrowsAsync<InvalidOperationException>(() => hardware.EditAsync(monitor).AsTask());
        Assert.Empty(hid.Writes);

        hardware.Arm(true);
        await hardware.EditAsync(loopback);
        Assert.Equal(new HidMessage(OutputSource(HardwareOutput.Loopback56), 10), Assert.Single(Decode(hid.Writes)));
        await hardware.EditAsync(monitor with { Field = HardwareField.Solo });
        Assert.True(HardwareStereo.Passes(hardware.Read().Workspace!.Mixes[0], 5));
        await hardware.EditAsync(monitor);
        var mute = Decode(hid.Writes).TakeLast(4);
        Assert.Equal(Enumerable.Range(0, 4).Select(i => new HidMessage(MixGain(0, 5, i / 2, i % 2), 0)), mute);
        Assert.False(HardwareStereo.Passes(hardware.Read().Workspace!.Mixes[0], 5));
        await hardware.EditAsync(monitor with { Value = 0 });
        Assert.True(HardwareStereo.Passes(hardware.Read().Workspace!.Mixes[0], 5));
    }

    [Fact]
    public async Task DawTapTogglesTheLoopbackPairWithoutRoutingToAnUnrelatedSource()
    {
        var hid = new MockHidTransport();
        await using var hardware = new ToppingE2x2OtgHardwareBackend(hid, new MockHardwareDriver());
        const HardwareOutput output = HardwareOutput.Loopback56;
        var tap = new HardwareEdit(HardwareSection.Output, HardwareField.LoopbackTap, 1, Index: (int)output, Bus: 3);
        hardware.Import(Workspace());
        await Assert.ThrowsAsync<InvalidOperationException>(() => hardware.EditAsync(tap).AsTask());
        Assert.Empty(hid.Writes);
        hardware.Arm(true);

        await hardware.EditAsync(tap);
        Assert.Equal(new HidMessage(OutputSource(output), 10), Assert.Single(Decode(hid.Writes)));
        await hardware.EditAsync(tap with { Value = 0, Bus = 2 });
        Assert.Single(hid.Writes);
        await hardware.EditAsync(tap with { Value = 0 });
        Assert.Equal(new[] { new HidMessage(OutputGain(output, 0), 0), new HidMessage(OutputGain(output, 1), 0) },
            Decode(hid.Writes).TakeLast(2));
        Assert.Equal(10, hardware.Read().Values[OutputSource(output)]);
        Assert.True(hardware.Read().Workspace!.Outputs[(int)output].Left.Muted);
        Assert.True(hardware.Read().Workspace!.Outputs[(int)output].Right.Muted);

        await hardware.EditAsync(tap with { Bus = 2 });
        Assert.Equal(new[]
        {
            new HidMessage(OutputSource(output), 9),
            new HidMessage(OutputGain(output, 0), UnityGain),
            new HidMessage(OutputGain(output, 1), UnityGain)
        }, Decode(hid.Writes).TakeLast(3));
        Assert.False(hardware.Read().Workspace!.Outputs[(int)output].Left.Muted);
        Assert.False(hardware.Read().Workspace!.Outputs[(int)output].Right.Muted);
    }

    [Fact]
    public async Task PassiveReaderDecodesLiveCaptureAndIgnoresIdleAndMalformedStates()
    {
        byte[] report = Convert.FromHexString("0022332001014701FFFFFDEFB271667700");
        Assert.True(TryDecode(report, out var message));
        Assert.Equal(new HidMessage(0x4701, -529), message);
        Assert.Equal(-53, MeterDb(message.Value));
        Assert.Equal(-100, MeterDb(1));
        Assert.Equal(-99, MeterDb(-1000));
        Assert.False(TryDecode(new byte[17], out _));
        Assert.False(TryDecode(report.AsSpan(0, 16), out _));
        var hid = new MockHidTransport();
        await using var backend = new ToppingE2x2OtgHardwareBackend(hid, new MockHardwareDriver(), new FrozenClock());
        hid.QueueReport(new byte[17]);
        hid.QueueReport(Encode(new(0x2102, 32)));
        hid.QueueReport(Encode(new(MonitorBlend, 55)));
        hid.QueueReport(report);
        await WaitFor(() => backend.Read().Meters.ContainsKey(0x4701));
        var snapshot = backend.Read();
        Assert.Equal(-53, snapshot.Meters[PlaybackMeter(3, 0)]);
        Assert.Equal(55, snapshot.Values[MonitorBlend]);
        Assert.False(snapshot.Values.ContainsKey(0x2102));
        Assert.Empty(hid.Writes);
        backend.Import(Workspace());
        backend.Arm(true);
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            backend.EditAsync(new(HardwareSection.Output, HardwareField.Pan, 50)).AsTask());
        Assert.Empty(hid.Writes);
    }

    [Fact]
    public async Task ConcurrentEditsAreIndependentAndDriverControlsNeverUseHid()
    {
        var hid = new MockHidTransport();
        await using var backend = new ToppingE2x2OtgHardwareBackend(hid, new MockHardwareDriver());
        backend.Arm(true);
        await backend.EditAsync(new(HardwareSection.Device, HardwareField.SampleRate, 48000));
        await backend.EditAsync(new(HardwareSection.Device, HardwareField.BufferSize, 256));
        Assert.Equal(48000, backend.Read().Driver.SampleRate);
        Assert.Equal(256, backend.Read().Driver.BufferSize);
        Assert.Empty(hid.Writes);
        await Task.WhenAll(Enumerable.Range(0, 5).Select(i => Task.Run(async () =>
            await backend.EditAsync(new(HardwareSection.Output, HardwareField.Source, 11, i)))));
        Assert.Equal(5, hid.Writes.Length);
        Assert.Equal(5, Decode(hid.Writes).Select(edit => edit.Selector).Distinct().Count());
    }

    [Fact]
    public async Task DisarmingCancelsAConfirmedPhantomEditThatWasQueued()
    {
        var mock = new MockHidTransport();
        var hid = new BlockingTransport(mock);
        await using var backend = new ToppingE2x2OtgHardwareBackend(hid, new MockHardwareDriver());
        backend.Arm(true);
        var started = backend.EditAsync(new(HardwareSection.Input, HardwareField.Monitor, 1)).AsTask();
        await hid.Started.Task.WaitAsync(TimeSpan.FromSeconds(3));
        var queued = backend.EditAsync(new(HardwareSection.Input, HardwareField.Phantom, 1, Confirmed: true)).AsTask();
        backend.Arm(false);
        backend.Arm(true);
        hid.Proceed.TrySetResult();
        await started;
        await Assert.ThrowsAsync<InvalidOperationException>(() => queued);
        Assert.Equal(new HidMessage(0x2101, 1), Assert.Single(Decode(mock.Writes)));
    }

    [Fact]
    public void VendorWorkspaceSeedsStateAndDoesNotInventMonitorFeedback()
    {
        var input = new Dictionary<string, object> { ["IN_volume"] = -6, ["MUTEEnable"] = false, ["SOLOEnable"] = false,
            ["ANTIEnable"] = false, ["MONIEnable"] = true, ["P48VEnable"] = true, ["INSTEnable"] = false };
        var output = new Dictionary<string, object> { ["ChannelOUT_mode"] = 11, ["OUT_volume_L"] = 90, ["OUT_volume_R"] = 0,
            ["MUTEEnable_L"] = false, ["MUTEEnable_R"] = false, ["ANTIEnable"] = false, ["LinkEnable"] = true,
            ["HPEnable"] = true, ["LINEOUTEnable"] = true, ["AUXEnable"] = false };
        var mix = new Dictionary<string, object>();
        for (int i = 1; i <= 6; i++)
        {
            string key = $"MixParmeter_{i}.";
            mix[key + "LinkEnable"] = false;
            foreach (string lane in new[] { "L", "R" })
            {
                mix[key + "Mix_volume_" + lane] = 90;
                mix[key + "Mix_channel_" + lane] = 80;
                mix[key + "MUTEEnable_" + lane] = false;
                mix[key + "SOLOEnable_" + lane] = false;
                mix[key + "ANTIEnable_" + lane] = false;
            }
        }
        var file = new Dictionary<string, object>
        {
            ["IN1"] = input, ["IN2"] = input, ["IN3"] = input, ["MixSaveA"] = mix, ["MixSaveB"] = mix, ["MixSaveC"] = mix, ["MixSaveD"] = mix,
            ["OUT12"] = output, ["OUT34"] = output, ["Loopback12"] = output, ["Loopback34"] = output, ["Loopback56"] = output, ["Gain1_Enable"] = true
        };
        var workspace = ControlCenterWorkspace.Parse(JsonSerializer.Serialize(file), "Main");
        Assert.Equal(-6, workspace.Inputs[0].Db);
        Assert.Equal(80, workspace.Mixes[3][5].Left.Pan);
        Assert.Equal(OffDb, workspace.Outputs[0].Right.Db);
        Assert.Equal(1, workspace.Values[0x2102]);
        Assert.False(workspace.Values.ContainsKey(0x2202));
        Assert.False(workspace.Values.ContainsKey(MonitorBlend));
    }

    internal static HardwareWorkspace Workspace()
    {
        var level = new HardwareLevel(0);
        var strip = new HardwareStereo(level, level, false);
        return new("Fixture", [level, level, level],
            Enumerable.Range(0, 4).Select(_ => Enumerable.Repeat(strip, 6).ToArray()).ToArray(),
            Enumerable.Repeat(strip, 5).ToArray(), new Dictionary<ushort, int>());
    }

    [Fact]
    public async Task LinkedAnalogPhantomRequiresConfirmationForBothAndUnlinkedEditsStayIndependent()
    {
        var hid = new MockHidTransport();
        await using var device = new ToppingE2x2OtgHardwareBackend(hid, new MockHardwareDriver());
        device.Import(Workspace());
        device.Arm(true);
        var linked = new HardwareEdit(HardwareSection.Input, HardwareField.Phantom, 1, Side: -1);
        await Assert.ThrowsAsync<InvalidOperationException>(() => device.EditAsync(linked).AsTask());
        Assert.Empty(hid.Writes);
        await device.EditAsync(linked with { Confirmed = true });
        await device.EditAsync(new(HardwareSection.Input, HardwareField.Phantom, 0,
            (int)HardwareInput.Analog2, Side: 1, Confirmed: true));
        Assert.Equal([new(0x2102, 1), new(0x2302, 1), new(0x2302, 0)], Decode(hid.Writes));
    }

    [Fact]
    public async Task ExplicitStereoOutputMuteRestoresTheOriginalIndependentLeftAndRightLevels()
    {
        var hid = new MockHidTransport();
        await using var device = new ToppingE2x2OtgHardwareBackend(hid, new MockHardwareDriver());
        var seed = Workspace();
        seed.Outputs[0] = new(new(-4), new(-13), false);
        device.Import(seed);
        device.Arm(true);
        var mute = new HardwareEdit(HardwareSection.Output, HardwareField.Mute, 1, Side: -1);
        await device.EditAsync(mute);
        await device.EditAsync(mute with { Value = 0 });
        Assert.Equal([new(0x3103, 0), new(0x3203, 0), new(0x3103, LinearGain(-4)), new(0x3203, LinearGain(-13))],
            Decode(hid.Writes));
    }

    [Theory]
    [InlineData(HardwareField.Level, -30)]
    [InlineData(HardwareField.Mute, 1)]
    [InlineData(HardwareField.Solo, 1)]
    [InlineData(HardwareField.Monitor, 1)]
    [InlineData(HardwareField.Phase, 1)]
    public async Task LinkedIoControlsSendBothAnalogSides(HardwareField field, int value)
    {
        var hid = new MockHidTransport();
        await using var backend = new ToppingE2x2OtgHardwareBackend(hid, new MockHardwareDriver());
        backend.Import(Workspace());
        backend.Arm(true);
        var edit = HardwareWorkspaceView.AnalogInputEdit(field, side: 1, linked: true);
        Assert.Equal(-1, edit.Side);
        await backend.EditAsync(edit with { Value = value });

        var (first, second, expected) = field switch
        {
            HardwareField.Monitor => (0x2101, 0x2301, 1),
            HardwareField.Level => (0x2105, 0x2305, LinearGain(-30)),
            HardwareField.Mute => (0x2105, 0x2305, 0),
            HardwareField.Phase => (0x2105, 0x2305, -UnityGain),
            _ => (0x2105, 0x2305, UnityGain)
        };
        var sent = Decode(hid.Writes);
        Assert.Equal(new[] { new HidMessage((ushort)first, expected), new HidMessage((ushort)second, expected) },
            sent.Where(packet => packet.Selector == first || packet.Selector == second));
        if (field == HardwareField.Solo) Assert.Contains(new(0x2205, 0), sent);
        else Assert.Equal(2, sent.Length);
    }

    [Fact]
    public async Task LinkedIoPhantomAndInstrumentStayPerInputAndPhantomRequiresConfirmation()
    {
        var hid = new MockHidTransport();
        await using var backend = new ToppingE2x2OtgHardwareBackend(hid, new MockHardwareDriver());
        backend.Import(Workspace());
        backend.Arm(true);
        var phantom = HardwareWorkspaceView.AnalogInputEdit(HardwareField.Phantom, side: 1, linked: true) with { Value = 1 };
        Assert.Equal(1, phantom.Side);
        await Assert.ThrowsAsync<InvalidOperationException>(() => backend.EditAsync(phantom).AsTask());
        Assert.Empty(hid.Writes);
        await backend.EditAsync(phantom with { Confirmed = true });
        await backend.EditAsync(HardwareWorkspaceView.AnalogInputEdit(HardwareField.Instrument, side: 0, linked: true) with { Value = 1 });
        Assert.Equal(new[] { new HidMessage(0x2302, 1), new HidMessage(0x2103, 1) }, Decode(hid.Writes));
    }

    [Fact]
    public async Task HardwareEditsSurviveRestartAndVendorSavesMergePerFieldWithoutHidWrites()
    {
        var folder = Directory.CreateTempSubdirectory("topping-hardware-state-").FullName;
        try
        {
            const string name = "MixParmeter_4.Mix_volume_L";
            const int mix = 2;
            var settings = Path.Combine(folder, "pointer.json");
            string vendorDir = Directory.CreateDirectory(Path.Combine(folder, "E2X2_OTG")).FullName;
            string workspacePath = Path.Combine(vendorDir, "E2X2_OTG_Main.TPwork");
            File.WriteAllText(settings, JsonSerializer.Serialize(new { WS_DATA_PATH = folder, LastWorkspaceOpened_E2x2_OTG = "Main" }));
            var json = HardwareWorkspaceDisplayTests.VendorFile();
            void SaveVendor(DateTime time)
            {
                File.WriteAllText(workspacePath, json.ToJsonString());
                File.SetLastWriteTimeUtc(workspacePath, time);
            }

            var time = DateTime.UtcNow.AddMinutes(-1);
            SaveVendor(time);
            var vendor = ControlCenterWorkspace.ReadCurrent(settings);
            var firstHid = new MockHidTransport();
            await using (var first = new ToppingE2x2OtgHardwareBackend(firstHid, new MockHardwareDriver(), stateStore: new(folder)))
            {
                await first.MergeWorkspaceAsync(vendor);
                Assert.Empty(firstHid.Writes);
                Assert.False(first.Read().Armed);
                first.Arm(true);
                await first.EditAsync(new(HardwareSection.Mix, HardwareField.Link, 1, Bus: mix));
                await first.EditAsync(HardwareWorkspaceView.AnalogInputEdit(HardwareField.Level, 0, linked: true) with { Value = -31 });
                await first.EditAsync(new(HardwareSection.Mix, HardwareField.Level, -24, Index: 3, Bus: 0));
                await first.EditAsync(new(HardwareSection.Mix, HardwareField.Link, 0, Index: 3));
                await first.EditAsync(new(HardwareSection.Mix, HardwareField.Pan, 65, Index: 3));
                await first.EditAsync(new(HardwareSection.Mix, HardwareField.Solo, 1, Index: 3));
                await first.EditAsync(new(HardwareSection.Mix, HardwareField.Mute, 1, Index: 4));
                await first.EditAsync(new(HardwareSection.Input, HardwareField.Phase, 1));
                await first.EditAsync(new(HardwareSection.Input, HardwareField.Monitor, 0));
                await first.EditAsync(new(HardwareSection.Input, HardwareField.Instrument, 0));
                await first.EditAsync(new(HardwareSection.Output, HardwareField.PhoneGain, 0));
                await first.EditAsync(new(HardwareSection.Output, HardwareField.Source, 13));
                await first.EditAsync(new(HardwareSection.Output, HardwareField.Level, -12, Index: (int)HardwareOutput.Loopback12));
                Assert.NotEmpty(firstHid.Writes);
            }

            var secondHid = new MockHidTransport();
            await using (var second = new ToppingE2x2OtgHardwareBackend(secondHid, new MockHardwareDriver(), stateStore: new(folder)))
            {
                await second.MergeWorkspaceAsync(vendor);
                Assert.False(second.Read().Armed);
                var local = second.Read();
                Assert.True(local.Workspace!.Mixes[mix][0].Linked);
                Assert.False(local.Workspace.Mixes[0][0].Linked);
                Assert.Equal(-31, local.Workspace.Inputs[(int)HardwareInput.Analog1].Db);
                Assert.Equal(-31, local.Workspace.Inputs[(int)HardwareInput.Analog2].Db);
                Assert.True(local.Workspace.Inputs[0].Phase);
                Assert.Equal(-24, local.Workspace.Mixes[0][3].Left.Db);
                Assert.Equal(-24, local.Workspace.Mixes[0][3].Right.Db);
                Assert.Equal(65, local.Workspace.Mixes[0][3].Left.Pan);
                Assert.True(local.Workspace.Mixes[0][3].Left.Solo);
                Assert.True(local.Workspace.Mixes[0][4].Left.Muted);
                Assert.Equal(-12, local.Workspace.Outputs[(int)HardwareOutput.Loopback12].Left.Db);
                Assert.Equal(0, local.Values[PhoneGain]);
                Assert.Equal(0, local.Values[0x2101]);
                Assert.Equal(0, local.Values[0x2103]);
                Assert.Equal(13, local.Values[0x3501]);
                Assert.Empty(local.Observed);

                // A newer saved .TPwork changes only the left hand fader and the main source.
                json["MixSaveA"]![name] = 60;
                json["OUT12"]!["ChannelOUT_mode"] = 12;
                SaveVendor(time.AddSeconds(2));
                second.Arm(true);
                var olderSave = ControlCenterWorkspace.ReadCurrent(settings, vendor);
                await second.MergeWorkspaceAsync(olderSave);
                Assert.Equal(-24, second.Read().Workspace!.Mixes[0][3].Left.Db);
                Assert.Equal(13, second.Read().Values[0x3501]);

                SaveVendor(DateTime.UtcNow.AddSeconds(2));
                await second.MergeWorkspaceAsync(ControlCenterWorkspace.ReadCurrent(settings, olderSave));
                var merged = second.Read();
                Assert.True(merged.Armed);
                Assert.True(merged.Workspace!.Mixes[mix][0].Linked);
                Assert.Equal(-30, merged.Workspace.Mixes[0][3].Left.Db);
                Assert.Equal(-24, merged.Workspace.Mixes[0][3].Right.Db);
                Assert.Equal(65, merged.Workspace.Mixes[0][3].Left.Pan);
                Assert.Equal(12, merged.Values[0x3501]);
                Assert.Equal(0, merged.Values[PhoneGain]);
                Assert.Empty(secondHid.Writes);
            }

            var thirdHid = new MockHidTransport();
            await using var third = new ToppingE2x2OtgHardwareBackend(thirdHid, new MockHardwareDriver(), readOnly: true, stateStore: new(folder));
            await third.MergeWorkspaceAsync(ControlCenterWorkspace.ReadCurrent(settings));
            Assert.Equal(-30, third.Read().Workspace!.Mixes[0][3].Left.Db);
            Assert.Equal(-24, third.Read().Workspace!.Mixes[0][3].Right.Db);
            Assert.False(third.Read().Armed);
            Assert.Empty(thirdHid.Writes);
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    private static HidMessage[] Decode(byte[][] reports) => reports.Select(report =>
    {
        Assert.True(TryDecode(report, out var result));
        return result;
    }).ToArray();

    private static async Task WaitFor(Func<bool> condition)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        while (!condition()) await Task.Delay(10, deadline.Token).ConfigureAwait(false);
    }

    [Fact]
    public async Task PublishedSnapshotsStayStableAcrossFeedbackRefreshAndExpiry()
    {
        var clock = new FrozenClock();
        var hid = new MockHidTransport();
        await using var backend = new ToppingE2x2OtgHardwareBackend(hid, new MockHardwareDriver(), clock);
        var initial = backend.Read();
        Assert.Same(initial, backend.Read());
        hid.QueueReport(Encode(new(0x4701, -520)));
        await WaitFor(() => backend.Read().Meters.ContainsKey(0x4701));
        var active = backend.Read();
        Assert.Same(initial.Values, active.Values);
        Assert.Empty(initial.Meters);
        clock.Now = 500;
        Assert.Same(active, backend.Read());
        clock.Now++;
        Assert.Empty(backend.Read().Meters);
        Assert.Equal(-52, active.Meters[0x4701]);
        hid.QueueReport(Encode(new(MonitorBlend, 55)));
        await WaitFor(() => backend.Read().Observed.ContainsKey(MonitorBlend));
        var updated = backend.Read();
        Assert.Equal(55, updated.Values[MonitorBlend]);
        Assert.Empty(initial.Observed);
        Assert.Throws<NotSupportedException>(() => ((IDictionary<ushort, int>)updated.Values).Clear());
        backend.Arm(true);
        Assert.True(backend.Read().Armed);
        Assert.False(updated.Armed);
    }

    [Fact]
    public async Task RepeatedLevelsRefreshOnlyTheirOwnMeterAndDoNotChangeFeedback()
    {
        var clock = new FrozenClock();
        var hid = new MockHidTransport();
        await using var backend = new ToppingE2x2OtgHardwareBackend(hid, new MockHardwareDriver(), clock);
        hid.QueueReport(Encode(new(0x4701, -520)));
        hid.QueueReport(Encode(new(0x4801, -280)));
        await WaitFor(() => backend.Read().Meters.Count == 2);
        var first = backend.Read();
        clock.Now = 450;
        hid.QueueReport(Encode(new(0x4701, -520)));
        hid.QueueReport(Encode(new(MonitorBlend, 60)));
        hid.QueueReport(Encode(new(MonitorBlend, 101)));
        hid.QueueReport(Encode(new(PhoneGain, 1)));
        await WaitFor(() => backend.Read().Observed.ContainsKey(PhoneGain));
        clock.Now = 501;
        var current = backend.Read();
        Assert.Equal(60, current.Observed[MonitorBlend]);
        Assert.Equal(-52, current.Meters[0x4701]);
        Assert.False(current.Meters.ContainsKey(0x4801));
        Assert.Equal(-28, first.Meters[0x4801]);
        clock.Now = 951;
        Assert.Empty(backend.Read().Meters);
        Assert.Empty(hid.Writes);
    }

    private sealed class FrozenClock : TimeProvider
    {
        // A busy runner can delay the test past the meter's real-time expiry.
        public long Now { get; set; }
        public override long TimestampFrequency => 1000;
        public override long GetTimestamp() => Now;
    }

    private sealed class BlockingTransport(MockHidTransport inner) : IHidTransport
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Proceed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public string DevicePath => inner.DevicePath;
        public ValueTask<int> ReadAsync(Memory<byte> report, CancellationToken token) => inner.ReadAsync(report, token);
        public async ValueTask WriteAsync(ReadOnlyMemory<byte> report, CancellationToken token)
        {
            Started.TrySetResult();
            await Proceed.Task.WaitAsync(token);
            await inner.WriteAsync(report, token);
        }
        public ValueTask DisposeAsync() => inner.DisposeAsync();
    }
}
