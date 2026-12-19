using ToppingEnhanced.Core.Native;

namespace ToppingEnhanced.Core.Dsp;

public sealed class LiveTusbMixerBackend : IMixerBackend
{
    private readonly TusbAudioApi api;
    private readonly Lock meterGate = new();
    private readonly bool readOnly;
    private bool meterCleanup;
    private bool disposed;
    public string InstanceId => api.InstanceId;
    public string DriverVersion => api.Version;
    public ulong ProtocolVersion { get; }
    public MixerCounts Counts { get; }

    public LiveTusbMixerBackend(string? expectedInstance = null, bool readOnly = false)
    {
        this.readOnly = readOnly;
        api = new TusbAudioApi(expectedInstance);
        try
        {
            var version = DspMixerProtocol.Scalar(42);
            api.Get(version);
            ProtocolVersion = DspMixerProtocol.ReadVersion(version);
            if (ProtocolVersion != 2) throw new IOException($"Unexpected mixer protocol {ProtocolVersion}.");
            int ReadCount(uint property) => checked((int)ReadScalar(property));
            Counts = new(ReadCount(100), ReadCount(101), ReadCount(102), ReadCount(103), ReadCount(104), ReadCount(105));
        }
        catch
        {
            api.Dispose();
            throw;
        }
    }

    private uint ReadScalar(uint property)
    {
        var packet = DspMixerProtocol.Scalar(property);
        api.Get(packet);
        return DspMixerProtocol.ReadScalar(packet, property);
    }

    public uint[] ReadRoutes(IReadOnlyList<MatrixRoute> routes)
    {
        var packet = DspMixerProtocol.Matrix(routes);
        api.Get(packet);
        return DspMixerProtocol.ReadGains(packet, 200, routes.Count);
    }

    public void WriteRoutes(IReadOnlyList<MatrixRoute> routes, IReadOnlyList<uint> gains) =>
        Write(DspMixerProtocol.Matrix(routes, gains));

    public uint[] ReadOutputs(IReadOnlyList<ChannelAddress> outputs)
    {
        var packet = DspMixerProtocol.Outputs(outputs);
        api.Get(packet);
        return DspMixerProtocol.ReadGains(packet, 201, outputs.Count);
    }

    public void WriteOutputs(IReadOnlyList<ChannelAddress> outputs, IReadOnlyList<uint> gains) =>
        Write(DspMixerProtocol.Outputs(outputs, gains));

    public bool ReadMetering() => ReadScalar(300) != 0;

    public bool HasCurrentTopology() => ReadScalar(104) == Counts.VirtIn && ReadScalar(105) == Counts.VirtOut;

    public void Invalidate()
    {
        lock (meterGate)
        {
            meterCleanup = false;
            api.Invalidate();
        }
    }

    public void SetMetering(bool enabled)
    {
        lock (meterGate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            EnsureWritable();
            SetMeteringCore(enabled);
        }
    }

    private void Write(byte[] packet)
    {
        EnsureWritable();
        api.Set(packet);
    }

    private void EnsureWritable()
    {
        if (readOnly) throw new InvalidOperationException("The DSP connection is read-only.");
    }

    private void SetMeteringCore(bool enabled)
    {
        if (enabled) meterCleanup = true;
        api.Set(DspMixerProtocol.Scalar(300, enabled ? 1u : 0u));
        meterCleanup = enabled;
    }

    internal Func<double[]> PrepareMeters(MeterAddress[] selectors) =>
        DspMixerProtocol.PrepareMeters(selectors, api.Get);

    public double[] ReadMeters(IReadOnlyList<MeterAddress> addresses)
    {
        var packet = DspMixerProtocol.Meters(addresses);
        api.Get(packet);
        return DspMixerProtocol.ReadMeters(packet, addresses.Count);
    }

    public void Dispose()
    {
        lock (meterGate)
        {
            if (disposed) return;
            disposed = true;
            try { if (meterCleanup) SetMeteringCore(false); }
            catch (IOException) { /* A disconnected driver cannot accept the disable request. */ }
            finally { api.Dispose(); }
        }
    }
}
