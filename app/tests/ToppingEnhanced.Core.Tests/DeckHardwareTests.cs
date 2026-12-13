using System.Globalization;
using System.Windows;
using ToppingEnhanced.App;
using ToppingEnhanced.Core.Endpoints;
using ToppingEnhanced.Core.Hardware;
using Xunit;
using static ToppingEnhanced.Core.Hardware.E2x2OtgHidProtocol;

namespace ToppingEnhanced.Core.Tests;

public sealed class DeckHardwareTests
{
    [Fact]
    public void SnapshotUsesStableIdsNamesAndOnlyMetersPresentInTheSnapshot()
    {
        var snapshot = Snapshot() with
        {
            Meters = new Dictionary<ushort, int>
            {
                [InputMeter(HardwareInput.Analog1)] = -24,
                [InputMeter(HardwareInput.Mobile)] = -19,
                [OutputMeter(HardwareOutput.Main, 0)] = -28,
                [OutputMeter(HardwareOutput.Main, 1)] = -14,
                [OutputMeter(HardwareOutput.Mobile, 1)] = -31,
                [OutputMeter(HardwareOutput.Optical, 0)] = -37
            }
        };
        var targets = Bindings(snapshot);
        Assert.Equal(24, targets.Count);
        Assert.Equal("Analog IN 1", targets["input:0"].Target.Name);
        Assert.Equal("Analog IN 2", targets["input:1"].Target.Name);
        Assert.Equal(-24d, targets["input:0"].Target.Peak);
        Assert.Null(targets["input:1"].Target.Peak);
        Assert.Equal(-19d, targets["input:2"].Target.Peak);
        Assert.Null(targets["input:0"].Target.PeakL);
        Assert.Null(targets["input:0"].Target.PeakR);
        Assert.Null(targets["input:2"].Target.PeakL);
        Assert.Null(targets["input:2"].Target.PeakR);
        Assert.Equal(-14d, targets["output:0"].Target.Peak);
        Assert.Equal(-28d, targets["output:0"].Target.PeakL);
        Assert.Equal(-14d, targets["output:0"].Target.PeakR);
        Assert.Equal(-31d, targets["output:1"].Target.Peak);
        Assert.Null(targets["output:1"].Target.PeakL);
        Assert.Equal(-31d, targets["output:1"].Target.PeakR);
        Assert.Equal("Studio Optical · L", targets["output:2:l"].Target.Name);
        Assert.Equal(-37d, targets["output:2:l"].Target.Peak);
        Assert.Equal(-37d, targets["output:2:l"].Target.PeakL);
        Assert.Null(targets["output:2:l"].Target.PeakR);
        Assert.Null(targets["output:2:r"].Target.Peak);
        Assert.All(Bindings(snapshot, includeMeters: false).Values, binding =>
        {
            Assert.Null(binding.Target.Peak);
            Assert.Null(binding.Target.PeakL);
            Assert.Null(binding.Target.PeakR);
        });
        Assert.True(targets["gate:headphones"].Target.Enabled);
        Assert.Null(targets["gate:headphones"].Target.Db);
        Assert.Null(targets["gate:headphones"].Target.Muted);
        Assert.Null(targets["gate:headphones"].Target.Off);
        Assert.Null(targets["gate:aux"].Target.Enabled);
        Assert.False(targets["gate:aux"].Target.Available);

        var resources = new ResourceDictionary();
        try
        {
            L10n.Apply(resources, L10n.Korean, CultureInfo.InvariantCulture);
            Assert.Equal("헤드폰", Bindings(snapshot)["gate:headphones"].Target.Name);
        }
        finally { L10n.Apply(resources, L10n.English, CultureInfo.InvariantCulture); }
    }

    [Theory]
    [InlineData("output:2", HardwareOutput.Optical)]
    [InlineData("hwloop:2", HardwareOutput.Loopback56)]
    public void PairedAndSideBindingsRemainDistinctThroughRelinking(string id, HardwareOutput output)
    {
        var snapshot = Snapshot() with
        {
            Meters = new Dictionary<ushort, int>
            {
                [OutputMeter(output, 0)] = -42,
                [OutputMeter(output, 1)] = -18
            }
        };
        int index = (int)output;
        var targets = Bindings(snapshot);
        Assert.False(targets[id].Target.Available);
        Assert.Null(targets[id].Target.Peak);
        Assert.True(targets[id + ":l"].Target.Available);
        Assert.Equal(-42d, targets[id + ":l"].Target.PeakL);
        Assert.Null(targets[id + ":l"].Target.PeakR);
        Assert.True(targets[id + ":r"].Target.Writable);
        Assert.Null(targets[id + ":r"].Target.PeakL);
        Assert.Equal(-18d, targets[id + ":r"].Target.PeakR);
        var (unlinkedError, unlinkedEdit) = Plan(targets[id], "toggleMute");
        Assert.Equal("unavailable", unlinkedError);
        Assert.Null(unlinkedEdit);

        var workspace = snapshot.Workspace!;
        workspace.Outputs[index] = new(new(-17), new(-33, Muted: true), true);
        targets = Bindings(snapshot);
        Assert.Equal(-33d, targets[id].Target.Db);
        Assert.True(targets[id].Target.Muted);
        Assert.Equal(-18d, targets[id].Target.Peak);
        Assert.Equal(-42d, targets[id].Target.PeakL);
        Assert.Equal(-18d, targets[id].Target.PeakR);
        Assert.Null(targets[id + ":l"].Target.Peak);
        Assert.Null(targets[id + ":r"].Target.Peak);
        Assert.False(targets[id + ":l"].Target.Available);
        Assert.False(targets[id + ":r"].Target.Writable);
        var (linkedError, linkedEdit) = Plan(targets[id], "adjust", -1);
        Assert.Null(linkedError);
        Assert.Equal(new HardwareEdit(HardwareSection.Output, HardwareField.Level, -34, index, Side: -1), linkedEdit);
        Assert.Equal("unavailable", Plan(targets[id + ":r"], "mute", flag: true).Error);
    }

    [Fact]
    public async Task CommandsAreScopedToTheIntendedHardwareSelectors()
    {
        var transport = new MockHidTransport();
        await using var backend = new ToppingE2x2OtgHardwareBackend(transport, new MockHardwareDriver());
        backend.Import(Snapshot().Workspace!);
        var locked = Bindings(backend.Read());
        Assert.False(locked["output:0"].Target.Writable);
        Assert.Equal("locked", Plan(locked["output:0"], "mute", flag: true).Error);
        Assert.Empty(transport.Writes);
        backend.Arm(true);
        Assert.Empty(transport.Writes);

        await Edit("input:1", "set", -22);
        await Edit("input:2", "toggleMute");
        await Edit("output:0", "adjust", -1);
        await Edit("output:2:l", "mute", flag: true);
        await Edit("hwloop:2:r", "adjust", -2);
        await Edit("gate:headphones", "toggleGate");
        Assert.Equal(new HidMessage[]
        {
            new(0x2305, LinearGain(-22)), new(0x2205, 0),
            new(0x3103, LinearGain(-21)), new(0x3203, LinearGain(-21)), new(0x5A03, 0),
            new(0x5603, LinearGain(-22)), new(0x3701, 0)
        }, transport.Writes.Select(packet =>
        {
            Assert.True(TryDecode(packet, out var message));
            return message;
        }));
        var updated = backend.Read();
        Assert.False(updated.Workspace!.Outputs[(int)HardwareOutput.Optical].Right.Muted);
        Assert.Equal(-20, updated.Workspace.Outputs[(int)HardwareOutput.Loopback56].Left.Db);
        Assert.Empty(updated.Observed);

        async Task Edit(string id, string op, int? db = null, bool? flag = null)
        {
            var (error, edit) = Plan(Bindings(backend.Read())[id], op, db, flag);
            Assert.Null(error);
            await backend.EditAsync(Assert.IsType<HardwareEdit>(edit));
        }
    }

    [Fact]
    public async Task CanceledDeckEditCannotWriteAfterAnInFlightHardwareRefresh()
    {
        var hid = new MockHidTransport();
        var driver = new BlockingRefreshDriver();
        await using var backend = new ToppingE2x2OtgHardwareBackend(hid, driver);
        var workspace = Snapshot().Workspace!;
        backend.Import(workspace);
        backend.Arm(true);
        var observed = new EditProbe(backend);
        var command = new HardwareEdit(HardwareSection.Output, HardwareField.Mute, 1, Index: (int)HardwareOutput.Main, Side: -1);

        using var canceledBeforeDispatch = new CancellationTokenSource();
        canceledBeforeDispatch.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            HardwareWorkspaceView.DispatchHardwareEditAsync(observed, command, canceledBeforeDispatch.Token));
        Assert.False(observed.Queued.Task.IsCompleted);

        var deadline = TimeSpan.FromSeconds(5);
        var refresh = Task.Run(async () => await backend.RefreshAsync());
        try
        {
            await driver.RefreshStarted.Task.WaitAsync(deadline);
            using var session = new CancellationTokenSource();
            var edit = HardwareWorkspaceView.DispatchHardwareEditAsync(observed, command, session.Token);
            Assert.Equal(session.Token, await observed.Queued.Task.WaitAsync(deadline));
            Assert.False(edit.IsCompleted);

            session.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => edit.WaitAsync(deadline));
            Assert.Empty(hid.Writes);
        }
        finally
        {
            driver.ReleaseRefresh.TrySetResult();
            await refresh.WaitAsync(deadline);
        }
        Assert.Empty(hid.Writes);
        Assert.True(backend.Read().Armed);
        Assert.Same(workspace, backend.Read().Workspace);
    }

    [Fact]
    public void ReadOnlyAndUnavailableTargetsNeverProduceEditPlans()
    {
        var snapshot = Snapshot();
        var locked = Bindings(snapshot, writable: false);
        Assert.True(locked["output:2:l"].Target.Available);
        Assert.All(locked.Values, binding => Assert.False(binding.Target.Writable));
        Assert.Equal(("locked", (HardwareEdit?)null), Plan(locked["output:2:l"], "toggleMute"));
        Assert.Equal(("locked", (HardwareEdit?)null), Plan(locked["gate:trs"], "toggleGate"));

        var offline = Bindings(snapshot with { Connected = false });
        Assert.All(offline.Values, binding => Assert.False(binding.Target.Available || binding.Target.Writable));
        Assert.Equal(("unavailable", (HardwareEdit?)null), Plan(offline["input:1"], "set", -12));
        var noWorkspace = Bindings(snapshot with { Workspace = null });
        Assert.All(noWorkspace.Values, binding => Assert.False(binding.Target.Available || binding.Target.Writable));
        var legacy = Bindings(snapshot with { Workspace = snapshot.Workspace! with { Outputs = snapshot.Workspace.Outputs[..5] } });
        Assert.False(legacy["output:2"].Target.Available);
        Assert.False(legacy["output:2:r"].Target.Available);
        Assert.True(legacy["hwloop:2:r"].Target.Available);
    }

    [Fact]
    public void ValidatesOperationsAndClampsRelativeStepsWithinHardwareLimits()
    {
        var snapshot = Snapshot();
        snapshot.Workspace!.Mixes[0][0] = snapshot.Workspace.Mixes[0][0] with { Linked = true };
        snapshot.Workspace.Inputs[(int)HardwareInput.Analog2] = new(-31);
        var targets = Bindings(snapshot);
        var (error, edit) = Plan(targets["input:1"], "adjust", -1);
        Assert.Null(error);
        Assert.Equal(new HardwareEdit(HardwareSection.Input, HardwareField.Level, -32,
            Index: (int)HardwareInput.Analog1, Side: -1), edit);

        var optical = targets["output:2:l"];
        foreach (var op in new[] { "source", "arm", "phantom", "link", "toggleGate", "hide" })
            Assert.Equal(("unsupported", (HardwareEdit?)null), Plan(optical, op));
        Assert.Equal(("unsupported", (HardwareEdit?)null), Plan(targets["gate:headphones"], "toggleMute"));
        Assert.Equal(("invalidValue", (HardwareEdit?)null), Plan(optical, "set", 1));
        Assert.Equal(("invalidValue", (HardwareEdit?)null), Plan(optical, "set", -90));
        Assert.Equal(("invalidValue", (HardwareEdit?)null), Plan(optical, "mute"));
        Assert.Equal(("invalidValue", (HardwareEdit?)null), Plan(optical, "toggleMute", flag: true));
        Assert.Equal(("invalidValue", (HardwareEdit?)null), Plan(targets["gate:trs"], "gate"));
        Assert.Equal(-89, Plan(optical, "adjust", int.MinValue).Edit?.Value);
        Assert.Equal(0, Plan(optical, "adjust", int.MaxValue).Edit?.Value);

        var off = optical with { Target = optical.Target with { Db = OffDb, Off = true } };
        Assert.Null(Plan(off, "adjust", -1).Edit);
        Assert.Equal(-89, Plan(off, "adjust", 1).Edit?.Value);
    }

    private static (string? Error, HardwareEdit? Edit) Plan(HardwareWorkspaceView.DeckHardwareBinding binding, string op,
        int? db = null, bool? flag = null)
    {
        string? error = HardwareWorkspaceView.PlanDeckHardwareEdit(binding, op, db, flag, out var edit);
        return (error, edit);
    }

    private static Dictionary<string, HardwareWorkspaceView.DeckHardwareBinding> Bindings(HardwareSnapshot snapshot,
        bool writable = true, bool includeMeters = true) =>
        HardwareWorkspaceView.DeckHardwareBindings(snapshot, 0, writable, includeMeters, key => key.HardwareLabel)
            .ToDictionary(binding => binding.Target.Id);

    private static HardwareSnapshot Snapshot()
    {
        var level = new HardwareLevel(-20);
        var unlinked = new HardwareStereo(level, level, false);
        var linked = unlinked with { Linked = true };
        var values = new Dictionary<ushort, int> { [0x3701] = 1, [0x3703] = 0 };
        var workspace = new HardwareWorkspace("Fixture", [level, level, level],
            Enumerable.Range(0, 4).Select(_ => Enumerable.Repeat(unlinked, 6).ToArray()).ToArray(),
            [linked, linked, unlinked, unlinked, unlinked, unlinked], values)
        {
            OutputNames = ["", "", "", "", "", "Studio Optical"]
        };
        using var driver = new MockHardwareDriver();
        return new("fixture", true, true, driver.Read(), workspace, values, new Dictionary<ushort, int>());
    }

    private sealed class BlockingRefreshDriver : IHardwareDriver
    {
        private readonly MockHardwareDriver driver = new();
        private int reads;
        public TaskCompletionSource RefreshStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ReleaseRefresh { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public HardwareDriverState Read()
        {
            if (Interlocked.Increment(ref reads) > 1)
            {
                RefreshStarted.TrySetResult();
                ReleaseRefresh.Task.GetAwaiter().GetResult();
            }
            return driver.Read();
        }

        public void SetSampleRate(int hertz) => driver.SetSampleRate(hertz);
        public void SetBufferSize(int frames) => driver.SetBufferSize(frames);
        public void Dispose() => driver.Dispose();
    }

    private sealed class EditProbe(IHardwareControlBackend backend) : IHardwareControlBackend
    {
        public TaskCompletionSource<CancellationToken> Queued { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public ValueTask EditAsync(HardwareEdit edit, CancellationToken cancellationToken = default)
        {
            var pending = backend.EditAsync(edit, cancellationToken);
            Queued.TrySetResult(cancellationToken);
            return pending;
        }

        public HardwareSnapshot Read() => backend.Read();
        public ValueTask RefreshAsync(CancellationToken cancellationToken = default) => backend.RefreshAsync(cancellationToken);
        public void Arm(bool armed) => backend.Arm(armed);
        public void Import(HardwareWorkspace workspace) => backend.Import(workspace);
        public ValueTask MergeWorkspaceAsync(HardwareWorkspace workspace, CancellationToken cancellationToken = default) =>
            backend.MergeWorkspaceAsync(workspace, cancellationToken);
        public ValueTask DisposeAsync() => backend.DisposeAsync();
    }
}
