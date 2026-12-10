using ToppingEnhanced.Core.Models;
using static ToppingEnhanced.Core.Dsp.MixerRouting;

namespace ToppingEnhanced.Core.Dsp;

public sealed record PlaybackMeters(StereoLevel[] Channels, StereoLevel[] Buses, StereoLevel[] Loopbacks);

public sealed class PlaybackRouting
{
    private readonly IMixerBackend backend;
    private readonly MatrixRoute[][] physicalRoutes;
    private readonly MatrixRoute[][] directRoutes;
    private static readonly ChannelAddress[] BusOutputs = Enumerable.Range(0, PlaybackState.BusCount * 2)
        .Select(i => Address(ChannelGroup.Device, i)).ToArray();
    private readonly MeterAddress[] meters;
    public int PairCount { get; }

    public PlaybackRouting(IMixerBackend backend)
    {
        this.backend = backend;
        if (backend.ProtocolVersion != 2 || backend.Counts is not { DevOut: 8, AppIn: >= 8 })
            throw new IOException("Expected protocol 2 with four physical playback pairs.");
        PairCount = VirtualChannels.Detect(backend.Counts.VirtIn, backend.Counts.VirtOut);
        physicalRoutes = Enumerable.Range(0, PairCount)
            .Select(channel => Enumerable.Range(0, PlaybackState.BusCount * 2)
                .SelectMany(output => Enumerable.Range(0, 2).Select(side => Route(channel, side, ChannelGroup.Device, output))).ToArray()).ToArray();
        directRoutes = Enumerable.Range(0, PairCount)
            .Select(channel => Enumerable.Range(0, 2).Select(side => Route(channel, side, ChannelGroup.Virtual, channel * 2 + side)).ToArray()).ToArray();
        meters = Enumerable.Range(0, PairCount * 2).Select(i => new MeterAddress(false, Address(ChannelGroup.Virtual, i)))
            .Concat(BusOutputs.Select(output => new MeterAddress(true, output)))
            .Concat(Enumerable.Range(0, PairCount * 2).Select(i => new MeterAddress(true, Address(ChannelGroup.Virtual, i)))).ToArray();
    }

    public PlaybackState Read(PlaybackState fallback)
    {
        fallback.Validate();
        fallback = fallback.WithPairCount(PairCount);
        var physical = backend.ReadRoutes(physicalRoutes.SelectMany(routes => routes).ToArray());
        var direct = backend.ReadRoutes(directRoutes.SelectMany(routes => routes).ToArray());
        var masters = backend.ReadOutputs(BusOutputs);
        var channels = fallback.Channels.Select((channel, i) =>
        {
            int offset = i * PlaybackState.BusCount * 4;
            ulong Score(int bus) => (ulong)physical[offset + bus * 4] + physical[offset + bus * 4 + 1] +
                physical[offset + bus * 4 + 2] + physical[offset + bus * 4 + 3];
            int preferred = Math.Max(0, channel.Bus);
            int strongest = Enumerable.Range(0, PlaybackState.BusCount).Prepend(preferred).MaxBy(Score);
            bool active = Score(strongest) > 0;
            uint gain = active ? Average(physical[offset + strongest * 4], physical[offset + strongest * 4 + 3]) : 0;
            // A zero matrix has no destination metadata. Retain the saved destination for mute/off.
            int bus = active && !fallback.IsDaw(strongest) ? strongest :
                active && channel.Bus < 0 ? fallback.FirstVirtualBus() : channel.Bus;
            uint loopbackGain = Average(direct[i * 2], direct[i * 2 + 1]);
            return channel with
            {
                Bus = bus,
                Gain = FaderState.FromGain(gain, channel.Gain),
                LoopbackEnabled = loopbackGain > 0 || channel.LoopbackEnabled && (channel.Loopback.Muted || channel.Loopback.Off),
                Loopback = loopbackGain > 0 ? FaderState.FromGain(loopbackGain, channel.Loopback) : channel.Loopback
            };
        }).ToArray();
        return fallback with { Channels = channels, Masters = fallback.Masters.Select((gain, bus) => FaderState.FromGain(
            Average(masters[bus * 2], masters[bus * 2 + 1]), gain)).ToArray() };
    }

    public PlaybackState RestoreActiveLoopbacks(PlaybackState actual, PlaybackState saved, IReadOnlyCollection<int> activeSlots)
    {
        saved = saved.WithPairCount(PairCount);
        var restored = actual with
        {
            Channels = actual.Channels.Select((channel, slot) => activeSlots.Contains(slot)
                ? channel with { LoopbackEnabled = saved.Channels[slot].LoopbackEnabled, Loopback = saved.Channels[slot].Loopback }
                : channel).ToArray()
        };
        ApplyChanges(actual, restored);
        return restored;
    }

    public bool[] ReadDawIsolation(PlaybackState state)
    {
        var isolated = new bool[PlaybackState.BusCount];
        for (int bus = 0; bus < isolated.Length; bus++)
        {
            if (!state.IsDaw(bus)) continue;
            var routes = VirtualRoutesInto(bus).Concat(Passthrough(bus)).ToArray();
            var weights = backend.ReadRoutes(routes);
            isolated[bus] = weights[..^2].All(gain => gain == 0) && weights[^2] == DspMixerProtocol.Unity &&
                weights[^1] == DspMixerProtocol.Unity;
        }
        return isolated;
    }

    public void ApplyChanges(PlaybackState before, PlaybackState after, bool applyLayout = false, bool restorePreset = false)
    {
        before.Validate();
        after.Validate();
        if (before.Channels.Length != PairCount || after.Channels.Length != PairCount)
            throw new InvalidDataException("The mixer topology changed before applying the channel layout.");
        var locked = Enumerable.Range(0, PlaybackState.BusCount)
            .Where(bus => after.IsDaw(bus) && (restorePreset || applyLayout || !before.IsDaw(bus))).ToArray();
        var routes = new List<MatrixRoute>();
        var gains = new List<uint>();
        for (int i = 0; i < after.Channels.Length; i++)
        {
            var old = before.Channels[i];
            var current = after.Channels[i];
            if (restorePreset || applyLayout || old.Bus != current.Bus || old.Gain != current.Gain)
            {
                var desired = new uint[physicalRoutes[i].Length];
                if (current.Bus >= 0)
                {
                    uint left = current.Gain.Gain;
                    uint right = left;
                    if (!restorePreset && old.Bus >= 0 && current.Gain == old.Gain && left != 0)
                    {
                        int source = old.Bus * 4;
                        uint[] stereo = backend.ReadRoutes([physicalRoutes[i][source], physicalRoutes[i][source + 3]]);
                        if (stereo[0] != 0 || stereo[1] != 0) (left, right) = (stereo[0], stereo[1]);
                    }
                    desired[current.Bus * 4] = left;
                    desired[current.Bus * 4 + 3] = right;
                }
                routes.AddRange(physicalRoutes[i]);
                gains.AddRange(desired);
            }
            else
            {
                foreach (int bus in locked)
                {
                    routes.AddRange(physicalRoutes[i].AsSpan(bus * 4, 4).ToArray());
                    gains.AddRange([0u, 0u, 0u, 0u]);
                }
            }
            if (restorePreset || old.LoopbackEnabled != current.LoopbackEnabled || old.Loopback != current.Loopback)
            {
                uint gain = current.LoopbackEnabled ? current.Loopback.Gain : 0;
                routes.AddRange(directRoutes[i]);
                gains.AddRange([gain, gain]);
            }
        }
        foreach (int bus in locked)
        {
            var passthrough = Passthrough(bus);
            var existing = backend.ReadRoutes(passthrough);
            for (int side = 0; side < passthrough.Length; side++)
            {
                if (existing[side] == DspMixerProtocol.Unity) continue;
                routes.Add(passthrough[side]);
                gains.Add(DspMixerProtocol.Unity);
            }
        }

        var outputs = new List<ChannelAddress>();
        var masters = new List<uint>();
        for (int bus = 0; bus < after.Masters.Length; bus++)
        {
            if (!restorePreset && before.Masters[bus].Gain == after.Masters[bus].Gain) continue;
            outputs.AddRange([BusOutputs[bus * 2], BusOutputs[bus * 2 + 1]]);
            uint gain = after.Masters[bus].Gain;
            masters.AddRange([gain, gain]);
        }
        if (routes.Count > 0) backend.WriteRoutes(routes, gains);
        if (outputs.Count > 0) backend.WriteOutputs(outputs, masters);
    }

    public bool RefreshMetering(bool enableIfDisabled)
    {
        bool enabled = backend.ReadMetering();
        if (enabled || !enableIfDisabled) return enabled;
        backend.SetMetering(true);
        return backend.ReadMetering();
    }

    public void MuteInactivePairs(IReadOnlyCollection<int> activeSlots)
    {
        if (Enumerable.Range(0, PairCount).All(activeSlots.Contains)) return;
        var counts = backend.Counts;
        var outputs = Addresses(counts.DevOut, counts.AppOut, PairCount * 2);
        var routes = Addresses(counts.DevIn, counts.AppIn, PairCount * 2)
            .SelectMany(input => outputs
                .Where(output => IsInactive(input) || IsInactive(output))
                .Select(output => new MatrixRoute(input, output))).ToArray();
        var gains = backend.ReadRoutes(routes);
        var audible = routes.Where((_, i) => gains[i] != 0).ToArray();
        if (audible.Length != 0) backend.WriteRoutes(audible, new uint[audible.Length]);

        bool IsInactive(ChannelAddress address) => address.Group == ChannelGroup.Virtual && !activeSlots.Contains(address.Index / 2);
    }

    public PlaybackMeters ReadMeters()
    {
        var values = backend.ReadMeters(meters);
        StereoLevel[] Pairs(int start, int count) => Enumerable.Range(0, count)
            .Select(i => new StereoLevel(values[start + i * 2], values[start + i * 2 + 1])).ToArray();
        return new(Pairs(0, PairCount), Pairs(PairCount * 2, PlaybackState.BusCount),
            Pairs(PairCount * 2 + BusOutputs.Length, PairCount));
    }

    public RouteWeight[] ReadMap()
    {
        var counts = backend.Counts;
        var inputs = Addresses(counts.DevIn, counts.AppIn, PairCount * 2);
        var outputs = Addresses(counts.DevOut, counts.AppOut, PairCount * 2);
        var routes = inputs.SelectMany(input => outputs.Select(output => new MatrixRoute(input, output))).ToArray();
        var gains = backend.ReadRoutes(routes);
        return routes.Select((route, index) => new RouteWeight(route, gains[index])).Where(route => route.Gain != 0).ToArray();
    }

    private static ChannelAddress[] Addresses(int device, int app, int virtualCount) =>
        Enumerable.Range(0, device).Select(i => Address(ChannelGroup.Device, i))
            .Concat(Enumerable.Range(0, app).Select(i => Address(ChannelGroup.App, i)))
            .Concat(Enumerable.Range(0, virtualCount).Select(i => Address(ChannelGroup.Virtual, i))).ToArray();

    private static MatrixRoute Route(int channel, int side, ChannelGroup group, int output) =>
        new(Address(ChannelGroup.Virtual, channel * 2 + side), Address(group, output));
    private IEnumerable<MatrixRoute> VirtualRoutesInto(int bus) =>
        physicalRoutes.SelectMany(routes => routes.Skip(bus * 4).Take(4));

    public static MatrixRoute[] Passthrough(int bus) => Enumerable.Range(bus * 2, 2)
        .Select(index => new MatrixRoute(Address(ChannelGroup.App, index), Address(ChannelGroup.Device, index))).ToArray();
    private static uint Average(uint left, uint right) => (uint)(((ulong)left + right + 1) / 2);
}
