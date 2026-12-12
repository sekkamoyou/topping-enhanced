using System.Text.Json;
using System.Text.Json.Serialization;
using ToppingEnhanced.Core.Dsp;
using ToppingEnhanced.Core.Endpoints;
using ToppingEnhanced.Core.Models;

namespace ToppingEnhanced.Core.Storage;

public sealed class PortablePreset
{
    private const int CurrentVersion = 3;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters = { new JsonStringEnumConverter<BusMode>(allowIntegerValues: false) }
    };

    private enum BusMode { Mix, DAW }
    private sealed record Level(double Db, bool Muted, bool Off)
    {
        public static Level From(FaderState value) => new(value.Db, value.Muted, value.Off);
        public FaderState ToFader()
        {
            if (!double.IsFinite(Db)) throw new InvalidDataException("Invalid preset fader.");
            return new(Math.Clamp(Db, DspMixerProtocol.MinFaderDb, DspMixerProtocol.MaxFaderDb), Muted) { Off = Off };
        }
    }
    private sealed record Channel(int Bus, Level Gain, bool LoopbackEnabled, Level Loopback);
    private sealed record Bus(BusMode Mode, Level Master, string Alias);
    private sealed record StreamMixProfile(bool Enabled, Level Master, Level[] Sends)
    {
        public static StreamMixProfile From(StreamMixState mix) =>
            new(mix.Enabled, Level.From(mix.Master), mix.Sends.Select(Level.From).ToArray());

        public StreamMixState ToState(int pairs)
        {
            if (Master is null || Sends?.Length != pairs || Sends.Any(send => send is null))
                throw new InvalidDataException("Invalid Stream Mix settings.");
            return new(Enabled, Master.ToFader(), Sends.Select(send => send.ToFader()).ToArray());
        }
    }
    private sealed record Profile(int Version, Channel[] VirtualChannels, Bus[] PlaybackBuses, Dictionary<string, string> EndpointNames,
        int[]? ActiveVirtualSlots = null, StreamMixProfile? StreamMix = null);

    public static IReadOnlyList<EndpointKey> EndpointKeys { get; } = KeysFor(VirtualChannels.DefaultVirtualPairs);

    public static IReadOnlyList<EndpointKey> KeysFor(int pairs)
    {
        if (!VirtualChannels.ValidCount(pairs)) throw new ArgumentOutOfRangeException(nameof(pairs));
        return Enumerable.Range(1, 4 + pairs).Select(i => new EndpointKey(AudioFlow.Render, i))
            .Concat(Enumerable.Range(1, 5 + pairs).Select(i => new EndpointKey(AudioFlow.Capture, i))).ToArray();
    }

    public static EndpointKey[] WindowsNameKeys(ChannelConfiguration imported, int importedPairs, int provisionedPairs)
    {
        int pairs = Math.Min(importedPairs, provisionedPairs);
        var activeSlots = imported.VisibleSlots(pairs);
        return KeysFor(pairs).Where(key => key.VirtualChannel is not int slot || activeSlots.Contains(slot)).ToArray();
    }

    public static void Export(string path, ChannelConfiguration configuration)
    {
        configuration.Validate();
        var playback = configuration.Playback;
        var profile = new Profile(CurrentVersion,
            playback.Channels.Select(c => new Channel(c.Bus, Level.From(c.Gain), c.LoopbackEnabled, Level.From(c.Loopback))).ToArray(),
            Enumerable.Range(0, PlaybackState.BusCount).Select(i => new Bus(
                playback.IsDaw(i) ? BusMode.DAW : BusMode.Mix, Level.From(playback.Masters[i]), playback.BusSettings(i).Alias)).ToArray(),
            KeysFor(playback.Channels.Length).ToDictionary(key => key.StorageKey, configuration.EndpointName),
            configuration.VisibleSlots(playback.Channels.Length), StreamMixProfile.From(playback.StreamMix));
        PresetStore.Write(Path.GetFullPath(path), profile, Json);
    }

    public static ChannelConfiguration Import(string path, ChannelConfiguration current) => Import(path, current, out _);

    public static ChannelConfiguration Import(string path, ChannelConfiguration current, out int importedPairs)
    {
        using var stream = File.OpenRead(path);
        if (stream.Length > 128 * 1024) throw new InvalidDataException("Preset file is too large.");
        var profile = JsonSerializer.Deserialize<Profile>(stream, Json);
        if (profile is not { Version: 1 or 2 or CurrentVersion } || profile.VirtualChannels is not { } virtualChannels ||
            (profile.Version == CurrentVersion) != (profile.StreamMix is not null) ||
            !VirtualChannels.ValidCount(virtualChannels.Length))
            throw new InvalidDataException("Invalid or unsupported preset.");
        importedPairs = virtualChannels.Length;
        int[] slots = profile.Version == 1 ? Enumerable.Range(0, importedPairs).ToArray() :
            profile.ActiveVirtualSlots ?? throw new InvalidDataException("The preset is missing active slots.");
        if (!VirtualChannels.ValidSlots(slots, importedPairs)) throw new InvalidDataException("Invalid preset active slots.");
        var keys = KeysFor(importedPairs);
        if (profile.PlaybackBuses?.Length != PlaybackState.BusCount || profile.EndpointNames?.Count != keys.Count ||
            keys.Any(key => !profile.EndpointNames.TryGetValue(key.StorageKey, out string? name) || !ChannelName.IsValid(name)) ||
            profile.PlaybackBuses.Where((b, i) => b?.Master is null || b.Alias is null ||
                b.Alias.Length != 0 && (!ChannelName.IsValid(b.Alias) || b.Alias != profile.EndpointNames[EndpointKey.Bus(i).StorageKey])).Any() ||
            profile.VirtualChannels.Any(c => c?.Gain is null || c.Loopback is null || c.Bus is < -1 or >= PlaybackState.BusCount))
            throw new InvalidDataException("Invalid or unsupported preset.");

        var buses = profile.PlaybackBuses.Select(b => new PlaybackBus(b.Mode == BusMode.DAW, b.Alias)).ToArray();
        if (profile.VirtualChannels.Any(c => c.Bus >= 0 && buses[c.Bus].Daw))
            throw new InvalidDataException("A virtual channel cannot be routed to a DAW bus.");

        var channels = profile.VirtualChannels.Select((c, i) => new PlaybackChannel(
            profile.EndpointNames[EndpointKey.VirtualPlayback(i).StorageKey], c.Bus, c.Gain.ToFader(),
            c.LoopbackEnabled, c.Loopback.ToFader())).ToArray();
        var playback = new PlaybackState(channels, profile.PlaybackBuses.Select(b => b.Master.ToFader()).ToArray(), buses)
        {
            StreamMix = profile.StreamMix?.ToState(importedPairs) ?? StreamMixState.Default(importedPairs)
        };
        var result = current.SaveActivePlayback(playback) with { HasLayout = true, ActiveVirtualSlots = slots };
        foreach (var key in keys)
            result = result.WithLocalName(key, profile.EndpointNames[key.StorageKey]);
        result.Validate();
        return result;
    }
}
