using System.Text.Json;
using ToppingEnhanced.Core.Models;

namespace ToppingEnhanced.Core.Storage;

public sealed record MixerPreferences(bool StartWithWindows = false, bool MinimizeToTray = false);

public sealed class PresetStore
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private readonly string root;
    private string State => Path.Combine(root, "state.json");
    private string Settings => Path.Combine(root, "settings.json");
    private string Presets => Path.Combine(root, "presets");

    public PresetStore(string? directory = null) => root = directory ??
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "topping-enhanced");

    public MixerState? LoadState() => File.Exists(State) ? ReadMixer(State) : null;
    public void SaveState(MixerState value) { value.Validate(); Write(State, value); }
    public MixerPreferences LoadPreferences() => File.Exists(Settings)
        ? JsonSerializer.Deserialize<MixerPreferences>(File.ReadAllText(Settings), Json) ?? new() : new();
    public void SavePreferences(MixerPreferences value) => Write(Settings, value);
    public string[] ListPresets() => Directory.Exists(Presets)
        ? Directory.EnumerateFiles(Presets, "*.json").Select(Path.GetFileNameWithoutExtension).OfType<string>()
            .Order(StringComparer.CurrentCultureIgnoreCase).ToArray()
        : [];
    public MixerState LoadPreset(string name) => ReadMixer(PresetPath(name));
    public void SavePreset(string name, MixerState value) { value.Validate(); Write(PresetPath(name), value); }

    private string PresetPath(string name)
    {
        var stem = name.Split('.')[0];
        if (string.IsNullOrWhiteSpace(name) || name.Length > 64 || name != name.Trim() ||
            name.EndsWith('.') || name is "." or ".." || name.Any(c => char.IsControl(c) || "<>:\"/\\|?*".Contains(c)) ||
            System.Text.RegularExpressions.Regex.IsMatch(stem, @"^(CON|PRN|AUX|NUL|COM[1-9¹²³]|LPT[1-9¹²³])$", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            throw new ArgumentException("Enter a valid preset name of up to 64 characters.", nameof(name));
        return Path.Combine(Presets, name + ".json");
    }

    private static MixerState ReadMixer(string file)
    {
        var result = JsonSerializer.Deserialize<MixerState>(File.ReadAllText(file), Json)
            ?? throw new InvalidDataException("Mixer state is empty.");
        result.Validate();
        return result;
    }

    internal static void Write<T>(string destination, T value, JsonSerializerOptions? options = null) =>
        WriteBytes(destination, JsonSerializer.SerializeToUtf8Bytes(value, options ?? Json));

    internal static byte[] SerializeConfig(ChannelConfiguration configuration) =>
        JsonSerializer.SerializeToUtf8Bytes(configuration, Json);

    internal static void WriteBytes(string destination, byte[] bytes)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        string temp = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temp, bytes);
            File.Move(temp, destination, true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}
