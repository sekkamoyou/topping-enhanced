namespace ToppingEnhanced.Core.Hardware;

public sealed record HardwareDriverState(string InstanceId, string DriverVersion, int SampleRate, int BufferSize,
    IReadOnlyList<int> SampleRates, IReadOnlyList<int> BufferSizes);

public sealed record HardwareLevel(int Db, int Pan = 100, bool Muted = false, bool Solo = false, bool Phase = false)
{
    public HardwareLevel Change(HardwareField field, int value) => field switch
    {
        HardwareField.Level when value is >= E2x2OtgHidProtocol.OffDb and <= 20 => this with { Db = value },
        HardwareField.Pan when value is >= 0 and <= 100 => this with { Pan = value },
        HardwareField.Mute when value is 0 or 1 => this with { Muted = value == 1 },
        HardwareField.Solo when value is 0 or 1 => this with { Solo = value == 1 },
        HardwareField.Phase when value is 0 or 1 => this with { Phase = value == 1 },
        _ => throw new ArgumentOutOfRangeException(nameof(field))
    };
}

public sealed record HardwareStereo(HardwareLevel Left, HardwareLevel Right, bool Linked)
{
    public static bool Passes(HardwareStereo[] strips, int source, bool unmute = false)
    {
        var (left, right) = PassingSides(strips, source, unmute);
        return left || right;
    }

    public static (bool Left, bool Right) PassingSides(HardwareStereo[] strips, int source, bool unmute = false)
    {
        bool anySolo = strips.Any(strip => strip.Left.Solo || strip.Right.Solo);
        var input = strips[source];
        if (unmute) input = input with { Left = input.Left with { Muted = false }, Right = input.Right with { Muted = false } };
        return (Audible(input.Left, anySolo), Audible(input.Right, anySolo));
    }

    internal static bool Audible(HardwareLevel level, bool solo) =>
        level.Db > E2x2OtgHidProtocol.OffDb && !level.Muted && (!solo || level.Solo);

    public HardwareLevel Side(int side) => side switch
    {
        0 => Left,
        1 => Right,
        _ => throw new ArgumentOutOfRangeException(nameof(side))
    };

    public int PanPosition(int side) => side == 0 ? 100 - Left.Pan : Side(side).Pan;

    internal HardwareStereo LinkPhysicalOutput()
    {
        int db = Math.Min(Left.Db, Right.Db);
        bool muted = Left.Muted || Right.Muted;
        return this with
        {
            Left = Left with { Db = db, Muted = muted },
            Right = Right with { Db = db, Muted = muted },
            Linked = true
        };
    }

    public HardwareStereo Change(HardwareEdit edit)
    {
        if (edit.Field == HardwareField.Link && edit.Value is 0 or 1) return this with { Linked = edit.Value == 1 };
        if (edit.Side == -1 && edit.Field == HardwareField.Pan && edit.Value is >= 0 and <= 100)
            return this with
            {
                Left = Left with { Pan = Math.Min(100, (100 - edit.Value) * 2) },
                Right = Right with { Pan = Math.Min(100, edit.Value * 2) }
            };
        if (edit.Side == -1 || Linked && edit.Field is HardwareField.Level or HardwareField.Mute)
            return this with { Left = Left.Change(edit.Field, edit.Value), Right = Right.Change(edit.Field, edit.Value) };
        return edit.Side == 0 ? this with { Left = Left.Change(edit.Field, edit.Value) } :
            this with { Right = Side(edit.Side).Change(edit.Field, edit.Value) };
    }
}

public sealed record HardwareWorkspace(string Name, HardwareLevel[] Inputs, HardwareStereo[][] Mixes,
    HardwareStereo[] Outputs, IReadOnlyDictionary<ushort, int> Values)
{
    public string[] OutputNames { get; init; } = [];
    public string? SourcePath { get; init; }
    internal string? FileContents { get; init; }
    internal DateTime SourceWriteTimeUtc { get; init; }
}

public sealed record HardwareSnapshot(string DevicePath, bool Connected, bool Armed, HardwareDriverState Driver,
    HardwareWorkspace? Workspace, IReadOnlyDictionary<ushort, int> Values, IReadOnlyDictionary<ushort, int> Meters)
{
    public IReadOnlyDictionary<ushort, int> Observed { get; init; } = new Dictionary<ushort, int>();
}
