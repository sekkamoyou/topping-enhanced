using System.Diagnostics;
using System.Runtime.InteropServices;
using ToppingEnhanced.App;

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

    // Packet timestamps can overlap slightly even when device frame positions are
    // contiguous. Preserve the QPC of the packet containing the first marker frame.
    private readonly record struct Packet(int Start, int Length, double FirstMs, bool Gap, bool Suspect = false);

    // Mark both packets at a timing jump. Never move a timestamp to make the clock look smooth.
    private static double CheckClock(List<Packet> packets, int rate)
    {
        double maximum = 0;
        for (int i = 1; i < packets.Count; i++)
        {
            var previous = packets[i - 1];
            double delta = packets[i].FirstMs - previous.FirstMs;
            double error = Math.Abs(delta - previous.Length * 1000.0 / rate);
            maximum = Math.Max(error, maximum);
            if (error < 1 && !packets[i].Gap && delta > 0) continue;
            packets[i - 1] = previous with { Suspect = true };
            packets[i] = packets[i] with { Suspect = true };
        }
        return maximum;
    }

    private static double? Detect(float[] audio, List<Packet> packets, int rate, double sent, out bool suspect)
    {
        suspect = false;
        double best = 0, second = 0, delay = 0;
        double norm = Pattern.Length * .002 * .002;
        int used = packets.Count == 0 ? 0 : packets[^1].Start + packets[^1].Length;
        for (int p = 0; p < packets.Count; p++)
        {
            var packet = packets[p];
            if (packet.FirstMs >= sent + 120 || packet.FirstMs + packet.Length * 1000.0 / rate < sent) continue;
            int limit = Math.Min(used, packet.Start + packet.Length + Pattern.Length - 1);
            for (int next = p + 1; next < packets.Count && packets[next].Start < limit; next++)
                if (packets[next].Gap) limit = packets[next].Start;
            for (int i = packet.Start; i + Pattern.Length <= limit; i++)
            {
                double ms = packet.FirstMs + (i - packet.Start) * 1000.0 / rate - sent;
                if (ms < 0 || ms >= 120) continue;
                double dot = 0, power = 0;
                for (int j = 0; j < Pattern.Length; j++)
                {
                    double sample = audio[i + j];
                    dot += sample * Pattern[j];
                    power += sample * sample;
                }
                if (power < 1e-12) continue;
                double score = Math.Abs(dot) / Math.Sqrt(norm * power);
                if (score > best)
                {
                    second = best;
                    best = score;
                    delay = ms;
                    suspect = packet.Suspect;
                    for (int k = p + 1; k < packets.Count && packets[k].Start < i + Pattern.Length; k++)
                        suspect |= packets[k].Suspect;
                }
                else if (score > second) second = score;
            }
        }
        return best < .7 || second > .90 * best ? null : delay;
    }

    public static void SelfTest()
    {
        foreach (int rate in new[] { 44100, 48000, 96000 })
        {
            var audio = new float[rate / 5];
            var packets = new List<Packet> { new(0, audio.Length, 300, false) };
            double? Find() => Detect(audio, packets, rate, 300, out _);
            if (Find() != null) throw new Exception("Silent input matched.");
            int offset = rate / 100 + 7;
            for (int i = 0; i < Pattern.Length; i++) audio[offset + i] = -.25f * Pattern[i];
            if (Find() is not double ms || Math.Abs(ms - offset * 1000.0 / rate) > .00001)
                throw new Exception("Incorrect delay.");
            Pattern.CopyTo(audio, offset + 500);
            if (Find() != null) throw new Exception("Ambiguous marker matched.");
            Array.Clear(audio, offset + 500, Pattern.Length);
            int split = offset + 50;
            packets[0] = new(0, split, 300, false);
            packets.Add(new(split, audio.Length - split, 300 + split * 1000.0 / rate - .23, false));
            CheckClock(packets, rate);
            if (Detect(audio, packets, rate, 300, out bool suspect) is not double overlap ||
                suspect || Math.Abs(overlap - ms) > .00001)
                throw new Exception("An overlapping timestamp shifted the detected marker.");
            packets[1] = packets[1] with { FirstMs = 299.9 };
            CheckClock(packets, rate);
            if (Detect(audio, packets, rate, 300, out suspect) == null || !suspect)
                throw new Exception("Unreliable packet timestamp went undetected.");
            packets[1] = packets[1] with { Gap = true };
            if (Find() != null) throw new Exception("Gap matched.");
        }
    }

    public static (bool Complete, object Report) Measure(Wasapi output, Wasapi input, Wasapi? helper, bool loopback, int count)
    {
        int rate = output.Rate;
        if (input.Rate != rate) throw new InvalidOperationException("Capture and render mix rates must match.");
        int budget = checked((count + 15) * rate / 5);
        var audio = new float[budget];
        var packets = new List<Packet>((count + 15) * 200);
        ulong? expected = null;
        int overlaps = 0, positionGaps = 0;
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
                    capture.GetBuffer(out nint data, out uint frames, out uint flags, out ulong position, out ulong qpc);
                    try
                    {
                        if (now >= begin && (flags & 1) != 0) discontinuities++;
                        if ((flags & 4) != 0 || qpc == 0) { invalid++; expected = null; continue; }
                        bool silent = (flags & 2) != 0;
                        if (frames > rate || frames > budget - used) throw new IOException("Capture exceeded budget.");
                        if (!silent) Marshal.Copy(data, temp, 0, (int)frames * 2);
                        double first = qpc / 10000.0;
                        bool gap = expected != position || (flags & 1) != 0;
                        if (expected.HasValue && expected != position) positionGaps++;
                        if (packets.Count > 0)
                        {
                            var previous = packets[^1];
                            if (first <= previous.FirstMs + (previous.Length - 1) * 1000.0 / rate) overlaps++;
                        }
                        packets.Add(new(used, (int)frames, first, gap));
                        expected = position + frames;
                        for (int i = 0; i < frames; i++, used++) audio[used] = silent ? 0 : temp[i * 2];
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
        double maxBoundaryErrorMs = CheckClock(packets, rate);
        var suspect = new bool[count];
        var samples = sent.Select((t, i) => Detect(audio, packets, rate, t, out suspect[i])).ToArray();
        double[] valid = samples.OfType<double>().Order().ToArray();
        double[] stable = samples.Where((_, i) => !suspect[i]).OfType<double>().Order().ToArray();
        gaps.Sort();
        double? P(IList<double> values, double fraction) =>
            values.Count == 0 ? null : values[(int)Math.Ceiling(fraction * values.Count) - 1];
        return (stable.Length == count, new
        {
            rate, period, endPeriod, output.Capacity, requested = count, matched = valid.Length,
            discontinuities, positionGaps, overlaps, invalidTimestamps = invalid, emptyBufferObservations = empty,
            maxBoundaryErrorMs, suspect, stableCount = stable.Length,
            stableMedianMs = P(stable, .50), stableP95Ms = P(stable, .95), stableP99Ms = P(stable, .99),
            eventP50Ms = P(gaps, .50), eventP99Ms = P(gaps, .99), eventMaxMs = P(gaps, 1),
            medianMs = P(valid, .50), p95Ms = P(valid, .95), p99Ms = P(valid, .99), samples
        });
    }
}
