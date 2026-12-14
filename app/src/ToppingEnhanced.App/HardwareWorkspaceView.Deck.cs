using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ToppingEnhanced.Core.Endpoints;
using ToppingEnhanced.Core.Hardware;
using static ToppingEnhanced.Core.Hardware.E2x2OtgHidProtocol;

namespace ToppingEnhanced.App;

internal sealed partial class HardwareWorkspaceView
{
    internal sealed record DeckHardwareBinding(DeckTarget Target, HardwareEdit Edit);

    internal readonly record struct DeckState(HardwareSnapshot? Snapshot, int Mix, bool Writable, bool IncludeMeters);

    internal DeckState ReadDeckState()
    {
        window.Dispatcher.VerifyAccess();
        var current = backend;
        var snapshot = current?.Read() ?? latest;
        if (!preview && current is null && snapshot is not null)
            snapshot = snapshot with { Connected = false, Armed = false };
        return new(snapshot, mixBus, current is not null && !closing &&
            workspaceRefresh.CurrentCount != 0 && CanEdit(snapshot), current is not null && !preview);
    }

    internal IEnumerable<DeckTarget> DeckTargets(DeckState state) =>
        DeckHardwareBindings(state.Snapshot, state.Mix, state.Writable, state.IncludeMeters, endpointName)
            .Select(binding => binding.Target);

    internal async Task<string?> ApplyDeckAsync(string target, string op, int? db, bool? flag,
        CancellationToken cancellationToken = default)
    {
        window.Dispatcher.VerifyAccess();
        cancellationToken.ThrowIfCancellationRequested();
        if (readOnly) return "readOnly";
        if (preview || closing || resizeSuspended || backend is not { } current) return "unavailable";
        // This calculation and the edit must use the same workspace. An in-flight import or UI edit
        // takes precedence, and deck adjustments are never queued against saved state.
        if (editingHardware || !workspaceRefresh.Wait(0)) return "busy";
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var snapshot = current.Read();
            if (!snapshot.Connected) return "unavailable";
            var binding = DeckHardwareBindings(snapshot, mixBus, CanEdit(snapshot), false, endpointName)
                .FirstOrDefault(binding => binding.Target.Id == target);
            if (binding is null) return "invalidTarget";
            string? error = PlanDeckHardwareEdit(binding, op, db, flag, out var edit);
            return error is null && edit is { } command ? await CommitHardwareAsync(current, command, cancellationToken) : error;
        }
        finally { workspaceRefresh.Release(); }
    }

    internal static IEnumerable<DeckHardwareBinding> DeckHardwareBindings(HardwareSnapshot? snapshot, int selectedMix,
        bool writable, bool includeMeters, Func<EndpointKey, string> name)
    {
        bool connected = snapshot?.Connected == true;
        bool canWrite = connected && writable && snapshot!.Armed;
        var workspace = snapshot?.Workspace;
        bool analogLinked = workspace?.Mixes is { } mixes && (uint)selectedMix < (uint)mixes.Length &&
            mixes[selectedMix] is { Length: > 0 } && mixes[selectedMix][0].Linked;
        HardwareLevel? Input(HardwareInput input) => workspace?.Inputs is { } inputs && (int)input < inputs.Length
            ? inputs[(int)input] : null;
        var analog1 = Input(HardwareInput.Analog1);
        var analog2 = Input(HardwareInput.Analog2);
        if (analogLinked) analog1 = analog2 = analog1 is not null && analog2 is not null ? PairLevel(analog1, analog2) : null;
        string analogName = name(EndpointKey.Analog);
        string AnalogName(int n) => analogName == EndpointKey.Analog.HardwareLabel ? $"Analog IN {n}" : $"{analogName} · IN {n}";
        yield return Fader("input:0", AnalogName(1), analog1, AnalogInputEdit(HardwareField.Level, 0, analogLinked), OffDb + 1, 20,
            mono: Peak(InputMeter(HardwareInput.Analog1)));
        yield return Fader("input:1", AnalogName(2), analog2, AnalogInputEdit(HardwareField.Level, 1, analogLinked), OffDb + 1, 20,
            mono: Peak(InputMeter(HardwareInput.Analog2)));
        yield return Fader("input:2", name(EndpointKey.Mobile), Input(HardwareInput.Mobile),
            new(HardwareSection.Input, HardwareField.Level, 0, Index: (int)HardwareInput.Mobile), OffDb + 1, 20,
            mono: Peak(InputMeter(HardwareInput.Mobile)));

        for (int slot = 0; slot < PhysicalOutputs.Length; slot++)
            foreach (var binding in Output($"output:{slot}", WorkspaceOutputName(snapshot, PhysicalOutputs[slot]), PhysicalOutputs[slot],
                         MinPhysicalOutputDb, MaxPhysicalOutputDb))
                yield return binding;
        for (int slot = 0; slot < LoopbackOutputs.Length; slot++)
            foreach (var binding in Output($"hwloop:{slot}", name(EndpointKey.Loopback(slot)), LoopbackOutputs[slot], OffDb + 1, 20))
                yield return binding;

        yield return Gate("gate:headphones", "OutputHeadphones", HardwareField.Headphones);
        yield return Gate("gate:trs", "OutputTrs", HardwareField.LineOut);
        yield return Gate("gate:aux", "OutputAux", HardwareField.Aux);

        DeckHardwareBinding Fader(string id, string caption, HardwareLevel? level, HardwareEdit edit, int min, int max,
            double? left = null, double? right = null, double? mono = null)
        {
            bool available = connected && level is not null;
            var target = new DeckTarget(id, caption, available, available && canWrite, Db: level?.Db, Muted: level?.Muted,
                Off: level is null ? null : level.Db == OffDb, MinDb: min, MaxDb: max).WithMeterPeaks(left, right, mono);
            return new(target, edit);
        }

        IEnumerable<DeckHardwareBinding> Output(string id, string caption, HardwareOutput output, int min, int max)
        {
            var strip = SupportsOutputGain(output) ? OutputLevels(snapshot, output) : null;
            double? left = SupportsOutputMeter(output) ? Peak(OutputMeter(output, 0)) : null;
            double? right = SupportsOutputMeter(output) ? Peak(OutputMeter(output, 1)) : null;
            var edit = new HardwareEdit(HardwareSection.Output, HardwareField.Level, 0, Index: (int)output);
            yield return Fader(id, caption, strip?.Linked == true ? PairLevel(strip.Left, strip.Right) : null,
                edit with { Side = -1 }, min, max, left, right);
            yield return Fader(id + ":l", caption + " · L", strip?.Linked == false ? strip.Left : null, edit, min, max, left: left);
            yield return Fader(id + ":r", caption + " · R", strip?.Linked == false ? strip.Right : null,
                edit with { Side = 1 }, min, max, right: right);
        }

        DeckHardwareBinding Gate(string id, string captionKey, HardwareField field)
        {
            bool? enabled = null;
            if (SupportsMainGate(field) && OutputLevels(snapshot, HardwareOutput.Main) is not null &&
                snapshot?.Values.TryGetValue(MainGate(field), out int flag) == true && flag is 0 or 1)
                enabled = flag == 1;
            bool available = connected && enabled.HasValue;
            return new(new(id, L10n.Text(captionKey), available, available && canWrite, Enabled: enabled),
                new(HardwareSection.Output, field, 0, Index: (int)HardwareOutput.Main));
        }

        double? Peak(ushort selector) =>
            connected && includeMeters && snapshot!.Meters.TryGetValue(selector, out int value) ? value : null;
    }

    private static HardwareLevel PairLevel(HardwareLevel left, HardwareLevel right) =>
        new(Math.Min(left.Db, right.Db), Muted: left.Muted || right.Muted);

    internal static string? PlanDeckHardwareEdit(DeckHardwareBinding binding, string op, int? db, bool? flag, out HardwareEdit? edit)
    {
        edit = null;
        var target = binding.Target;
        if (!target.Available) return "unavailable";
        if (!target.Writable) return "locked";
        if (target.Enabled is bool enabled)
        {
            if (op is not ("toggleGate" or "gate")) return "unsupported";
            if (db.HasValue || (op == "gate") != flag.HasValue) return "invalidValue";
            edit = binding.Edit with { Value = (flag ?? !enabled) ? 1 : 0 };
            return null;
        }
        switch (op)
        {
            case "adjust":
            case "set":
                if (db is not int value || flag.HasValue || target.MinDb is not int min || target.MaxDb is not int max)
                    return "invalidValue";
                if (op == "set")
                {
                    if (value < min || value > max) return "invalidValue";
                }
                else
                {
                    if (value == 0 || target.Off == true && value < 0) return null;
                    long basis = target.Off == true ? min - 1L : (int)target.Db!.Value;
                    value = (int)Math.Clamp(basis + value, min, max);
                }
                edit = binding.Edit with { Value = value };
                return null;
            case "toggleMute":
            case "mute":
                if (db.HasValue || (op == "mute") != flag.HasValue || target.Muted is not bool muted) return "invalidValue";
                edit = binding.Edit with { Field = HardwareField.Mute, Value = (flag ?? !muted) ? 1 : 0 };
                return null;
            default: return "unsupported";
        }
    }
}
