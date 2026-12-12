using System.Buffers.Binary;

namespace ToppingEnhanced.Core.Hardware;

public enum HardwareInput { Analog1, Mobile, Analog2 }
public enum HardwareOutput { Main, Mobile, Loopback12, Loopback34, Loopback56, Optical = 5 }
public enum HardwareInputSwitch { Monitor = 1, Phantom = 2, Instrument = 3 }
public enum HardwareField
{
    Monitor, Phantom, Instrument, Level, Pan, Link, Mute, Solo, Phase, Source, PhoneGain,
    Headphones, LineOut, Aux, SampleRate, BufferSize, LoopbackTap
}
public enum HardwareSection { Input, Mix, Output, Device }

public readonly record struct HidMessage(ushort Selector, int Value);
public readonly record struct HardwareEdit(HardwareSection Section, HardwareField Field, int Value,
    int Index = 0, int Side = 0, int Bus = 0, bool Confirmed = false);

public static class E2x2OtgHidProtocol
{
    public const int ReportLength = 17;
    public const int OffDb = -111;
    // Vendor output fader positions 1..90 encode -89..0 dB. Position 0 sends a zero coefficient.
    public const int MinPhysicalOutputDb = -89;
    public const int MaxPhysicalOutputDb = 0;
    public const ushort MonitorBlend = 0x3503;
    public const ushort PhoneGain = 0x3502;
    public const int UnityGain = 0x02000000;
    public static IReadOnlyList<int> SourceIds { get; } = Array.AsReadOnly(new[] { 1, 2, 3, 5, 7, 8, 9, 10, 11, 12, 13, 14 });
    private static readonly (ushort Source, ushort LeftGain, ushort RightGain, ushort LeftMeter, ushort RightMeter)[] OutputControls =
    [
        (0x3501, 0x3103, 0x3203, 0x3102, 0x3202),
        (0x3601, 0x3303, 0x3403, 0x3302, 0x3402),
        (0x5701, 0x5103, 0x5203, 0x5102, 0x5202),
        (0x5801, 0x5303, 0x5403, 0x5302, 0x5402),
        (0x5901, 0x5503, 0x5603, 0x5502, 0x5602),
        // OUT56/S/PDIF (0x1273E0): source sender 0x127690, gain sender 0x180730, meter decoder 0x128020.
        (0x5C01, 0x5A03, 0x5B03, 0x5A02, 0x5B02)
    ];

    // Audited ToppingPro.exe amplitude table at RVAs 0x614DDA0 and 0x614DF60.
    private static readonly int[] Attenuation = [
        1000000, 891251, 794328, 707946, 630957, 562341, 501187, 446684, 398107, 354813, 316228, 281838,
        251189, 223872, 199526, 177828, 158489, 141254, 125893, 112202, 100000, 89125, 79433, 70795,
        63096, 56234, 50119, 44668, 39811, 35481, 31623, 28184, 25119, 22387, 19953, 17783,
        15849, 14125, 12589, 11220, 10000, 8913, 7943, 7079, 6310, 5623, 5012, 4467,
        3981, 3548, 3162, 2818, 2512, 2239, 1995, 1778, 1585, 1413, 1259, 1122,
        1000, 891, 794, 708, 631, 562, 501, 447, 398, 355, 316, 282,
        251, 224, 200, 178, 158, 141, 126, 112, 100, 89, 79, 71,
        63, 56, 50, 45, 40, 35, 32, 28, 25, 22, 20, 18,
        16, 14, 13, 11, 10, 9, 8, 7, 6, 6, 5, 4,
        4, 4, 3,
    ];
    private static readonly int[] Boost = [
        1000000, 1122018, 1258925, 1412538, 1584893, 1778279, 1995262, 2238721, 2511886, 2818383, 3162278, 3548134,
        3981072, 4466836, 5011872, 5623413, 6309573, 7079458, 7943282, 8912509, 10000000,
    ];

    public static byte[] Encode(HidMessage message)
    {
        if (message.Selector == 0) throw new ArgumentOutOfRangeException(nameof(message));
        byte[] report = [0, 0x22, 0x33, 0x20, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0x66, 0x77, 0];
        BinaryPrimitives.WriteUInt16BigEndian(report.AsSpan(6), message.Selector);
        BinaryPrimitives.WriteInt32BigEndian(report.AsSpan(8), message.Value);
        return report;
    }

    public static bool TryDecode(ReadOnlySpan<byte> report, out HidMessage message)
    {
        message = default;
        if (report.Length != ReportLength || report[0] != 0 || report[1] != 0x22 ||
            report[2] != 0x33 || report[14] != 0x66 || report[15] != 0x77)
            return false;
        ushort selector = BinaryPrimitives.ReadUInt16BigEndian(report[6..]);
        if (selector == 0) return false;
        message = new(selector, BinaryPrimitives.ReadInt32BigEndian(report[8..]));
        return true;
    }

    public static ushort InputSwitch(HardwareInput input, HardwareInputSwitch control)
    {
        if (!Enum.IsDefined(input) || !Enum.IsDefined(control) ||
            (input == HardwareInput.Mobile && control != HardwareInputSwitch.Monitor))
            throw new ArgumentOutOfRangeException(nameof(control));
        return (ushort)(0x2100 + ((int)input << 8) + (int)control);
    }

    public static ushort InputGain(HardwareInput input) => (ushort)(InputSwitch(input, HardwareInputSwitch.Monitor) + 4);
    public static ushort InputMeter(HardwareInput input) => (ushort)(InputGain(input) - 1);
    public static bool IsLoopbackOutput(HardwareOutput output) =>
        output is HardwareOutput.Loopback12 or HardwareOutput.Loopback34 or HardwareOutput.Loopback56;

    internal static int BoundOutputDb(HardwareOutput output, int db) =>
        db == OffDb || IsLoopbackOutput(output) ? db : Math.Clamp(db, MinPhysicalOutputDb, MaxPhysicalOutputDb);

    private static bool HasOutputControls(HardwareOutput output) => (uint)output < OutputControls.Length;
    public static bool SupportsOutputSource(HardwareOutput output) =>
        HasOutputControls(output) && OutputControls[(int)output].Source != 0;
    public static bool SupportsOutputGain(HardwareOutput output) =>
        HasOutputControls(output) && OutputControls[(int)output] is { LeftGain: not 0, RightGain: not 0 };
    public static bool SupportsOutputMeter(HardwareOutput output) =>
        HasOutputControls(output) && OutputControls[(int)output] is { LeftMeter: not 0, RightMeter: not 0 };

    public static ushort OutputSource(HardwareOutput output) => SupportsOutputSource(output)
        ? OutputControls[(int)output].Source : throw new ArgumentOutOfRangeException(nameof(output));

    public static ushort OutputGain(HardwareOutput output, int side)
    {
        if (!SupportsOutputGain(output)) throw new ArgumentOutOfRangeException(nameof(output));
        CheckSide(side);
        var controls = OutputControls[(int)output];
        return side == 0 ? controls.LeftGain : controls.RightGain;
    }

    public static ushort OutputMeter(HardwareOutput output, int side)
    {
        if (!SupportsOutputMeter(output)) throw new ArgumentOutOfRangeException(nameof(output));
        CheckSide(side);
        var controls = OutputControls[(int)output];
        return side == 0 ? controls.LeftMeter : controls.RightMeter;
    }

    // E2x2 OTG OUT12 gate sender 0x1802F0 uses active-high flags for these independent destinations.
    public static bool SupportsMainGate(HardwareField field) => field is HardwareField.Headphones or HardwareField.LineOut or HardwareField.Aux;
    public static ushort MainGate(HardwareField field) => field switch
    {
        HardwareField.Headphones => 0x3701,
        HardwareField.LineOut => 0x3703,
        HardwareField.Aux => 0x3705,
        _ => throw new ArgumentOutOfRangeException(nameof(field))
    };
    public static ushort PlaybackMeter(int pair, int side)
    {
        CheckSide(side);
        if (pair is < 0 or > 3) throw new ArgumentOutOfRangeException(nameof(pair));
        return (ushort)(0x4101 + ((pair * 2 + side) << 8));
    }

    public static ushort MixGain(int bus, int source, int sourceSide, int destinationSide)
    {
        CheckSide(sourceSide);
        CheckSide(destinationSide);
        if (bus is < 0 or > 3 || source is < 0 or > 5) throw new ArgumentOutOfRangeException(nameof(source));
        return (ushort)(0x6101 + ((2 * bus + destinationSide) << 8) + source * 2 + sourceSide);
    }
    private static void CheckSide(int side)
    {
        if (side is < 0 or > 1) throw new ArgumentOutOfRangeException(nameof(side));
    }

    public static bool IsMeter(ushort id) => id is 0x2104 or 0x2204 or 0x2304 ||
        (id & 0xff) == 1 && (id >> 8) is >= 0x41 and <= 0x48 ||
        (id & 0xff) == 2 && ((id >> 8) is >= 0x31 and <= 0x34 or >= 0x51 and <= 0x56 or 0x5A or 0x5B);

    public static bool IsStateFeedback(HidMessage message) => message.Selector switch
    {
        MonitorBlend => message.Value is >= 0 and <= 100,
        0x2101 or 0x2102 or 0x2103 or 0x2201 or 0x2301 or 0x2302 or 0x2303 or PhoneGain
            or 0x3701 or 0x3703 or 0x3705 => message.Value is 0 or 1,
        _ => OutputControls.Any(output => output.Source == message.Selector) && SourceIds.Contains(message.Value)
    };
    internal static bool IsWritableScalar(HidMessage message) =>
        message.Selector != MonitorBlend && IsStateFeedback(message);

    public static int MeterDb(int raw)
    {
        if (raw == 1) return -100;
        int db = raw / 10 - (raw % 10 == 0 ? 0 : 1);
        return db == -100 ? -99 : db;
    }

    private static float GainAmplitude(int db)
    {
        if (db == OffDb) return 0;
        if (db is < -110 or > 20) throw new ArgumentOutOfRangeException(nameof(db));
        int value = db <= 0 ? Attenuation[-db] : Boost[db];
        return (float)(value * 0.33554432);
    }

    public static int LinearGain(int db, bool phase = false) =>
        (phase ? -1 : 1) * (int)(GainAmplitude(db) * 100f);

    public static int MatrixGain(int db, int pan, int sourceSide, int destinationSide, bool phase)
    {
        CheckSide(sourceSide);
        CheckSide(destinationSide);
        if (pan is < 0 or > 100) throw new ArgumentOutOfRangeException(nameof(pan));
        int percent = sourceSide == destinationSide ? pan : 100 - pan;
        return (phase ? -1 : 1) * percent * (int)GainAmplitude(db);
    }
}
