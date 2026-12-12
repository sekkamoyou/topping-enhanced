using ToppingEnhanced.Core.Models;

namespace ToppingEnhanced.Core.Dsp;

public sealed class MockMixerBackend : IMixerBackend
{
    private readonly Dictionary<MatrixRoute, uint> matrix = new();
    private readonly Dictionary<ChannelAddress, uint> master = new();
    private bool meters;
    public string InstanceId => "mock";
    public string DriverVersion => "Simulation";
    public ulong ProtocolVersion => 2;
    public MixerCounts Counts { get; }
    public MockMixerBackend(int pairs = VirtualChannels.DefaultVirtualPairs) : this(pairs, streamMix: false) { }

    public MockMixerBackend(int pairs, bool streamMix)
    {
        if (streamMix && pairs != VirtualChannels.MaxVirtualPairs) throw new ArgumentOutOfRangeException(nameof(pairs));
        Counts = new(8, 10, 8, 10, pairs * 2, pairs * 2 + (streamMix ? 2 : 0));
    }
    public int RouteWriteCount { get; private set; }
    public int MeterWriteCount { get; private set; }

    public uint[] ReadRoutes(IReadOnlyList<MatrixRoute> routes) => routes.Select(r => matrix.GetValueOrDefault(r)).ToArray();
    public void WriteRoutes(IReadOnlyList<MatrixRoute> routes, IReadOnlyList<uint> gains)
    {
        if (routes.Count != gains.Count) throw new ArgumentException("Route count does not match gains.");
        for (int i = 0; i < routes.Count; i++) matrix[routes[i]] = Math.Min(gains[i], DspMixerProtocol.MaxGain);
        RouteWriteCount += routes.Count;
    }

    public uint[] ReadOutputs(IReadOnlyList<ChannelAddress> outputs) =>
        outputs.Select(a => master.GetValueOrDefault(a, DspMixerProtocol.Unity)).ToArray();

    public void WriteOutputs(IReadOnlyList<ChannelAddress> outputs, IReadOnlyList<uint> gains)
    {
        if (outputs.Count != gains.Count) throw new ArgumentException("Output count does not match gains.");
        for (int i = 0; i < outputs.Count; i++) master[outputs[i]] = Math.Min(gains[i], DspMixerProtocol.MaxGain);
    }

    public bool ReadMetering() => meters;
    public void SetMetering(bool enabled)
    {
        meters = enabled;
        MeterWriteCount++;
    }
    public double[] ReadMeters(IReadOnlyList<MeterAddress> addresses) =>
        addresses.Select(a => meters ? -22 + 10 * Math.Sin(Environment.TickCount64 / 550.0 + a.Channel.Index) : -120).ToArray();
    public void Dispose() => meters = false;
}
