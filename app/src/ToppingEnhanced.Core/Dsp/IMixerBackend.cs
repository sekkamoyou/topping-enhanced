namespace ToppingEnhanced.Core.Dsp;

public interface IMixerBackend : IDisposable
{
    string InstanceId { get; }
    string DriverVersion { get; }
    ulong ProtocolVersion { get; }
    MixerCounts Counts { get; }
    uint[] ReadRoutes(IReadOnlyList<MatrixRoute> routes);
    void WriteRoutes(IReadOnlyList<MatrixRoute> routes, IReadOnlyList<uint> gains);
    uint[] ReadOutputs(IReadOnlyList<ChannelAddress> outputs);
    void WriteOutputs(IReadOnlyList<ChannelAddress> outputs, IReadOnlyList<uint> gains);
    bool ReadMetering();
    void SetMetering(bool enabled);
    double[] ReadMeters(IReadOnlyList<MeterAddress> addresses);
}
