using ToppingEnhanced.Core.Dsp;
using ToppingEnhanced.Core.Endpoints;

namespace ToppingEnhanced.Core.Models;

public sealed record PlaybackChannel(string Name, int Bus, FaderState Gain, bool LoopbackEnabled, FaderState Loopback);
public sealed record PlaybackBus(bool Daw = false, string Alias = "");

public sealed record PlaybackState(PlaybackChannel[] Channels, FaderState[] Masters, PlaybackBus[]? Buses = null)
{
    public StreamMixState StreamMix { get; init; } = StreamMixState.Default(Channels?.Length ?? 0);

    public const int BusCount = 4;
    public const int SliderFloorDb = -60;
    public const int SliderCeilingDb = 12;
    public static IReadOnlyList<string> DefaultNames { get; } = Array.AsReadOnly(
        Enumerable.Range(0, VirtualChannels.MaxVirtualPairs).Select(index => EndpointKey.VirtualPlayback(index).HardwareLabel).ToArray());
    private static readonly int[] DefaultSplitBuses = [0, 0, 1, 1, 2, 3];

    public static PlaybackState Starter(int pairs = VirtualChannels.DefaultVirtualPairs) => new PlaybackState(
        [], Enumerable.Repeat(FaderState.Unity, BusCount).ToArray()).WithPairCount(pairs);

    public PlaybackState WithPairCount(int count)
    {
        if (!VirtualChannels.ValidCount(count)) throw new ArgumentOutOfRangeException(nameof(count));
        if (Channels.Length == count) return this;
        int bus = FirstVirtualBus();
        var result = Enumerable.Range(0, count).Select(i => i < Channels.Length ? Channels[i] :
            new PlaybackChannel(DefaultNames[i], bus, FaderState.Unity, LoopbackEnabled: false, Loopback: FaderState.Unity)).ToArray();
        return this with { Channels = result, StreamMix = StreamMix.WithPairCount(count) };
    }

    public static int SplitBus(int index, int count) => count == VirtualChannels.DefaultVirtualPairs
        ? DefaultSplitBuses[index] : index * BusCount / count;

    public PlaybackState WithChannel(int index, PlaybackChannel channel)
    {
        if (channel.Bus >= 0 && IsDaw(channel.Bus)) throw new InvalidOperationException("DAW buses block virtual channels.");
        PlaybackChannel[] copy = [.. Channels];
        copy[index] = channel;
        return this with { Channels = copy };
    }

    public PlaybackState Move(int index, int bus)
    {
        if (bus is < -1 or >= BusCount) throw new ArgumentOutOfRangeException(nameof(bus));
        return WithChannel(index, Channels[index] with { Bus = bus });
    }

    public PlaybackBus BusSettings(int bus) => Buses?[bus] ?? new PlaybackBus();
    public bool IsDaw(int bus) => bus >= 0 && BusSettings(bus).Daw;
    public int FirstVirtualBus() => Enumerable.Range(0, BusCount).FirstOrDefault(bus => !IsDaw(bus), -1);
    public int VirtualDestination(int bus) => IsDaw(bus) ? FirstVirtualBus() : bus;

    public PlaybackState SetDaw(int bus, bool daw)
    {
        var result = WithBus(bus, BusSettings(bus) with { Daw = daw });
        if (!daw) return result;
        int destination = result.FirstVirtualBus();
        return result with { Channels = Channels.Select(channel =>
            channel.Bus == bus ? channel with { Bus = destination } : channel).ToArray() };
    }

    public PlaybackState SetAlias(int bus, string alias)
    {
        if (alias.Length != 0 && !ChannelName.IsValid(alias)) throw new ArgumentException("Invalid bus alias.", nameof(alias));
        return WithBus(bus, BusSettings(bus) with { Alias = alias });
    }

    private PlaybackState WithBus(int bus, PlaybackBus value)
    {
        var copy = Enumerable.Range(0, BusCount).Select(BusSettings).ToArray();
        copy[bus] = value;
        return this with { Buses = copy };
    }

    public PlaybackState WithMaster(int bus, FaderState gain)
    {
        FaderState[] copy = [.. Masters];
        copy[bus] = gain;
        return this with { Masters = copy };
    }

    public static FaderState AtPosition(FaderState gain, double position) =>
        gain with { Db = DspMixerProtocol.SliderToDb(position), Off = position < 0 };

    public static FaderState AtDb(FaderState gain, double db)
    {
        double snapped = Math.Clamp(Math.Round(db, 0), SliderFloorDb, SliderCeilingDb);
        return gain with { Db = snapped, Off = snapped == SliderFloorDb };
    }

    public void Validate()
    {
        if (Channels is null || !VirtualChannels.ValidCount(Channels.Length) || Masters?.Length != BusCount ||
            Buses is not null && (Buses.Length != BusCount ||
                Buses.Any(bus => bus is null || bus.Alias is null || bus.Alias.Length != 0 && !ChannelName.IsValid(bus.Alias))) ||
            Channels.Any(c => c is null || !ChannelName.IsValid(c.Name) || c.Bus is < -1 or >= BusCount ||
                IsDaw(c.Bus) || !MixerState.IsValidFader(c.Gain) || !MixerState.IsValidFader(c.Loopback)) ||
            Masters.Any(gain => !MixerState.IsValidFader(gain)) || StreamMix?.IsValid(Channels.Length) != true)
            throw new InvalidDataException("The channel configuration contains an invalid route, name, or fader value.");
    }
}

public static class ChannelName
{
    public const int MaxLength = 128;
    public static bool IsValid(string? name) => !string.IsNullOrWhiteSpace(name) &&
        name.Length <= MaxLength && name == name.Trim() && !name.Any(char.IsControl);
}
