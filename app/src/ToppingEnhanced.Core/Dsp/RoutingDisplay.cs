using ToppingEnhanced.Core.Models;
using ToppingEnhanced.Core.Endpoints;

namespace ToppingEnhanced.Core.Dsp;

public enum RouteActivity { Active, Muted, Off, Paused }
public sealed record RouteBadge(string Text, RouteActivity Activity);
public sealed record StripRoutes(RouteBadge Monitor, RouteBadge Stream, RouteBadge? Direct);
public readonly record struct RouteWeight(MatrixRoute Route, uint Gain);
public sealed record MapChannel(string Connection, string Level);
public sealed record MapDestination(string Name, IReadOnlyList<MapChannel> Channels);
public sealed record MapSource(string Name, IReadOnlyList<MapDestination> Destinations);

public static class RoutingDisplay
{
    public static string PlaybackEndpoint(int pair) => EndpointKey.VirtualPlayback(pair).HardwareLabel;
    public static string MonitorEndpoint(int pair) => $"Playback {PairNumbers(pair)}";
    public static string StreamEndpoint(int pair) => EndpointKey.VirtualCapture(pair).HardwareLabel;
    private static string PairNumbers(int pair) => $"{2 * pair + 1}/{2 * pair + 2}";

    public static string MonitorSummary(int pair) =>
        $"Monitor Bus → E2x2 OTG {MonitorEndpoint(pair)} (DevOut {pair * 2}/{pair * 2 + 1})";
    public static string StreamSummary(int pair) =>
        $"Stream Bus → {StreamEndpoint(pair)} (VirtOut {pair * 2}/{pair * 2 + 1})";

    public static StripRoutes Badges(MixerState state, int source)
    {
        var channel = state.Channels[source];
        RouteBadge? direct = channel.DirectLoopback
            ? state.CanUseDirectLoopback(source)
                ? new($"DIR → {StreamEndpoint(source)}", RouteActivity.Active)
                : new("DIR ⏸ Paused", RouteActivity.Paused)
            : null;
        return new(
            BusBadge("MON", MonitorEndpoint(state.MonitorOutputPair), channel.Monitor, state.MonitorMaster),
            BusBadge("STR", StreamEndpoint(state.StreamOutputPair), channel.Stream, state.StreamMaster),
            direct);
    }

    private static RouteBadge BusBadge(string bus, string destination, FaderState fader, FaderState master)
    {
        if (fader.Muted || master.Muted) return new($"{bus} → {destination} · MUTED", RouteActivity.Muted);
        if (fader.Gain == 0 || master.Gain == 0) return new($"{bus} → {destination} · OFF", RouteActivity.Off);
        return new($"{bus} → {destination}", RouteActivity.Active);
    }

    public static MapSource[] KernelMap(MixerState state, IReadOnlyList<RouteWeight> snapshot)
    {
        var weights = snapshot.ToDictionary(entry => entry.Route, entry => entry.Gain);
        var activePairs = snapshot.Where(entry => entry.Gain != 0)
            .ToLookup(entry => entry.Route.Input.Index / 2, entry => (entry.Route.Output.Group, Pair: entry.Route.Output.Index / 2));
        return state.Channels.Select((channel, source) =>
        {
            string endpoint = PlaybackEndpoint(source);
            string name = channel.Label == endpoint ? endpoint : $"{endpoint} · {channel.Label}";
            var destinations = activePairs[source]
                .Append((Group: ChannelGroup.Device, Pair: state.MonitorOutputPair))
                .Append((Group: ChannelGroup.Virtual, Pair: state.StreamOutputPair));
            if (channel.DirectLoopback && state.CanUseDirectLoopback(source))
                destinations = destinations.Append((Group: ChannelGroup.Virtual, Pair: source));
            var rows = destinations.Distinct().OrderBy(pair => pair.Group == ChannelGroup.App)
                .ThenBy(pair => pair.Group).ThenBy(pair => pair.Pair)
                .Select(pair => FormatDestination(source, pair.Group, pair.Pair, weights)).ToArray();
            return new MapSource(name, rows);
        }).ToArray();
    }

    private static MapDestination FormatDestination(int source, ChannelGroup group, int pair,
        IReadOnlyDictionary<MatrixRoute, uint> weights)
    {
        int input = source * 2;
        int output = pair * 2;
        var channels = new List<MapChannel>(4);
        void AddChannel(int from, int to)
        {
            var key = new MatrixRoute(MixerRouting.Address(ChannelGroup.Virtual, input + from), MixerRouting.Address(group, output + to));
            uint gain = weights.GetValueOrDefault(key);
            if (from == to || gain != 0)
                channels.Add(new($"{Side(from)} {input + from} → {Side(to)} {output + to}", FormatGain(gain)));
        }
        AddChannel(0, 0);
        AddChannel(1, 1);
        AddChannel(0, 1);
        AddChannel(1, 0);
        string name = group switch
        {
            ChannelGroup.Device => $"{MonitorEndpoint(pair)} [DevOut {output}/{output + 1}]",
            ChannelGroup.Virtual => $"{StreamEndpoint(pair)} [VirtOut {output}/{output + 1}]",
            _ => $"App Out {PairNumbers(pair)} [AppOut {output}/{output + 1}]"
        };
        return new(name, channels);
    }

    private static string Side(int channel) => channel == 0 ? "L" : "R";

    private static string FormatGain(uint gain) => $"{DecibelDisplay.FormatGain(gain)} · 0x{gain:X8}";
}
