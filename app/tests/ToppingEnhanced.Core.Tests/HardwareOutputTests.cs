using System.Text.Json;
using System.Text.Json.Nodes;
using ToppingEnhanced.Core.Hardware;
using Xunit;
using static ToppingEnhanced.Core.Hardware.E2x2OtgHidProtocol;

namespace ToppingEnhanced.Core.Tests;

public sealed class HardwareOutputTests
{
    [Theory]
    [InlineData(HardwareOutput.Main, 0, 0x3501, 0x3103, 0x3203, 0x3102, 0x3202)]
    [InlineData(HardwareOutput.Mobile, 1, 0x3601, 0x3303, 0x3403, 0x3302, 0x3402)]
    [InlineData(HardwareOutput.Loopback12, 2, 0x5701, 0x5103, 0x5203, 0x5102, 0x5202)]
    [InlineData(HardwareOutput.Loopback34, 3, 0x5801, 0x5303, 0x5403, 0x5302, 0x5402)]
    [InlineData(HardwareOutput.Loopback56, 4, 0x5901, 0x5503, 0x5603, 0x5502, 0x5602)]
    [InlineData(HardwareOutput.Optical, 5, 0x5C01, 0x5A03, 0x5B03, 0x5A02, 0x5B02)]
    public void OutputSelectorsAndPersistedIndicesAreExplicit(HardwareOutput output, int index, int source,
        int leftGain, int rightGain, int leftMeter, int rightMeter)
    {
        Assert.Equal(index, (int)output);
        Assert.True(SupportsOutputSource(output));
        Assert.True(SupportsOutputGain(output));
        Assert.True(SupportsOutputMeter(output));
        Assert.Equal(source, OutputSource(output));
        Assert.Equal(leftGain, OutputGain(output, 0));
        Assert.Equal(rightGain, OutputGain(output, 1));
        Assert.Equal(leftMeter, OutputMeter(output, 0));
        Assert.Equal(rightMeter, OutputMeter(output, 1));
        Assert.True(IsMeter((ushort)leftMeter));
        Assert.True(IsMeter((ushort)rightMeter));
        Assert.Equal(index is >= 2 and <= 4, IsLoopbackOutput(output));
        Assert.DoesNotContain((int)MonitorBlend, new[] { source, leftGain, rightGain, leftMeter, rightMeter });
    }

    [Fact]
    public void ImportsNamesAndOutputLevelsFromOldAndNewWorkspaceFormats()
    {
        var legacy = ControlCenterWorkspace.Parse(VendorFile(includeOptical: false).ToJsonString(), "Legacy");
        Assert.Equal(5, legacy.Outputs.Length);
        Assert.Equal(new[] { "Studio Outputs", "Mobile OUT", "", "", "DAW" }, legacy.OutputNames);
        Assert.False(legacy.Values.ContainsKey(OutputSource(HardwareOutput.Optical)));
        Assert.Equal(45, legacy.Values[MonitorBlend]);
        Assert.False(SupportsOutputSource((HardwareOutput)6));
        Assert.False(SupportsOutputGain((HardwareOutput)(-1)));
        Assert.False(SupportsOutputMeter((HardwareOutput)6));

        var json = VendorFile();
        json["OUT12"]!["ChannelOUT_mode"] = 4;
        json["OUT12"]!["OUT_volume_L"] = 0;
        json["OUT34"]!["OUT_volume_L"] = 120;
        json["OUT56"]!["OUT_volume_L"] = 1;
        json["OUT56"]!["OUT_volume_R"] = 90;
        var workspace = ControlCenterWorkspace.Parse(json.ToJsonString(), "Full");
        Assert.Equal(6, workspace.Outputs.Length);
        Assert.Equal(new[] { "Studio Outputs", "Mobile OUT", "", "", "DAW", "Optical DAC" }, workspace.OutputNames);
        Assert.Equal(OffDb, workspace.Outputs[0].Left.Db);
        Assert.Equal(MaxPhysicalOutputDb, workspace.Outputs[1].Left.Db);
        Assert.Equal(MinPhysicalOutputDb, workspace.Outputs[5].Left.Db);
        Assert.Equal(MaxPhysicalOutputDb, workspace.Outputs[5].Right.Db);
        Assert.Equal(12, workspace.Values[OutputSource(HardwareOutput.Optical)]);
        Assert.Equal(4, workspace.Values[OutputSource(HardwareOutput.Main)]);
        Assert.Equal(10, workspace.Values[OutputSource(HardwareOutput.Loopback56)]);
        Assert.Equal(45, workspace.Values[MonitorBlend]);
        Assert.Equal(1, workspace.Values[MainGate(HardwareField.Headphones)]);
        Assert.Equal(0, workspace.Values[MainGate(HardwareField.LineOut)]);
        Assert.Equal(1, workspace.Values[MainGate(HardwareField.Aux)]);
    }

    [Fact]
    public async Task OpticalEditsSendOnlyVerifiedPacketsAndKeepAllLoopbacksIntact()
    {
        var hid = new MockHidTransport();
        await using var backend = new ToppingE2x2OtgHardwareBackend(hid, new MockHardwareDriver());
        await backend.RefreshAsync();
        var workspace = ControlCenterWorkspace.Parse(VendorFile().ToJsonString(), "Fixture");
        backend.Import(workspace);
        Assert.False(backend.Read().Armed);
        var source = OutputEdit(HardwareOutput.Optical, HardwareField.Source, 13);
        await Assert.ThrowsAsync<InvalidOperationException>(() => backend.EditAsync(source).AsTask());
        backend.Arm(true);
        Assert.Empty(hid.Writes);

        await backend.EditAsync(source);
        Assert.Equal("0022332001015C010000000D0000667700", Convert.ToHexString(Assert.Single(hid.Writes)));
        await backend.EditAsync(OutputEdit(HardwareOutput.Optical, HardwareField.Level, -21, side: 1));
        await backend.EditAsync(OutputEdit(HardwareOutput.Optical, HardwareField.Mute, 1, side: -1));
        await backend.EditAsync(OutputEdit(HardwareOutput.Optical, HardwareField.Mute, 0, side: -1));
        await backend.EditAsync(OutputEdit(HardwareOutput.Optical, HardwareField.Link, 1));
        Assert.Equal(8, hid.Writes.Length);
        await backend.EditAsync(OutputEdit(HardwareOutput.Optical, HardwareField.Level, -5));
        await backend.EditAsync(OutputEdit(HardwareOutput.Optical, HardwareField.Level, -89));
        await backend.EditAsync(OutputEdit(HardwareOutput.Optical, HardwareField.Level, OffDb));
        Assert.Equal(new HidMessage[]
        {
            new(0x5C01, 13), new(0x5B03, LinearGain(-21)),
            new(0x5A03, 0), new(0x5B03, 0),
            new(0x5A03, LinearGain(-5)), new(0x5B03, LinearGain(-21)),
            new(0x5A03, LinearGain(-21)), new(0x5B03, LinearGain(-21)),
            new(0x5A03, LinearGain(-5)), new(0x5B03, LinearGain(-5)),
            new(0x5A03, LinearGain(-89)), new(0x5B03, LinearGain(-89)),
            new(0x5A03, 0), new(0x5B03, 0)
        }, Packets(hid));
        Assert.Equal(workspace.Outputs[..5], backend.Read().Workspace!.Outputs[..5]);
        Assert.Equal(workspace.OutputNames, backend.Read().Workspace!.OutputNames);
        Assert.Equal(10, backend.Read().Values[0x5901]);
        Assert.Equal(45, backend.Read().Values[MonitorBlend]);
        Assert.Empty(backend.Read().Observed);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task MutingAnUnlinkedOpticalSideAtOffAlwaysSendsZeroOnlyToThatSide(int side)
    {
        var hid = new MockHidTransport();
        await using var backend = new ToppingE2x2OtgHardwareBackend(hid, new MockHardwareDriver());
        var workspace = ControlCenterWorkspace.Parse(VendorFile().ToJsonString(), "Fixture");
        var off = new HardwareLevel(OffDb);
        var audible = new HardwareLevel(-6);
        const int optical = (int)HardwareOutput.Optical;
        workspace.Outputs[optical] = side == 0 ? new(off, audible, false) : new(audible, off, false);
        backend.Import(workspace);
        backend.Arm(true);
        Assert.Empty(hid.Writes);

        var mute = OutputEdit(HardwareOutput.Optical, HardwareField.Mute, 1, side);
        await backend.EditAsync(mute);
        await backend.EditAsync(mute);
        var zero = new HidMessage(OutputGain(HardwareOutput.Optical, side), 0);
        Assert.Equal(new[] { zero, zero }, Packets(hid));
        var strip = backend.Read().Workspace!.Outputs[optical];
        Assert.Equal(off with { Muted = true }, strip.Side(side));
        Assert.Equal(audible, strip.Side(1 - side));
    }

    [Fact]
    public async Task MutingOneSideOfALinkedPhysicalOutputAlwaysSendsBothZeros()
    {
        var hid = new MockHidTransport();
        await using var backend = new ToppingE2x2OtgHardwareBackend(hid, new MockHardwareDriver());
        var workspace = ControlCenterWorkspace.Parse(VendorFile().ToJsonString(), "Fixture");
        var off = new HardwareLevel(OffDb, Muted: true);
        workspace.Outputs[(int)HardwareOutput.Optical] = new(off, off, true);
        backend.Import(workspace);
        backend.Arm(true);
        await backend.EditAsync(OutputEdit(HardwareOutput.Optical, HardwareField.Mute, 1, side: 1));
        Assert.Equal(new HidMessage[] { new(0x5A03, 0), new(0x5B03, 0) }, Packets(hid));
    }

    [Theory]
    [InlineData(HardwareOutput.Main, -6, -30, false, false, -30, false)]
    [InlineData(HardwareOutput.Mobile, -30, -6, false, false, -30, false)]
    [InlineData(HardwareOutput.Optical, -6, -30, false, false, -30, false)]
    [InlineData(HardwareOutput.Optical, -6, -30, true, false, -30, true)]
    [InlineData(HardwareOutput.Optical, -6, -30, false, true, -30, true)]
    [InlineData(HardwareOutput.Optical, -6, OffDb, false, false, OffDb, false)]
    public async Task LinkingPhysicalOutputAlignsToQuieterGainAndMutePreservingPhase(HardwareOutput output,
        int leftDb, int rightDb, bool leftMute, bool rightMute, int expectedDb, bool expectedMute)
    {
        var hid = new MockHidTransport();
        await using var backend = new ToppingE2x2OtgHardwareBackend(hid, new MockHardwareDriver());
        var workspace = ControlCenterWorkspace.Parse(VendorFile().ToJsonString(), "Fixture");
        var seeded = new HardwareStereo(new(leftDb, Muted: leftMute, Phase: true), new(rightDb, Muted: rightMute), false);
        workspace.Outputs[(int)output] = seeded;
        backend.Import(workspace);
        var link = OutputEdit(output, HardwareField.Link, 1);
        await Assert.ThrowsAsync<InvalidOperationException>(() => backend.EditAsync(link).AsTask());
        backend.Arm(true);
        Assert.Empty(hid.Writes);
        Assert.Equal(seeded, backend.Read().Workspace!.Outputs[(int)output]);

        await backend.EditAsync(link);
        int gain = expectedMute ? 0 : LinearGain(expectedDb);
        Assert.Equal(new HidMessage[] { new(OutputGain(output, 0), -gain), new(OutputGain(output, 1), gain) }, Packets(hid));
        var expected = new HardwareStereo(new(expectedDb, Muted: expectedMute, Phase: true), new(expectedDb, Muted: expectedMute), true);
        Assert.Equal(expected, backend.Read().Workspace!.Outputs[(int)output]);
        await backend.EditAsync(link with { Value = 0 });
        Assert.Equal(2, hid.Writes.Length);
        Assert.Equal(expected with { Linked = false }, backend.Read().Workspace!.Outputs[(int)output]);
    }

    [Fact]
    public async Task LegacyInputsInvalidEditsAndReadOnlyProduceNoOutputTraffic()
    {
        var hid = new MockHidTransport();
        var legacy = ControlCenterWorkspace.Parse(VendorFile(includeOptical: false).ToJsonString(), "Legacy");
        await using var backend = new ToppingE2x2OtgHardwareBackend(hid, new MockHardwareDriver());
        backend.Import(legacy);
        backend.Arm(true);
        await Assert.ThrowsAsync<InvalidOperationException>(() => backend.EditAsync(
            OutputEdit(HardwareOutput.Optical, HardwareField.Source, 11)).AsTask());
        await Assert.ThrowsAsync<InvalidOperationException>(() => backend.EditAsync(
            OutputEdit(HardwareOutput.Optical, HardwareField.Level, -3)).AsTask());
        Assert.Same(legacy, backend.Read().Workspace);

        var full = ControlCenterWorkspace.Parse(VendorFile().ToJsonString(), "Full");
        await backend.MergeWorkspaceAsync(full);
        foreach (var output in new[] { HardwareOutput.Main, HardwareOutput.Mobile, HardwareOutput.Optical })
        {
            foreach (int db in new[] { 1, -90, OffDb - 1 })
                await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => backend.EditAsync(OutputEdit(output, HardwareField.Level, db)).AsTask());
            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => backend.EditAsync(OutputEdit(output, HardwareField.LoopbackTap, 1)).AsTask());
        }
        foreach (var invalid in new[]
        {
            OutputEdit(HardwareOutput.Optical, HardwareField.Source, 4),
            OutputEdit(HardwareOutput.Optical, HardwareField.Headphones, 1),
            OutputEdit(HardwareOutput.Optical, HardwareField.Level, -5, side: 2),
            OutputEdit(HardwareOutput.Optical, HardwareField.Link, 2),
            OutputEdit(HardwareOutput.Main, HardwareField.Aux, 2),
            OutputEdit((HardwareOutput)6, HardwareField.Source, 11),
            OutputEdit(HardwareOutput.Loopback56, HardwareField.LoopbackTap, 1) with { Bus = 4 }
        })
            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => backend.EditAsync(invalid).AsTask());
        Assert.Same(full, backend.Read().Workspace);
        Assert.Empty(hid.Writes);

        var readOnlyHid = new MockHidTransport();
        await using var readOnly = new ToppingE2x2OtgHardwareBackend(readOnlyHid, new MockHardwareDriver(), readOnly: true);
        readOnly.Import(full);
        await readOnly.RefreshAsync();
        Assert.Throws<InvalidOperationException>(() => readOnly.Arm(true));
        await Assert.ThrowsAsync<InvalidOperationException>(() => readOnly.EditAsync(
            OutputEdit(HardwareOutput.Optical, HardwareField.Source, 7)).AsTask());
        await Assert.ThrowsAsync<InvalidOperationException>(() => readOnly.EditAsync(
            OutputEdit(HardwareOutput.Optical, HardwareField.Link, 1)).AsTask());
        await Assert.ThrowsAsync<InvalidOperationException>(() => readOnly.EditAsync(
            OutputEdit(HardwareOutput.Optical, HardwareField.Mute, 1, side: 1)).AsTask());
        Assert.Empty(readOnlyHid.Writes);
    }

    [Theory]
    [InlineData(HardwareField.Headphones, 0x3701)]
    [InlineData(HardwareField.LineOut, 0x3703)]
    [InlineData(HardwareField.Aux, 0x3705)]
    public async Task MainGateWritesAreIndependentActiveHighAndNotSyntheticFeedback(HardwareField field, int selector)
    {
        var hid = new MockHidTransport();
        await using var backend = new ToppingE2x2OtgHardwareBackend(hid, new MockHardwareDriver());
        backend.Import(ControlCenterWorkspace.Parse(VendorFile().ToJsonString(), "Fixture"));
        backend.Arm(true);
        Assert.True(SupportsMainGate(field));
        Assert.False(SupportsMainGate(HardwareField.Level));
        Assert.Equal(selector, MainGate(field));
        await backend.EditAsync(OutputEdit(HardwareOutput.Main, field, 0));
        await backend.EditAsync(OutputEdit(HardwareOutput.Main, field, 1));
        Assert.Equal(new HidMessage[] { new((ushort)selector, 0), new((ushort)selector, 1) }, Packets(hid));
        Assert.Empty(backend.Read().Observed);
    }

    [Fact]
    public async Task OpticalMetersArePassiveAndDistinctFromLoopbackAndMonitorBlend()
    {
        var hid = new MockHidTransport();
        await using var backend = new ToppingE2x2OtgHardwareBackend(hid, new MockHardwareDriver(), new FrozenClock(), readOnly: true);
        hid.QueueReport(Encode(new(0x5A02, -250)));
        hid.QueueReport(Encode(new(0x5B02, -342)));
        hid.QueueReport(Encode(new(0x5502, -200)));
        hid.QueueReport(Encode(new(MonitorBlend, 62)));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (!backend.Read().Observed.ContainsKey(MonitorBlend)) await Task.Delay(10, timeout.Token);
        var snapshot = backend.Read();
        Assert.Equal(-25, snapshot.Meters[OutputMeter(HardwareOutput.Optical, 0)]);
        Assert.Equal(-35, snapshot.Meters[OutputMeter(HardwareOutput.Optical, 1)]);
        Assert.Equal(-20, snapshot.Meters[OutputMeter(HardwareOutput.Loopback56, 0)]);
        Assert.Equal(62, snapshot.Observed[MonitorBlend]);
        Assert.Null(snapshot.Workspace);
        Assert.Empty(hid.Writes);
    }

    [Fact]
    public async Task OldOverrideKeysAndNewOpticalSettingsMergeWithoutChangingVendorNamesOrWritingHidOnLoad()
    {
        var directory = Directory.CreateTempSubdirectory("topping-output-test-");
        try
        {
            string path = Path.Combine(directory.FullName, "hardware-state.json");
            var legacyOverrides = new Dictionary<string, object>
            {
                ["output/0/left/db"] = new { Value = 9, VendorValue = -5, EditedAtUtc = DateTime.UtcNow },
                ["output/4/left/db"] = new { Value = -19, VendorValue = -5, EditedAtUtc = DateTime.UtcNow }
            };
            File.WriteAllText(path, JsonSerializer.Serialize(new Dictionary<string, object> { ["Mock E2x2 OTG\n"] = legacyOverrides }));
            var store = new HardwareStateStore(directory.FullName);
            var fixture = VendorFile();
            var old = ControlCenterWorkspace.Parse(VendorFile(includeOptical: false).ToJsonString(), "Legacy");
            var full = ControlCenterWorkspace.Parse(fixture.ToJsonString(), "Full");
            Assert.Equal(5, store.Merge("Mock E2x2 OTG", old, prune: false).Outputs.Length);
            Assert.Equal(0, store.Merge("Mock E2x2 OTG", old, prune: false).Outputs[0].Left.Db);
            var firstHid = new MockHidTransport();
            await using (var device = new ToppingE2x2OtgHardwareBackend(firstHid, new MockHardwareDriver(), stateStore: store))
            {
                device.Import(full);
                Assert.Equal(-19, device.Read().Workspace!.Outputs[4].Left.Db);
                device.Arm(true);
                Assert.Empty(firstHid.Writes);
                await device.EditAsync(OutputEdit(HardwareOutput.Optical, HardwareField.Source, 7));
                await device.EditAsync(OutputEdit(HardwareOutput.Optical, HardwareField.Link, 1));
                await device.EditAsync(OutputEdit(HardwareOutput.Optical, HardwareField.Level, -38));
            }

            fixture["OUT56"]!["OUTParmeter_text"] = "External DAC";
            var newerLabel = ControlCenterWorkspace.Parse(fixture.ToJsonString(), "Full") with { SourceWriteTimeUtc = DateTime.UtcNow.AddSeconds(1) };
            var secondHid = new MockHidTransport();
            await using var reopened = new ToppingE2x2OtgHardwareBackend(secondHid, new MockHardwareDriver(), readOnly: true, stateStore: store);
            reopened.Import(newerLabel);
            var snapshot = reopened.Read();
            Assert.Equal("External DAC", snapshot.Workspace!.OutputNames[5]);
            Assert.Equal(new HardwareStereo(new(-38), new(-38), true), snapshot.Workspace.Outputs[5]);
            Assert.Equal(-19, snapshot.Workspace.Outputs[4].Left.Db);
            Assert.Equal(7, snapshot.Values[0x5C01]);
            Assert.Equal(45, snapshot.Values[MonitorBlend]);
            Assert.False(snapshot.Armed);
            Assert.Empty(snapshot.Observed);
            Assert.Empty(secondHid.Writes);
        }
        finally { directory.Delete(recursive: true); }
    }

    private static HardwareEdit OutputEdit(HardwareOutput output, HardwareField field, int value, int side = 0) =>
        new(HardwareSection.Output, field, value, (int)output, side);

    private static HidMessage[] Packets(MockHidTransport hid) => hid.Writes.Select(report =>
    {
        Assert.True(TryDecode(report, out var message));
        return message;
    }).ToArray();

    private static JsonObject VendorFile(bool includeOptical = true)
    {
        var input = new JsonObject
        {
            ["IN_volume"] = -7, ["MUTEEnable"] = false, ["SOLOEnable"] = false, ["ANTIEnable"] = false,
            ["MONIEnable"] = false, ["P48VEnable"] = false, ["INSTEnable"] = false
        };
        JsonObject Output(int source, string label) => new()
        {
            ["ChannelOUT_mode"] = source, ["OUT_volume_L"] = 85, ["OUT_volume_R"] = 72,
            ["MUTEEnable_L"] = false, ["MUTEEnable_R"] = false, ["ANTIEnable"] = false, ["LinkEnable"] = false,
            ["OUTParmeter_text"] = label, ["HPEnable"] = true, ["LINEOUTEnable"] = false, ["AUXEnable"] = true
        };
        var mix = new JsonObject();
        for (int pair = 1; pair <= 6; pair++)
        {
            string prefix = $"MixParmeter_{pair}.";
            mix[prefix + "LinkEnable"] = false;
            foreach (var side in new[] { "L", "R" })
            {
                mix[prefix + "Mix_volume_" + side] = 90;
                mix[prefix + "Mix_channel_" + side] = 100;
                mix[prefix + "MUTEEnable_" + side] = false;
                mix[prefix + "SOLOEnable_" + side] = false;
                mix[prefix + "ANTIEnable_" + side] = false;
            }
        }
        var root = new JsonObject
        {
            ["IN1"] = input, ["IN2"] = input.DeepClone(), ["IN3"] = input.DeepClone(),
            ["MixSaveA"] = mix, ["MixSaveB"] = mix.DeepClone(), ["MixSaveC"] = mix.DeepClone(), ["MixSaveD"] = mix.DeepClone(),
            ["OUT12"] = Output(11, " Studio Outputs "), ["OUT34"] = Output(8, "Mobile OUT"),
            ["Loopback12"] = Output(9, " "), ["Loopback34"] = Output(11, "invalid\nname"),
            ["Loopback56"] = Output(10, "DAW"), ["Gain1_Enable"] = false, ["mix_percentage_om1"] = 45
        };
        if (includeOptical) root["OUT56"] = Output(12, "Optical DAC");
        return root;
    }

    private sealed class FrozenClock : TimeProvider
    {
        public override long GetTimestamp() => 0;
    }
}
