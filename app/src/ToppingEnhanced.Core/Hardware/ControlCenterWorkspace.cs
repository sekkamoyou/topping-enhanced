using System.Text.Json;
using ToppingEnhanced.Core.Models;

namespace ToppingEnhanced.Core.Hardware;

public static class ControlCenterWorkspace
{
    public static string SettingsPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
        "TOPPING Pro", "TOPPING Professional Control Center", "sound_card_workspace_file.TPconfig");

    public static HardwareWorkspace ReadCurrent() => ReadCurrent(SettingsPath);

    public static HardwareWorkspace ReadCurrent(string settings, HardwareWorkspace? previous = null)
    {
        using var file = JsonDocument.Parse(ReadShared(settings));
        var root = file.RootElement;
        string directory = root.GetProperty("WS_DATA_PATH").GetString() ?? "";
        string name = root.GetProperty("LastWorkspaceOpened_E2x2_OTG").GetString() ?? "";
        if (!Path.IsPathFullyQualified(directory) || string.IsNullOrWhiteSpace(name) || Path.GetFileName(name) != name)
            throw new InvalidDataException($"No valid E2x2 OTG workspace is configured in {settings}.");
        string path = Path.Combine(directory, "E2X2_OTG", $"E2X2_OTG_{name}.TPwork");
        var writeTime = File.GetLastWriteTimeUtc(path);
        string json = ReadShared(path);
        if (writeTime != File.GetLastWriteTimeUtc(path)) throw new IOException("The TOPPING workspace changed while being read.");
        if (previous?.SourcePath == path && previous.FileContents == json && previous.SourceWriteTimeUtc == writeTime)
            return previous;
        try
        {
            return Parse(json, name) with { SourcePath = path, FileContents = json, SourceWriteTimeUtc = writeTime };
        }
        catch (Exception error) when (error is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            throw new InvalidDataException($"Cannot read the E2x2 OTG workspace at {path}: {error.Message}", error);
        }
    }

    private static string ReadShared(string path)
    {
        using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    public static HardwareWorkspace Parse(string json, string name)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        var inputs = new HardwareLevel[3];
        var values = new Dictionary<ushort, int>();
        for (int i = 0; i < inputs.Length; i++)
        {
            var item = root.GetProperty($"IN{i + 1}");
            var input = (HardwareInput)i;
            inputs[i] = new(Math.Clamp(item.GetProperty("IN_volume").GetInt32(), -110, 20),
                Muted: Flag(item, "MUTEEnable"), Solo: Flag(item, "SOLOEnable"), Phase: Flag(item, "ANTIEnable"));
            values[E2x2OtgHidProtocol.InputSwitch(input, HardwareInputSwitch.Monitor)] = Flag(item, "MONIEnable") ? 1 : 0;
            if (input == HardwareInput.Mobile) continue;
            values[E2x2OtgHidProtocol.InputSwitch(input, HardwareInputSwitch.Phantom)] = Flag(item, "P48VEnable") ? 1 : 0;
            values[E2x2OtgHidProtocol.InputSwitch(input, HardwareInputSwitch.Instrument)] = Flag(item, "INSTEnable") ? 1 : 0;
        }

        var mixes = new HardwareStereo[4][];
        for (int bus = 0; bus < mixes.Length; bus++)
        {
            var item = root.GetProperty($"MixSave{(char)('A' + bus)}");
            mixes[bus] = Enumerable.Range(1, 6).Select(source =>
            {
                string prefix = $"MixParmeter_{source}.";
                HardwareLevel Side(string side) => new(Fader(item, prefix + $"Mix_volume_{side}"),
                    Math.Clamp(item.GetProperty(prefix + $"Mix_channel_{side}").GetInt32(), 0, 100),
                    Flag(item, prefix + $"MUTEEnable_{side}"), Flag(item, prefix + $"SOLOEnable_{side}"),
                    Flag(item, prefix + $"ANTIEnable_{side}"));
                return new HardwareStereo(Side("L"), Side("R"), Flag(item, prefix + "LinkEnable"));
            }).ToArray();
        }

        string[] outputKeys = root.TryGetProperty("OUT56", out _)
            ? ["OUT12", "OUT34", "Loopback12", "Loopback34", "Loopback56", "OUT56"]
            : ["OUT12", "OUT34", "Loopback12", "Loopback34", "Loopback56"];
        string[] outputNames = new string[outputKeys.Length];
        var outputs = outputKeys.Select((key, i) =>
        {
            var item = root.GetProperty(key);
            var output = (HardwareOutput)i;
            int source = item.GetProperty("ChannelOUT_mode").GetInt32();
            bool savedSource = output == HardwareOutput.Optical ? E2x2OtgHidProtocol.SourceIds.Contains(source) : source is >= 1 and <= 14;
            if (savedSource && E2x2OtgHidProtocol.SupportsOutputSource(output))
                values[E2x2OtgHidProtocol.OutputSource(output)] = source;
            string? label = item.TryGetProperty("OUTParmeter_text", out var text) && text.ValueKind == JsonValueKind.String
                ? text.GetString()?.Trim() : null;
            outputNames[i] = ChannelName.IsValid(label) ? label! : "";
            HardwareLevel Side(string side) => new(E2x2OtgHidProtocol.BoundOutputDb(output, Fader(item, $"OUT_volume_{side}")),
                Muted: Flag(item, $"MUTEEnable_{side}"), Phase: Flag(item, "ANTIEnable"));
            return new HardwareStereo(Side("L"), Side("R"), Flag(item, "LinkEnable"));
        }).ToArray();

        var main = root.GetProperty("OUT12");
        void ReadGate(HardwareField field, string property)
        {
            if (main.TryGetProperty(property, out var value) && value.ValueKind is JsonValueKind.True or JsonValueKind.False)
                values[E2x2OtgHidProtocol.MainGate(field)] = value.GetBoolean() ? 1 : 0;
        }
        ReadGate(HardwareField.Headphones, "HPEnable");
        ReadGate(HardwareField.LineOut, "LINEOUTEnable");
        ReadGate(HardwareField.Aux, "AUXEnable");
        values[E2x2OtgHidProtocol.PhoneGain] = Flag(root, "Gain1_Enable") ? 1 : 0;
        if (root.TryGetProperty("mix_percentage_om1", out var blend) &&
            blend.TryGetInt32(out int percent) && percent is >= 0 and <= 100)
            values[E2x2OtgHidProtocol.MonitorBlend] = percent;
        return new(name, inputs, mixes, outputs, values) { OutputNames = outputNames };
    }

    private static bool Flag(JsonElement item, string name) => item.GetProperty(name).GetBoolean();
    private static int Fader(JsonElement item, string name)
    {
        int position = item.GetProperty(name).GetInt32();
        return position == 0 ? E2x2OtgHidProtocol.OffDb : (int)Math.Clamp((long)position - 90, -110, 20);
    }
}
