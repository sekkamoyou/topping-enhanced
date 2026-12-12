using System.Globalization;
using System.Text.RegularExpressions;
using ToppingEnhanced.Core.Models;

namespace ToppingEnhanced.Core.Endpoints;

public enum AudioFlow { Render, Capture }

public readonly record struct EndpointKey(AudioFlow Flow, int Profile)
{
    public bool IsValid => Flow switch
    {
        AudioFlow.Render => Profile is >= 1 and <= 4 + VirtualChannels.MaxVirtualPairs,
        AudioFlow.Capture => Profile is >= 1 and <= VirtualChannels.StreamMixCaptureProfile,
        _ => false
    };

    public string Folder => Flow == AudioFlow.Render ? "plb" : "rec";
    public string ProfileKey => $"sd{Profile}";
    public string StorageKey => $"{Folder}/{ProfileKey}";
    public int? PlaybackChannel => Flow == AudioFlow.Render && Profile is >= 5 and <= 4 + VirtualChannels.MaxVirtualPairs ? Profile - 5 : null;
    public int? PlaybackBus => Flow == AudioFlow.Render && Profile is >= 1 and <= 4 ? Profile - 1 : null;
    private int? CaptureChannel => Flow == AudioFlow.Capture && Profile is >= 6 and <= 5 + VirtualChannels.MaxVirtualPairs ? Profile - 6 : null;
    public int? VirtualChannel => PlaybackChannel ?? CaptureChannel;
    public bool IsStreamMix => this == StreamMix;

    public string HardwareLabel => Flow == AudioFlow.Render
        ? PlaybackBus is int bus ? Pair("Playback", bus) : Pair("Virt Out", Profile - 5)
        : Profile switch
        {
            1 => "Analog IN 1/2",
            2 => "Mobile IN",
            <= 5 => $"Loopback {Profile * 2 - 5}+{Profile * 2 - 4}",
            VirtualChannels.StreamMixCaptureProfile => "Stream Mix",
            _ => Pair("Virt In", Profile - 6)
        };

    public string DefaultName => HardwareLabel;
    public static EndpointKey Bus(int index) => new(AudioFlow.Render, index + 1);
    public static EndpointKey VirtualPlayback(int index) => new(AudioFlow.Render, index + 5);
    public static EndpointKey Analog => new(AudioFlow.Capture, 1);
    public static EndpointKey Mobile => new(AudioFlow.Capture, 2);
    public static EndpointKey Loopback(int index) => new(AudioFlow.Capture, index + 3);
    public static EndpointKey VirtualCapture(int index) =>
        index is >= 0 and < VirtualChannels.MaxVirtualPairs ? new(AudioFlow.Capture, index + 6) : default;
    public static EndpointKey StreamMix => new(AudioFlow.Capture, VirtualChannels.StreamMixCaptureProfile);
    public static EndpointKey DeviceInput(int monoIndex) => new(AudioFlow.Capture, monoIndex / 2 + 1);
    public static EndpointKey? HardwareSource(int source) => source switch
    {
        1 or 3 or 5 => Analog,
        2 => Mobile,
        >= 7 and <= 10 => Bus(source - 7),
        _ => null
    };

    public static bool TryParse(string storageKey, out EndpointKey key)
    {
        key = default;
        AudioFlow? flow = storageKey.StartsWith("plb/sd", StringComparison.Ordinal) ? AudioFlow.Render :
            storageKey.StartsWith("rec/sd", StringComparison.Ordinal) ? AudioFlow.Capture : null;
        if (flow is null || !int.TryParse(storageKey.AsSpan(6), NumberStyles.None, CultureInfo.InvariantCulture, out int number))
            return false;
        key = new(flow.Value, number);
        return key.IsValid && key.StorageKey == storageKey;
    }

    private static string Pair(string prefix, int index) => $"{prefix} {index * 2 + 1}/{index * 2 + 2}";
}

public sealed record AudioEndpoint(string Id, string? Description, string? FriendlyName, string? InterfaceName,
    string? Association, string? InstancePath, string? PinPath)
{
    public EndpointKey? Key => AudioEndpointMatcher.Match(Id, InstancePath, PinPath);
    public string? ProfileKey => Key?.ProfileKey;
    public string? DisplayName => Key is { } key ? AudioEndpointMatcher.DisplayName(key, Description) : null;
}

internal static class LegacyVirtualNames
{
    // Used only to recognize defaults from earlier installs and configuration files.
    private static readonly string[] Labels = ["System", "Game", "Voice", "Browser", "Music", "SFX"];

    internal static bool Matches(int index, string name) => index < Labels.Length &&
        (name == Labels[index] || index == 2 && name == "Voice / Discord");
}

public static partial class AudioEndpointMatcher
{
    [GeneratedRegex(@"^\{\d+\}\.TUSBAUDIO_ENUM\\VID_152A&PID_8756&KS\\([^\\]+)\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex InstancePattern();

    [GeneratedRegex(@"^\{\d+\}\.\\\\\?\\tusbaudio_enum#vid_152a&pid_8756&ks#([^#]+)#\{[a-f0-9-]+\}\\pcm_(out|in)_\d+_([cv])_([0-9][02468])_sd([1-9][0-9]?)_\d+\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PinPattern();

    [GeneratedRegex(@"^\{0\.0\.([01])\.00000000\}\.\{[0-9a-f]{8}-(?:[0-9a-f]{4}-){3}[0-9a-f]{12}\}\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex EndpointIdPattern();

    public static AudioFlow? GetFlow(string? id)
    {
        if (id is null) return null;
        var match = EndpointIdPattern().Match(id);
        return !match.Success ? null : match.Groups[1].Value == "0" ? AudioFlow.Render : AudioFlow.Capture;
    }

    public static EndpointKey? Match(string? id, string? instance, string? pin)
    {
        if (GetFlow(id) is not { } flow || instance is null || pin is null) return null;
        var identity = InstancePattern().Match(instance);
        var match = PinPattern().Match(pin);
        if (!identity.Success || !match.Success ||
            !string.Equals(identity.Groups[1].Value, match.Groups[1].Value, StringComparison.OrdinalIgnoreCase)) return null;
        string direction = flow == AudioFlow.Render ? "out" : "in";
        if (!string.Equals(match.Groups[2].Value, direction, StringComparison.OrdinalIgnoreCase)) return null;
        int index = int.Parse(match.Groups[4].Value, CultureInfo.InvariantCulture) / 2;
        int physicalCount = flow == AudioFlow.Render ? 4 : 5;
        bool virtualPin = string.Equals(match.Groups[3].Value, "v", StringComparison.OrdinalIgnoreCase);
        if (!virtualPin && index >= physicalCount) return null;
        var key = new EndpointKey(flow, (virtualPin ? physicalCount : 0) + index + 1);
        return key.IsValid && match.Groups[5].Value == key.Profile.ToString(CultureInfo.InvariantCulture) ? key : null;
    }

    public static string? DisplayName(EndpointKey key, string? description)
    {
        if (key.IsStreamMix) return key.DefaultName;
        if (!ChannelName.IsValid(description)) return null;
        string label = key.HardwareLabel;
        if (string.Equals(description, label, StringComparison.OrdinalIgnoreCase)) return key.DefaultName;
        if (key == EndpointKey.Analog && description == "Analog 1/2" ||
            key.Flow == AudioFlow.Capture && key.Profile is >= 3 and <= 5 && description == label.Replace('+', '/'))
            return label;
        if (key.VirtualChannel is int channel && description!.StartsWith(label + " (", StringComparison.OrdinalIgnoreCase) &&
            description.EndsWith(')') && LegacyVirtualNames.Matches(channel, description[(label.Length + 2)..^1]))
            return label;
        return description;
    }
}

public sealed record EndpointRenameCommand(string DeviceId, string Name, string? ProfileKey)
{
    public static bool TryParse(string[] args, out EndpointRenameCommand? command)
    {
        command = null;
        if (args.Length is not (3 or 5) || args[0] != "--rename-endpoint" ||
            AudioEndpointMatcher.GetFlow(args[1]) is not { } flow || !ChannelName.IsValid(args[2])) return false;
        string? profile = args.Length == 5 ? args[4] : null;
        if (profile is not null && (args[3] != "--sd-key" ||
            !EndpointKey.TryParse($"{(flow == AudioFlow.Render ? "plb" : "rec")}/{profile}", out var key) ||
            key.IsStreamMix)) return false;
        command = new(args[1], args[2], profile);
        return true;
    }
}

public enum EndpointRenameResult { Success, LiveOnly, NotFound, Cancelled, AccessDenied, Failed, InvalidCommand }

public readonly record struct EndpointWriteResult(int HResult, int? OpenStoreHResult = null);

public interface IAudioEndpointRenamer
{
    IReadOnlyList<AudioEndpoint> ReadEndpoints();
    Task<EndpointRenameResult> RenameAsync(EndpointKey key, string name, bool allowElevation = true);
}

public interface IAudioEndpointAccess
{
    IReadOnlyList<AudioEndpoint> ReadEndpoints();
    bool IsElevated { get; }
    EndpointWriteResult SetDescription(AudioEndpoint endpoint, string name);
    bool PersistDescription(AudioEndpoint endpoint, string name);
    Task<EndpointRenameResult> ElevateAsync(EndpointRenameCommand command);
}

public sealed class WindowsAudioEndpointRenamer(IAudioEndpointAccess access) : IAudioEndpointRenamer
{
    private const int AccessDenied = unchecked((int)0x80070005);

    public IReadOnlyList<AudioEndpoint> ReadEndpoints() => access.ReadEndpoints().Where(e => e.Key is { IsStreamMix: false }).ToArray();

    public async Task<EndpointRenameResult> RenameAsync(EndpointKey key, string name, bool allowElevation = true)
    {
        if (!key.IsValid || key.IsStreamMix || !ChannelName.IsValid(name)) return EndpointRenameResult.InvalidCommand;
        var matches = ReadEndpoints().Where(endpoint => endpoint.Key == key).Take(2).ToArray();
        if (matches.Length != 1) return EndpointRenameResult.NotFound;
        var endpoint = matches[0];
        if (!allowElevation && endpoint.Description == name) return EndpointRenameResult.LiveOnly;
        var write = access.SetDescription(endpoint, name);
        return allowElevation && write.OpenStoreHResult == AccessDenied && !access.IsElevated
            ? await access.ElevateAsync(new(endpoint.Id, name, endpoint.ProfileKey)).ConfigureAwait(false)
            : FinishRename(endpoint, name, write.HResult, persist: allowElevation);
    }

    public EndpointRenameResult RunHelper(EndpointRenameCommand command)
    {
        if (!access.IsElevated) return EndpointRenameResult.AccessDenied;
        if (AudioEndpointMatcher.GetFlow(command.DeviceId) is null || !ChannelName.IsValid(command.Name))
            return EndpointRenameResult.InvalidCommand;
        var matches = ReadEndpoints().Where(endpoint => string.Equals(endpoint.Id, command.DeviceId, StringComparison.OrdinalIgnoreCase))
            .Take(2).ToArray();
        if (matches.Length != 1) return EndpointRenameResult.NotFound;
        var match = matches[0];
        if (command.ProfileKey is not null && command.ProfileKey != match.ProfileKey) return EndpointRenameResult.InvalidCommand;
        return FinishRename(match, command.Name, access.SetDescription(match, command.Name).HResult);
    }

    private EndpointRenameResult FinishRename(AudioEndpoint endpoint, string name, int hr, bool persist = true)
    {
        if (hr == AccessDenied || hr == unchecked((int)0x80030005)) return EndpointRenameResult.AccessDenied;
        if (hr == unchecked((int)0x80070490) || hr == unchecked((int)0x80070002)) return EndpointRenameResult.NotFound;
        if (hr < 0) return EndpointRenameResult.Failed;
        return persist && access.IsElevated && access.PersistDescription(endpoint, name) ? EndpointRenameResult.Success : EndpointRenameResult.LiveOnly;
    }
}
