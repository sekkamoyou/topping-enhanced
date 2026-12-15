using System.Diagnostics;
using System.Runtime.InteropServices;

namespace LatencyProbe;

internal static class Timing
{
    // Quiet deterministic broadband marker, about -54 dBFS peak. Analyze left only.
    private static readonly float[] Pattern = MakePattern();
    private static float[] MakePattern()
    {
        var random = new Random(8756);
        return Enumerable.Range(0, 127).Select(_ => random.Next(2) == 0 ? -.002f : .002f).ToArray();
    }

    private static double NowMs() => Stopwatch.GetTimestamp() * (1000.0 / Stopwatch.Frequency);

    // Reject low correlation, ambiguous echoes and markers straddling a capture gap.
    internal static double? Detect(float[] audio, double[] time, int used, int rate, double sent)
    {
        int start = Array.BinarySearch(time, 0, used, sent);
        if (start < 0) start = ~start;
        double best = 0, second = 0;
        int index = -1;
        double norm = Pattern.Length * .002 * .002;
        for (int i = start; i + Pattern.Length <= used && time[i] < sent + 120; i++)
        {
            double dot = 0, power = 0;
            for (int j = 0; j < Pattern.Length; j++)
            {
                double sample = audio[i + j];
                dot += sample * Pattern[j];
                power += sample * sample;
            }
            if (power < 1e-12) continue;
            double score = Math.Abs(dot) / Math.Sqrt(norm * power);
            if (score > best) { second = best; best = score; index = i; }
            else if (score > second) second = score;
        }
        if (best < .7 || second > .90 * best) return null;
        double span = time[index + Pattern.Length - 1] - time[index];
        return Math.Abs(span - (Pattern.Length - 1) * 1000.0 / rate) <= .25 ? time[index] - sent : null;
    }

    public static void SelfTest()
    {
        foreach (int rate in new[] { 44100, 48000, 96000 })
        {
            var audio = new float[rate / 5];
            var times = Enumerable.Range(0, audio.Length).Select(i => 300 + i * 1000.0 / rate).ToArray();
            double? Find() => Detect(audio, times, audio.Length, rate, 300);
            if (Find() != null) throw new Exception("Silent input matched.");
            int offset = rate / 100 + 7;
            for (int i = 0; i < Pattern.Length; i++) audio[offset + i] = -.25f * Pattern[i];
            if (Find() is not double ms || Math.Abs(ms - offset * 1000.0 / rate) > .00001)
                throw new Exception("Incorrect delay.");
            Pattern.CopyTo(audio, offset + 500);
            if (Find() != null) throw new Exception("Ambiguous marker matched.");
            Array.Clear(audio, offset + 500, Pattern.Length);
            for (int i = offset + 50; i < times.Length; i++) times[i] += 2;
            if (Find() != null) throw new Exception("Gap matched.");
        }
    }

    public static object Measure(Wasapi output, Wasapi input, Wasapi? helper, bool loopback, int count)
    {
        int rate = output.Rate;
        if (input.Rate != rate) throw new InvalidOperationException("Capture and render mix rates must match.");
        int budget = checked((count + 15) * rate / 5);
        var audio = new float[budget];
        var time = new double[budget];
        var temp = new float[rate * 2];
        var send = new float[rate * 2];
        var sent = new double[count];
        var gaps = new List<double>(budget / 10);
        WaitHandle[] events = helper == null ? [output.Ready, input.Ready] : [output.Ready, input.Ready, helper.Ready];
        input.Start(capture: true, loopback: loopback);
        output.Start();
        uint period = output.Current();
        int used = 0, n = 0, offset = Pattern.Length, discontinuities = 0, invalid = 0, empty = 0;
        double last = 0, begin = NowMs() + 600, next = begin;
        while (true)
        {
            int signal = WaitHandle.WaitAny(events, 1000);
            double now = NowMs();
            if (signal == WaitHandle.WaitTimeout || now > begin + count * 200 + 1600)
                throw new TimeoutException("Audio events stalled.");
            if (signal == 2) helper!.Silence();
            if (signal == 0)
            {
                if (now >= begin && last > 0) gaps.Add(now - last);
                last = now;
                uint available = output.Available();
                if (available == 0) continue;
                if (now >= begin && available == output.Capacity) empty++;
                bool start = n < count && now >= next;
                if (start) offset = 0;
                bool marker = offset < Pattern.Length;
                if (marker)
                {
                    Array.Clear(send, 0, checked((int)available * 2));
                    for (int i = 0; i < available && offset < Pattern.Length; i++, offset++)
                        send[i * 2] = send[i * 2 + 1] = Pattern[offset];
                }
                output.Render!.GetBuffer(available, out nint buffer);
                if (marker) Marshal.Copy(send, 0, buffer, (int)available * 2);
                if (start)
                {
                    sent[n++] = NowMs();
                    next = begin + n * 200;
                }
                output.Render.ReleaseBuffer(available, marker ? 0u : 2u);
            }
            if (signal == 1)
            {
                var capture = input.Capture!;
                while (true)
                {
                    capture.GetNextPacketSize(out uint size);
                    if (size == 0) break;
                    capture.GetBuffer(out nint data, out uint frames, out uint flags, out _, out ulong qpc);
                    try
                    {
                        if (now >= begin && (flags & 1) != 0) discontinuities++;
                        if ((flags & 4) != 0 || qpc == 0) { invalid++; continue; }
                        bool silent = (flags & 2) != 0;
                        if (frames > rate || frames > budget - used) throw new IOException("Capture exceeded budget.");
                        if (!silent) Marshal.Copy(data, temp, 0, (int)frames * 2);
                        double first = qpc / 10000.0;
                        if (used > 0 && first <= time[used - 1]) throw new IOException("Non-monotonic capture timestamps.");
                        for (int i = 0; i < frames; i++, used++)
                        {
                            audio[used] = silent ? 0 : temp[i * 2];
                            time[used] = first + i * 1000.0 / rate;
                        }
                    }
                    finally { capture.ReleaseBuffer(frames); }
                }
            }
            if (n == count && now > sent[^1] + 170) break;
        }

        uint endPeriod = output.Current();
        output.Stop();
        input.Stop();
        helper?.Stop();
        var samples = sent.Select(t => Detect(audio, time, used, rate, t)).ToArray();
        double[] valid = samples.OfType<double>().Order().ToArray();
        gaps.Sort();
        double? P(IList<double> values, double fraction) =>
            values.Count == 0 ? null : values[(int)Math.Ceiling(fraction * values.Count) - 1];
        return new
        {
            rate, period, endPeriod, output.Capacity, requested = count, matched = valid.Length,
            discontinuities, invalidTimestamps = invalid, emptyBufferObservations = empty,
            eventP50Ms = P(gaps, .50), eventP99Ms = P(gaps, .99), eventMaxMs = P(gaps, 1),
            medianMs = P(valid, .50), p95Ms = P(valid, .95), p99Ms = P(valid, .99), samples
        };
    }
}
