using System;
using System.IO;
using System.IO.Pipes;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace ToppingEnhanced.App;

internal sealed class StreamDeckPipe : IDisposable
{
    private static readonly TimeSpan UpdatePeriod = TimeSpan.FromMilliseconds(90);
    private static readonly TimeSpan Heartbeat = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan WriteTimeout = TimeSpan.FromSeconds(2);
    private readonly NamedPipeServerStream pipe;
    private readonly CancellationTokenSource stopping = new();
    private readonly Func<CancellationToken, Task<DeckSnapshot>> snapshot;
    private readonly Func<DeckCommand, CancellationToken, Task<string?>> dispatch;
    private readonly Action<Exception>? report;
    private int disposed;

    internal Task Completion { get; }

    public StreamDeckPipe(string name, Func<CancellationToken, Task<DeckSnapshot>> snapshot,
        Func<DeckCommand, CancellationToken, Task<string?>> dispatch, Action<Exception>? report = null)
    {
        this.snapshot = snapshot;
        this.dispatch = dispatch;
        this.report = report;
        pipe = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        Completion = Task.Run(ListenAsync);
    }

    private async Task ListenAsync()
    {
        var token = stopping.Token;
        try
        {
            while (!token.IsCancellationRequested)
            {
                await pipe.WaitForConnectionAsync(token);
                try { await ServeAsync(token); }
                catch (Exception error) when (error is IOException or OperationCanceledException) { }
                finally
                {
                    if (!token.IsCancellationRequested) pipe.Disconnect();
                }
            }
        }
        catch (Exception error) when (token.IsCancellationRequested &&
            error is IOException or OperationCanceledException or ObjectDisposedException or InvalidOperationException) { }
        catch (Exception error) { report?.Invoke(error); }
    }

    private async Task ServeAsync(CancellationToken lifetime)
    {
        using var session = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
        var token = session.Token;
        using var writer = new SemaphoreSlim(1);
        var commands = Channel.CreateBounded<(DeckCommand? Command, string Id, string Error)>(new BoundedChannelOptions(32)
        {
            SingleWriter = true,
            SingleReader = true
        });
        int refresh = 0;
        var firstState = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task read = ReadCommandsAsync(commands.Writer, token);
        Task publish = PublishAsync();
        Task execute = ExecuteAsync();
        try { await Task.WhenAny(read, publish, execute); }
        finally { session.Cancel(); }
        await Task.WhenAll(read, publish, execute);

        async Task PublishAsync()
        {
            DeckSnapshot? previous = null;
            byte[]? frame = null;
            long sentAt = 0;
            while (!token.IsCancellationRequested)
            {
                var current = await snapshot(token);
                bool changed = !current.SameState(previous);
                if (Interlocked.Exchange(ref refresh, 0) != 0 || changed ||
                    Environment.TickCount64 - sentAt >= Heartbeat.TotalMilliseconds)
                {
                    if (changed || frame is null) frame = StreamDeckProtocol.Encode(current);
                    await WriteAsync(frame);
                    sentAt = Environment.TickCount64;
                    previous = current;
                }
                await Task.Delay(UpdatePeriod, token);
            }
        }

        async Task ExecuteAsync()
        {
            // The first state always precedes responses, including commands sent as soon as the pipe opens.
            await firstState.Task.WaitAsync(token);
            await foreach (var (command, id, parseError) in commands.Reader.ReadAllAsync(token))
            {
                token.ThrowIfCancellationRequested();
                string? error = parseError;
                if (command is not null)
                {
                    error = command.Op == "snapshot" ? null : await dispatch(command, token);
                }
                await WriteAsync(StreamDeckProtocol.Encode(new DeckResult(id, error is null, error)));
                if (command?.Op == "snapshot") Interlocked.Exchange(ref refresh, 1);
            }
        }

        async Task WriteAsync(byte[] json)
        {
            if (json.Length >= 65536) throw new IOException("Stream Deck response exceeds the frame limit.");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(WriteTimeout);
            await writer.WaitAsync(timeout.Token);
            try
            {
                var frame = new byte[json.Length + 1];
                json.CopyTo(frame, 0);
                frame[^1] = (byte)'\n';
                await pipe.WriteAsync(frame, timeout.Token);
                firstState.TrySetResult();
            }
            finally { writer.Release(); }
        }
    }

    private async Task ReadCommandsAsync(ChannelWriter<(DeckCommand?, string, string)> writer, CancellationToken token)
    {
        var chunk = new byte[1024];
        var request = new byte[StreamDeckProtocol.MaxRequestBytes];
        int length = 0;
        int bytes;
        while ((bytes = await pipe.ReadAsync(chunk, token)) != 0)
        {
            for (int i = 0; i < bytes; i++)
            {
                if (chunk[i] == (byte)'\n')
                {
                    var (command, id, error) = StreamDeckProtocol.Parse(request.AsMemory(0, length));
                    length = 0;
                    if (id is null || !writer.TryWrite((command, id, error)))
                        throw new IOException("Invalid or overloaded Stream Deck connection.");
                }
                else
                {
                    if (length == request.Length) throw new IOException("Stream Deck frame exceeds the request limit.");
                    request[length++] = chunk[i];
                }
            }
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        stopping.Cancel();
        pipe.Dispose();
        _ = Completion.ContinueWith(_ => stopping.Dispose(), TaskScheduler.Default);
    }
}
