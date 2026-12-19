using System.Text.Json;
using ToppingEnhanced.Core.Endpoints;
using ToppingEnhanced.Core.Models;

namespace ToppingEnhanced.Core.Storage;

public sealed record SavedEndpointName(string Name, bool Local, bool Pending, bool ApplyOnEnable = false);

public sealed record ChannelConfiguration(PlaybackState Playback, bool HasLayout, bool[] PendingNames, bool[]? CustomNames = null,
    Dictionary<string, SavedEndpointName>? EndpointNames = null, bool MinimizeToTrayOnClose = true, bool StartWithWindows = false,
    string Language = "auto", int[]? ActiveVirtualSlots = null)
{
    public bool UsesNeutralPlaybackDefaults { get; init; }
    public bool StreamDeckEnabled { get; init; }

    public static ChannelConfiguration Default(int pairs = VirtualChannels.DefaultVirtualPairs) => new(PlaybackState.Starter(pairs), false,
        new bool[pairs], new bool[pairs], ActiveVirtualSlots: Enumerable.Range(0, pairs).ToArray()) { UsesNeutralPlaybackDefaults = true };

    public int[] VisibleSlots(int provisioned) => (ActiveVirtualSlots ?? Enumerable.Range(0, VirtualChannels.DefaultVirtualPairs))
        .Where(slot => slot < provisioned).Order().ToArray();

    public ChannelConfiguration WithActiveSlot(PlaybackState current, int slot, bool active)
    {
        if (slot < 0 || slot >= current.Channels.Length) throw new ArgumentOutOfRangeException(nameof(slot));
        var slots = VisibleSlots(VirtualChannels.MaxVirtualPairs);
        return SaveActivePlayback(current) with
        {
            ActiveVirtualSlots = (active ? slots.Append(slot).Distinct() : slots.Where(i => i != slot)).Order().ToArray(),
            HasLayout = true
        };
    }

    public ChannelConfiguration EnsurePairs(int pairs)
    {
        if (pairs <= Playback.Channels.Length) return this;
        return this with
        {
            Playback = Playback.WithPairCount(pairs),
            PendingNames = GrowFlags(PendingNames, pairs),
            CustomNames = GrowFlags(CustomNames ?? InitialCustomNames(), pairs)
        };
    }

    public ChannelConfiguration SaveActivePlayback(PlaybackState active)
    {
        var expanded = EnsurePairs(active.Channels.Length);
        var dormant = expanded.Playback.Channels.Skip(active.Channels.Length)
            .Select(channel => channel with { Bus = active.VirtualDestination(channel.Bus) });
        var dormantSends = expanded.Playback.StreamMix.Sends.Skip(active.Channels.Length);
        return expanded with
        {
            Playback = active with
            {
                Channels = [.. active.Channels, .. dormant],
                StreamMix = active.StreamMix with { Sends = [.. active.StreamMix.Sends, .. dormantSends] }
            }
        };
    }

    private static bool[] GrowFlags(bool[] flags, int pairs)
    {
        var result = new bool[pairs];
        flags.CopyTo(result, 0);
        return result;
    }

    public ChannelConfiguration WithLocalName(int index, string name)
    {
        if (!ChannelName.IsValid(name)) throw new ArgumentException("Enter a name of 1–128 characters.", nameof(name));
        var playback = Playback.WithChannel(index, Playback.Channels[index] with { Name = name });
        var custom = CustomNames is null ? InitialCustomNames() : (bool[])CustomNames.Clone();
        custom[index] = true;
        return (this with { Playback = playback, CustomNames = custom }).WithPending(index, true);
    }

    public ChannelConfiguration WithPending(int index, bool pending)
    {
        bool[] copy = [.. PendingNames];
        copy[index] = pending;
        return this with { PendingNames = copy };
    }

    public ChannelConfiguration WithLiveName(int index, string? name)
    {
        var current = Playback.Channels[index];
        if (HasLocalName(index))
            return WithPending(index, current.Name != name);
        if (!ChannelName.IsValid(name)) return this;
        return (this with { Playback = Playback.WithChannel(index, current with { Name = name! }) }).WithPending(index, false);
    }

    public bool HasLocalName(int index) => CustomNames?[index] == true || PendingNames[index];

    public string EndpointName(EndpointKey key) =>
        key.PlaybackChannel is int i ? Playback.Channels[i].Name : ReadEndpointName(key).Name;

    public bool HasLocalName(EndpointKey key) =>
        key.PlaybackChannel is int i ? HasLocalName(i) : ReadEndpointName(key).Local;

    public bool IsNamePending(EndpointKey key) =>
        key.PlaybackChannel is int i ? PendingNames[i] : ReadEndpointName(key).Pending;

    public bool ApplyNameOnEnable(EndpointKey key) =>
        key.Flow == AudioFlow.Capture && key.VirtualChannel.HasValue && ReadEndpointName(key).ApplyOnEnable;

    public ChannelConfiguration WithLocalName(EndpointKey key, string name, bool applyOnEnable = false)
    {
        if (!key.IsValid || key.IsStreamMix || !ChannelName.IsValid(name)) throw new ArgumentException("Invalid endpoint name.", nameof(name));
        if (key.PlaybackChannel is int i) return WithLocalName(i, name);
        return SaveEndpointName(key, new(name, true, true, applyOnEnable && key.VirtualChannel.HasValue));
    }

    public ChannelConfiguration WithPending(EndpointKey key, bool pending) =>
        key.IsStreamMix ? this : key.PlaybackChannel is int i ? WithPending(i, pending) :
            SaveEndpointName(key, ReadEndpointName(key) with { Pending = pending });

    public ChannelConfiguration WithLiveName(EndpointKey key, string? name)
    {
        if (!key.IsValid || key.IsStreamMix) return this;
        if (key.PlaybackChannel is int i) return WithLiveName(i, name);
        var current = ReadEndpointName(key);
        if (current.Local) return SaveEndpointName(key, current with { Pending = current.Name != name });
        if (!ChannelName.IsValid(name)) return this;
        return SaveEndpointName(key, new(name!, false, false));
    }

    private SavedEndpointName ReadEndpointName(EndpointKey key)
    {
        if (EndpointNames?.TryGetValue(key.StorageKey, out var saved) == true) return saved;
        // Before endpoint naming, Playback aliases lived only in the bus model.
        if (key.PlaybackBus is int bus && Playback.BusSettings(bus).Alias is { Length: > 0 } alias)
            return new(alias, true, false);
        return new(key.DefaultName, false, false);
    }

    private ChannelConfiguration SaveEndpointName(EndpointKey key, SavedEndpointName value)
    {
        var copy = EndpointNames is null ? new Dictionary<string, SavedEndpointName>() : new(EndpointNames);
        copy[key.StorageKey] = value;
        var playback = key.PlaybackBus is int bus ? Playback.SetAlias(bus, value.Name == key.DefaultName ? "" : value.Name) : Playback;
        return this with { Playback = playback, EndpointNames = copy };
    }

    internal ChannelConfiguration MigrateNames()
    {
        if (UsesNeutralPlaybackDefaults && CustomNames is not null) return this;
        var custom = CustomNames ?? InitialCustomNames();
        var playback = Playback;
        if (!UsesNeutralPlaybackDefaults)
        {
            for (int i = 0; i < Playback.Channels.Length; i++)
            {
                var channel = playback.Channels[i];
                if (!custom[i] && !PendingNames[i] && LegacyVirtualNames.Matches(i, channel.Name))
                    playback = playback.WithChannel(i, channel with { Name = PlaybackState.DefaultNames[i] });
            }
        }
        return this with { Playback = playback, CustomNames = custom, UsesNeutralPlaybackDefaults = true };
    }

    // Older files only distinguished pending names. Keep non-stock labels as restore candidates.
    private bool[] InitialCustomNames() => PendingNames.Select((pending, i) =>
        pending || Playback.Channels[i].Name != PlaybackState.DefaultNames[i] &&
            (UsesNeutralPlaybackDefaults || !LegacyVirtualNames.Matches(i, Playback.Channels[i].Name))).ToArray();

    public void Validate()
    {
        if (ActiveVirtualSlots is { } slots && !VirtualChannels.ValidSlots(slots, Playback?.Channels?.Length ?? 0) ||
            Language is not ("auto" or "en" or "ko") || Playback?.Channels is null || PendingNames?.Length != Playback.Channels.Length ||
            CustomNames is not null && CustomNames.Length != Playback.Channels.Length ||
            EndpointNames is not null && EndpointNames.Any(entry => !EndpointKey.TryParse(entry.Key, out var key) ||
                key.IsStreamMix || key.PlaybackChannel.HasValue || entry.Value is null || !ChannelName.IsValid(entry.Value.Name) ||
                (entry.Value.Pending || entry.Value.ApplyOnEnable) && !entry.Value.Local ||
                entry.Value.ApplyOnEnable && !key.VirtualChannel.HasValue))
            throw new InvalidDataException("Invalid channel configuration.");
        Playback.Validate();
    }
}

public sealed class ChannelConfigStore
{
    private readonly string path;
    private byte[]? lastWritten;
    public ChannelConfigStore(string? directory = null) => path = Path.Combine(directory ??
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "topping-enhanced"), "channel-config.json");

    public bool Exists => File.Exists(path);

    public ChannelConfiguration Load()
    {
        if (!File.Exists(path)) return ChannelConfiguration.Default();
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        var configuration = document.RootElement.Deserialize<ChannelConfiguration>()
            ?? throw new InvalidDataException("The channel configuration is empty.");
        configuration.Validate();
        if (configuration.ActiveVirtualSlots is null)
        {
            int count = VirtualChannels.DefaultVirtualPairs;
            if (document.RootElement.TryGetProperty("ActiveVirtualPairCount", out var legacy) &&
                (legacy.ValueKind != JsonValueKind.Number || !legacy.TryGetInt32(out count) || !VirtualChannels.ValidCount(count)))
                throw new InvalidDataException("Invalid legacy virtual channel count.");
            configuration = configuration.EnsurePairs(count) with { ActiveVirtualSlots = Enumerable.Range(0, count).ToArray() };
        }
        return configuration.MigrateNames();
    }

    public void Save(ChannelConfiguration configuration)
    {
        configuration.Validate();
        var bytes = PresetStore.SerializeConfig(configuration);
        // Stream preferences are saved immediately, then acknowledged by the DSP.
        // Never suppress recovery if another process removed or replaced the file.
        if (bytes.AsSpan().SequenceEqual(lastWritten) && MatchesFile(bytes)) return;
        PresetStore.WriteBytes(path, bytes);
        lastWritten = bytes;
    }

    private bool MatchesFile(ReadOnlySpan<byte> expected)
    {
        try
        {
            using var file = File.OpenRead(path);
            if (file.Length != expected.Length) return false;
            Span<byte> buffer = stackalloc byte[4096];
            while (!expected.IsEmpty)
            {
                int count = file.Read(buffer);
                if (count == 0 || count > expected.Length || !expected[..count].SequenceEqual(buffer[..count])) return false;
                expected = expected[count..];
            }
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
    }
}
