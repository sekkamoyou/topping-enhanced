namespace ToppingEnhanced.Core.Hardware;

public interface IHardwareControlBackend : IAsyncDisposable
{
    HardwareSnapshot Read();
    ValueTask RefreshAsync(CancellationToken cancellationToken = default);
    void Arm(bool armed);
    void Import(HardwareWorkspace workspace);
    ValueTask MergeWorkspaceAsync(HardwareWorkspace workspace, CancellationToken cancellationToken = default);
    ValueTask EditAsync(HardwareEdit edit, CancellationToken cancellationToken = default);
}

public interface IHardwareDriver : IDisposable
{
    HardwareDriverState Read();
    void SetSampleRate(int hertz);
    void SetBufferSize(int frames);
}

public interface IHidTransport : IAsyncDisposable
{
    string DevicePath { get; }
    ValueTask<int> ReadAsync(Memory<byte> report, CancellationToken cancellationToken);
    ValueTask WriteAsync(ReadOnlyMemory<byte> report, CancellationToken cancellationToken);
}
