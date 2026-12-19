using System.Buffers.Binary;

namespace ToppingEnhanced.Core.Dsp;

public enum ChannelGroup : byte { App, Device, Virtual }
public readonly record struct ChannelAddress(ChannelGroup Group, byte Index);
public readonly record struct MatrixRoute(ChannelAddress Input, ChannelAddress Output);
public readonly record struct MeterAddress(bool Output, ChannelAddress Channel);
public sealed record MixerCounts(int DevOut, int DevIn, int AppIn, int AppOut, int VirtIn, int VirtOut);

public static class DspMixerProtocol
{
    public const uint Unity = 0x01000000;
    public const uint MaxGain = 0x04000000;
    public const double MinFaderDb = -72;
    public const double FaderOffPosition = -0.02;
    public static readonly double MaxFaderDb = 20 * Math.Log10(4);
    public const double MeterFloor = -120;
    private const double UnitySliderPosition = 0.82;

    public static byte[] Scalar(uint property, uint value = 0)
    {
        var packet = Header(property, property == 42 ? 8 : 4);
        BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(8), value);
        return packet;
    }

    private static byte[] Header(uint property, int payload)
    {
        var bytes = new byte[checked(8 + payload)];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, 0x4D);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4), property);
        return bytes;
    }

    public static uint ReadScalar(ReadOnlySpan<byte> bytes, uint property)
    {
        Require(bytes, property, property == 42 ? 16 : 12);
        return BinaryPrimitives.ReadUInt32LittleEndian(bytes[8..]);
    }

    public static ulong ReadVersion(ReadOnlySpan<byte> bytes)
    {
        Require(bytes, 42, 16);
        return BinaryPrimitives.ReadUInt64LittleEndian(bytes[8..]);
    }

    public static byte[] Matrix(IReadOnlyList<MatrixRoute> routes, IReadOnlyList<uint>? gains = null)
    {
        CheckCount(routes.Count, gains);
        var packet = Header(200, checked(8 * routes.Count));
        for (int i = 0; i < routes.Count; i++)
        {
            var record = packet.AsSpan(8 + 8 * i, 8);
            var route = routes[i];
            WriteAddress(record, route.Input);
            WriteAddress(record[2..], route.Output);
            if (gains is not null) BinaryPrimitives.WriteUInt32LittleEndian(record[4..], Math.Min(gains[i], MaxGain));
        }
        return packet;
    }

    public static byte[] Outputs(IReadOnlyList<ChannelAddress> outputs, IReadOnlyList<uint>? gains = null)
    {
        CheckCount(outputs.Count, gains);
        var packet = Header(201, checked(6 * outputs.Count));
        for (int i = 0; i < outputs.Count; i++)
        {
            var record = packet.AsSpan(8 + 6 * i, 6);
            WriteAddress(record, outputs[i]);
            if (gains is not null) BinaryPrimitives.WriteUInt32LittleEndian(record[2..], Math.Min(gains[i], MaxGain));
        }
        return packet;
    }

    public static uint[] ReadGains(ReadOnlySpan<byte> bytes, uint property, int count)
    {
        int stride = property switch { 200 => 8, 201 => 6, _ => throw new ArgumentOutOfRangeException(nameof(property)) };
        Require(bytes, property, checked(8 + stride * count));
        var gains = new uint[count];
        for (int i = 0; i < count; i++)
            gains[i] = BinaryPrimitives.ReadUInt32LittleEndian(bytes[(8 + stride * (i + 1) - 4)..]);
        return gains;
    }

    public static byte[] Meters(IReadOnlyList<MeterAddress> meters)
    {
        var packet = Header(301, checked(8 * meters.Count));
        for (int i = 0; i < meters.Count; i++)
        {
            var record = packet.AsSpan(8 + 8 * i, 8);
            BinaryPrimitives.WriteUInt32LittleEndian(record, meters[i].Output ? 1u : 0u);
            WriteAddress(record[4..], meters[i].Channel);
        }
        return packet;
    }

    public static double[] ReadMeters(ReadOnlySpan<byte> bytes, int count)
    {
        Require(bytes, 301, checked(8 + 8 * count));
        var result = new double[count];
        DecodeLevels(bytes, result);
        return result;
    }

    private static void DecodeLevels(ReadOnlySpan<byte> bytes, Span<double> result)
    {
        for (int i = 0; i < result.Length; i++)
            result[i] = MeterToDb(BinaryPrimitives.ReadUInt16LittleEndian(bytes[(14 + i * 8)..]));
    }

    // The caller owns the scratch result until the next synchronous query.
    internal static Func<double[]> PrepareMeters(MeterAddress[] selectors, Action<byte[]> get)
    {
        var request = Meters(selectors);
        var packet = new byte[request.Length];
        var levels = new double[selectors.Length];
        return () =>
        {
            request.CopyTo(packet, 0); // The driver can overwrite every byte, even on failure.
            get(packet);
            Require(packet, 301, request.Length);
            DecodeLevels(packet, levels);
            return levels;
        };
    }

    // Firmware returns a signed centi-dB RMS level with a -120 dB floor and +6 dB calibration.
    public static double MeterToDb(ushort raw) => Math.Max(MeterFloor, unchecked((short)raw) / 100.0);
    public static uint DbToGain(double db)
    {
        if (double.IsNaN(db)) throw new ArgumentOutOfRangeException(nameof(db));
        return (uint)Math.Round(Math.Min(MaxGain, Unity * Math.Pow(10, db / 20)), MidpointRounding.AwayFromZero);
    }

    public static double GainToDb(uint gain) => gain == 0 ? double.NegativeInfinity : 20 * Math.Log10((double)gain / Unity);

    // Put unity high on the control and allocate more travel to normal listening levels.
    public static double SliderToDb(double slider)
    {
        double position = Math.Clamp(slider, 0, 1);
        return position <= UnitySliderPosition
            ? MinFaderDb * Math.Pow(1 - position / UnitySliderPosition, 2)
            : MaxFaderDb * ((position - UnitySliderPosition) / (1 - UnitySliderPosition));
    }

    public static double DbToSlider(double db)
    {
        double value = Math.Clamp(db, MinFaderDb, MaxFaderDb);
        return value <= 0
            ? UnitySliderPosition * (1 - Math.Sqrt(value / MinFaderDb))
            : UnitySliderPosition + (1 - UnitySliderPosition) * (value / MaxFaderDb);
    }

    private static void WriteAddress(Span<byte> record, ChannelAddress address)
    {
        if (address.Group > ChannelGroup.Virtual) throw new ArgumentOutOfRangeException(nameof(address));
        record[0] = (byte)address.Group;
        record[1] = address.Index;
    }

    private static void CheckCount(int count, IReadOnlyList<uint>? gains)
    {
        if (gains is not null && gains.Count != count) throw new ArgumentException("One gain per selector is required.");
    }

    private static void Require(ReadOnlySpan<byte> bytes, uint property, int length)
    {
        if (bytes.Length != length || BinaryPrimitives.ReadUInt32LittleEndian(bytes) != 0x4D ||
            BinaryPrimitives.ReadUInt32LittleEndian(bytes[4..]) != property)
            throw new InvalidDataException("Unexpected TUSBAudio DSP response header or size.");
    }
}
