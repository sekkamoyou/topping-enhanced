using System.Collections.Concurrent;
using System.Threading.Channels;

namespace ToppingEnhanced.Core.Hardware;

public sealed class MockHidTransport : IHidTransport
{
    private readonly Channel<byte[]> reports = Channel.CreateUnbounded<byte[]>();
    private readonly ConcurrentQueue<byte[]> writes = new();
    public string DevicePath => "Mock E2x2 OTG";
    public byte[][] Writes => writes.ToArray();

    public void QueueReport(byte[] report) => reports.Writer.TryWrite((byte[])report.Clone());
    public void Disconnect() => reports.Writer.TryComplete();

    public async ValueTask<int> ReadAsync(Memory<byte> report, CancellationToken cancellationToken)
    {
        if (!await reports.Reader.WaitToReadAsync(cancellationToken).ConfigureAwait(false)) return 0;
        var next = await reports.Reader.ReadAsync(cancellationToken).ConfigureAwait(false);
        next.CopyTo(report);
        return next.Length;
    }

    public ValueTask WriteAsync(ReadOnlyMemory<byte> report, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        writes.Enqueue(report.ToArray());
        return ValueTask.CompletedTask;
    }

    public ValueTask DisposeAsync() { Disconnect(); return ValueTask.CompletedTask; }
}

public sealed class MockHardwareDriver : IHardwareDriver
{
    private HardwareDriverState state = new("Mock E2x2 OTG", "5.74.0.0", 44100, 512,
        Array.AsReadOnly(new[] { 44100, 48000, 88200, 96000, 176400, 192000 }),
        Array.AsReadOnly(new[] { 8, 16, 32, 64, 128, 256, 512, 1024, 2048 }));
    public HardwareDriverState Read() => state;
    public void SetSampleRate(int hertz)
    {
        if (!state.SampleRates.Contains(hertz)) throw new ArgumentOutOfRangeException(nameof(hertz));
        state = state with { SampleRate = hertz };
    }

    public void SetBufferSize(int frames)
    {
        if (!state.BufferSizes.Contains(frames)) throw new ArgumentOutOfRangeException(nameof(frames));
        state = state with { BufferSize = frames };
    }

    public void Dispose() { }
}
