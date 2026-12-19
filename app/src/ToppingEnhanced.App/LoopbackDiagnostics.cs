using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using ToppingEnhanced.Core.Endpoints;

namespace ToppingEnhanced.App;

// Per-stream state survives one-second reporting boundaries. Position jumps and
// timestamp errors are distinct signals, neither proves damage to the waveform.
internal sealed class LoopbackCounters(int rate)
{
    internal struct Interval
    {
        public long Frames, Skipped, Repeated;
        public int Packets, Discontinuities, InvalidTimes, ClockJumps;
        public double MaxClockErrorMs, MaxDeliveryGapMs;
        public DateTimeOffset? FirstIssueUtc;
    }

    private Interval current;
    private bool received;
    private ulong? nextPosition;
    private ulong? previousTime;
    private uint previousFrames;
    private long? lastDelivery;

    internal void Add(uint frames, uint flags, ulong position, ulong qpc100ns, long delivered)
    {
        bool issue = false;
        if (lastDelivery is long last)
        {
            double gap = Stopwatch.GetElapsedTime(last, delivered).TotalMilliseconds;
            current.MaxDeliveryGapMs = Math.Max(current.MaxDeliveryGapMs, gap);
        }
        lastDelivery = delivered;
        current.Packets++;
        current.Frames += frames;
        // Some clients flag the first packet when a new stream starts.
        if (received && (flags & 1) != 0)
        {
            current.Discontinuities++;
            issue = true;
        }
        received = true;
        if ((flags & 4) != 0 || qpc100ns == 0)
        {
            current.InvalidTimes++;
            issue = true;
            nextPosition = previousTime = null;
        }
        else
        {
            if (nextPosition is ulong expected && position != expected)
            {
                if (position > expected) current.Skipped += (long)(position - expected);
                else current.Repeated += (long)(expected - position);
                issue = true;
            }
            if (previousTime is ulong prior)
            {
                double error = Math.Abs(((double)qpc100ns - prior) / 10000 - previousFrames * 1000.0 / rate);
                current.MaxClockErrorMs = Math.Max(error, current.MaxClockErrorMs);
                if (error >= 1) { current.ClockJumps++; issue = true; }
            }
            nextPosition = position + frames;
            previousTime = qpc100ns;
            previousFrames = frames;
        }
        if (issue) current.FirstIssueUtc ??= DateTimeOffset.UtcNow;
    }

    internal Interval Take()
    {
        var result = current;
        current = default;
        return result;
    }
}

internal sealed class LoopbackDiagnostics
{
    private const string Header = "utc_end,profile,rate_hz,packets,frames,position_forward_frames,position_backward_frames,discontinuities,invalid_timestamps,clock_jumps,max_clock_error_ms,max_delivery_gap_ms,first_issue_utc,max_exchange_ms,mark_utc";
    private long maxExchangeTicks;
    private long markedAt;

    internal void Mark() => Interlocked.Exchange(ref markedAt, DateTime.UtcNow.Ticks);

    // A single UI dispatcher completes mixer exchanges. The observer consumes the peak once per interval.
    internal void ExchangeCompleted(long started)
    {
        long elapsed = Stopwatch.GetTimestamp() - started;
        long peak = Volatile.Read(ref maxExchangeTicks);
        while (peak < elapsed)
        {
            long before = Interlocked.CompareExchange(ref maxExchangeTicks, elapsed, peak);
            if (before == peak) break;
            peak = before;
        }
    }

    internal static AudioEndpoint[] SelectInputs(IEnumerable<VirtualEndpointState> endpoints)
    {
        var inputs = endpoints.Where(e => e.State == EndpointState.Active &&
            e.Endpoint.Key is { Flow: AudioFlow.Capture, Profile: >= 3 and <= 5 }).Select(e => e.Endpoint)
            .OrderBy(e => e.Key!.Value.Profile).ToArray();
        if (inputs.Length == 0 || inputs.Select(e => e.Key).Distinct().Count() != inputs.Length ||
            inputs.Select(e => e.InstancePath).Distinct(StringComparer.OrdinalIgnoreCase).Count() != 1)
            throw new InvalidOperationException("Expected unique hardware loopbacks on one TOPPING device.");
        return inputs;
    }

    internal async Task RunAsync(string path, CancellationToken stop, Action ready)
    {
        stop.ThrowIfCancellationRequested();
        // Never wait for storage on the packet thread. Abort if the writer falls behind.
        var rows = Channel.CreateBounded<string>(new BoundedChannelOptions(180)
        {
            SingleReader = true, SingleWriter = true
        });
        using var quit = CancellationTokenSource.CreateLinkedTokenSource(stop);
        quit.CancelAfter(TimeSpan.FromHours(4));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var file = new StreamWriter(new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read));
        file.AutoFlush = true;
        file.WriteLine(Header);
        var capture = Task.Factory.StartNew(() =>
        {
            try { Observe(rows.Writer, quit.Token, ready); }
            finally { rows.Writer.TryComplete(); }
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        try
        {
            await foreach (var row in rows.Reader.ReadAllAsync().ConfigureAwait(false)) file.WriteLine(row);
        }
        finally
        {
            quit.Cancel();
            await capture.ConfigureAwait(false);
        }
    }

    private void Observe(ChannelWriter<string> rows, CancellationToken stop, Action ready)
    {
        var inputs = SelectInputs(WindowsEndpointAccess.ReadEndpointStates());
        var profiles = inputs.Select(e => e.Key!.Value.StorageKey).ToArray();
        var streams = new List<Wasapi>();
        try
        {
            foreach (var input in inputs)
            {
                if (stop.IsCancellationRequested) return;
                var stream = new Wasapi(input.Id);
                streams.Add(stream);
                stream.Start(capture: true);
            }
            var counters = streams.Select(s => new LoopbackCounters(s.Rate)).ToArray();
            WaitHandle[] events = [stop.WaitHandle, .. streams.Select(s => s.Ready)];
            ready();
            long last = Stopwatch.GetTimestamp();
            while (true)
            {
                int signal = WaitHandle.WaitAny(events, 250);
                if (signal != 0 && signal != WaitHandle.WaitTimeout)
                {
                    int index = signal - 1;
                    var client = streams[index].Capture!;
                    // Bound each pass so a stuck device cannot prevent cancellation.
                    for (int packet = 0; packet < 32 && !stop.IsCancellationRequested; packet++)
                    {
                        client.GetNextPacketSize(out uint size);
                        if (size == 0) break;
                        client.GetBuffer(out _, out uint frames, out uint flags, out ulong position, out ulong qpc);
                        try { counters[index].Add(frames, flags, position, qpc, Stopwatch.GetTimestamp()); }
                        finally { client.ReleaseBuffer(frames); }
                    }
                }
                long now = Stopwatch.GetTimestamp();
                if (signal != 0 && Stopwatch.GetElapsedTime(last, now) < TimeSpan.FromSeconds(1)) continue;
                last = now;
                var utc = DateTimeOffset.UtcNow;
                long mark = Interlocked.Exchange(ref markedAt, 0);
                string marker = mark == 0 ? "" : new DateTime(mark, DateTimeKind.Utc).ToString("O", CultureInfo.InvariantCulture);
                double exchange = Interlocked.Exchange(ref maxExchangeTicks, 0) * 1000.0 / Stopwatch.Frequency;
                for (int i = 0; i < streams.Count; i++)
                {
                    var sample = counters[i].Take();
                    if (signal == 0 && sample.Packets == 0 && mark == 0) continue;
                    string row = FormattableString.Invariant(
                        $"{utc:O},{profiles[i]},{streams[i].Rate},{sample.Packets},{sample.Frames},{sample.Skipped},{sample.Repeated},{sample.Discontinuities},{sample.InvalidTimes},{sample.ClockJumps},{sample.MaxClockErrorMs:F3},{sample.MaxDeliveryGapMs:F3},{sample.FirstIssueUtc:O},{exchange:F3},{marker}");
                    if (!rows.TryWrite(row)) throw new IOException("Loopback diagnostics writer fell behind.");
                }
                if (signal == 0) break;
            }
        }
        finally { foreach (var stream in streams) stream.Dispose(); }
    }
}
