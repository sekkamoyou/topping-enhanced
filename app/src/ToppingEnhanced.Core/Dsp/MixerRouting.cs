using ToppingEnhanced.Core.Models;

namespace ToppingEnhanced.Core.Dsp;

public sealed record StereoLevel(double Left, double Right)
{
    public static StereoLevel Quiet { get; } = new(DspMixerProtocol.MeterFloor, DspMixerProtocol.MeterFloor);
}

public sealed record MixerMeters(StereoLevel[] Inputs, StereoLevel Monitor, StereoLevel Stream);

public sealed class MixerRouting
{
    private readonly IMixerBackend backend;
    private readonly MatrixRoute[] routes;
    private readonly MatrixRoute[] mapRoutes;
    private readonly Dictionary<MatrixRoute, int> routeIndices;
    private readonly ChannelAddress[] outputs;
    private readonly int pairs;
    private uint[]? previousRoutes;
    private uint[]? previousOutputs;
    private uint[]? outputBaseline;
    private MixerState? applied;

    public MixerRouting(IMixerBackend backend)
    {
        this.backend = backend;
        if (backend.ProtocolVersion != 2 || backend.Counts.DevOut != 8)
            throw new IOException("Expected protocol 2 with eight physical outputs.");
        pairs = VirtualChannels.Detect(backend.Counts.VirtIn, backend.Counts.VirtOut);
        outputs = Enumerable.Range(0, 8).Select(i => Address(ChannelGroup.Device, i))
            .Concat(Enumerable.Range(0, pairs * 2).Select(i => Address(ChannelGroup.Virtual, i))).ToArray();
        routes = Enumerable.Range(0, pairs * 2).SelectMany(i => outputs.Select(o => new MatrixRoute(Address(ChannelGroup.Virtual, i), o))).ToArray();
        var appRoutes = Enumerable.Range(0, pairs * 2).SelectMany(i => Enumerable.Range(0, backend.Counts.AppOut)
            .Select(o => new MatrixRoute(Address(ChannelGroup.Virtual, i), Address(ChannelGroup.App, o))));
        mapRoutes = routes.Concat(appRoutes).ToArray();
        routeIndices = routes.Select((r, i) => (r, i)).ToDictionary(x => x.r, x => x.i);
    }

    public static ChannelAddress Address(ChannelGroup group, int index) => new(group, checked((byte)index));

    public RouteWeight[] ReadRouteWeights()
    {
        var gains = backend.ReadRoutes(mapRoutes);
        return mapRoutes.Select((route, i) => new RouteWeight(route, gains[i])).ToArray();
    }

    public MixerState Sync(MixerState layout)
    {
        layout.Validate();
        if (layout.Channels.Length != pairs) throw new InvalidDataException("The layout does not match the mixer pair count.");
        previousRoutes = backend.ReadRoutes(routes);
        previousOutputs = backend.ReadOutputs(outputs);
        outputBaseline ??= (uint[])previousOutputs.Clone();
        uint PairGain(int inputPair, ChannelGroup group, int outputPair) => Average(
            previousRoutes[routeIndices[new(Address(ChannelGroup.Virtual, inputPair * 2), Address(group, outputPair * 2))]],
            previousRoutes[routeIndices[new(Address(ChannelGroup.Virtual, inputPair * 2 + 1), Address(group, outputPair * 2 + 1))]]);
        uint OutputGain(int offset) => Average(previousOutputs[offset], previousOutputs[offset + 1]);

        var channels = layout.Channels.Select((channel, i) => channel with
        {
            Monitor = FaderState.FromGain(PairGain(i, ChannelGroup.Device, layout.MonitorOutputPair), channel.Monitor),
            Stream = FaderState.FromGain(PairGain(i, ChannelGroup.Virtual, layout.StreamOutputPair), channel.Stream),
            DirectLoopback = layout.CanUseDirectLoopback(i)
                ? PairGain(i, ChannelGroup.Virtual, i) != 0
                : i > 0 && channel.DirectLoopback
        }).ToArray();
        applied = layout with
        {
            Channels = channels,
            MonitorMaster = FaderState.FromGain(OutputGain(layout.MonitorOutputPair * 2), layout.MonitorMaster),
            StreamMaster = FaderState.FromGain(OutputGain(8 + layout.StreamOutputPair * 2), layout.StreamMaster)
        };
        return applied;
    }

    public void Apply(MixerState state)
    {
        state.Validate();
        if (state.Channels.Length != pairs) throw new InvalidDataException("The layout does not match the mixer pair count.");
        previousRoutes ??= backend.ReadRoutes(routes);
        previousOutputs ??= backend.ReadOutputs(outputs);
        outputBaseline ??= (uint[])previousOutputs.Clone();

        var desired = new uint[routes.Length];
        void RoutePair(int source, ChannelGroup group, int destination, uint gain)
        {
            for (int side = 0; side < 2; side++)
            {
                var key = new MatrixRoute(Address(ChannelGroup.Virtual, source * 2 + side), Address(group, destination * 2 + side));
                desired[routeIndices[key]] = gain;
            }
        }

        for (int i = 0; i < state.Channels.Length; i++)
        {
            var channel = state.Channels[i];
            RoutePair(i, ChannelGroup.Device, state.MonitorOutputPair, channel.Monitor.Gain);
            RoutePair(i, ChannelGroup.Virtual, state.StreamOutputPair, channel.Stream.Gain);
            if (channel.DirectLoopback && state.CanUseDirectLoopback(i))
                RoutePair(i, ChannelGroup.Virtual, i, DspMixerProtocol.Unity);
        }

        var outputGains = (uint[])previousOutputs.Clone();
        if (applied is not null)
        {
            if (applied.MonitorOutputPair != state.MonitorOutputPair) RestoreOutput(applied.MonitorOutputPair * 2);
            if (applied.StreamOutputPair != state.StreamOutputPair) RestoreOutput(8 + applied.StreamOutputPair * 2);
        }
        void RestoreOutput(int offset) => Array.Copy(outputBaseline, offset, outputGains, offset, 2);
        Array.Fill(outputGains, state.MonitorMaster.Gain, state.MonitorOutputPair * 2, 2);
        Array.Fill(outputGains, state.StreamMaster.Gain, 8 + state.StreamOutputPair * 2, 2);

        ApplyDelta(routes, previousRoutes, desired, backend.WriteRoutes);
        previousRoutes = desired;
        ApplyDelta(outputs, previousOutputs, outputGains, backend.WriteOutputs);
        previousOutputs = outputGains;
        applied = state;
    }

    private static uint Average(uint left, uint right) => (uint)(((ulong)left + right + 1) / 2);

    private static void ApplyDelta<T>(T[] selectors, uint[] before, uint[] after,
        Action<IReadOnlyList<T>, IReadOnlyList<uint>> write)
    {
        var touched = new List<T>();
        var gains = new List<uint>();
        for (int i = 0; i < selectors.Length; i++)
        {
            if (before[i] == after[i]) continue;
            touched.Add(selectors[i]);
            gains.Add(after[i]);
        }
        if (touched.Count > 0) write(touched, gains);
    }

    public MixerMeters ReadMeters(MixerState state)
    {
        var addresses = Enumerable.Range(0, pairs * 2).Select(i => new MeterAddress(false, Address(ChannelGroup.Virtual, i)))
            .Concat(Enumerable.Range(state.MonitorOutputPair * 2, 2).Select(i => new MeterAddress(true, Address(ChannelGroup.Device, i))))
            .Concat(Enumerable.Range(state.StreamOutputPair * 2, 2).Select(i => new MeterAddress(true, Address(ChannelGroup.Virtual, i)))).ToArray();
        var values = backend.ReadMeters(addresses);
        StereoLevel Pair(int offset) => new(values[offset], values[offset + 1]);
        return new(Enumerable.Range(0, pairs).Select(i => Pair(i * 2)).ToArray(), Pair(pairs * 2), Pair(pairs * 2 + 2));
    }
}
