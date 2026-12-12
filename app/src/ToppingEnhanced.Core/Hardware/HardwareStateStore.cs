using System.Text.Json;
using ToppingEnhanced.Core.Storage;

namespace ToppingEnhanced.Core.Hardware;

public sealed class HardwareStateStore
{
    private sealed record Override(int Value, int? VendorValue, DateTime EditedAtUtc);

    private const int Missing = int.MinValue;
    private readonly string path;

    public HardwareStateStore(string? directory = null) => path = Path.Combine(directory ??
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "topping-enhanced"), "hardware-state.json");

    internal HardwareWorkspace Merge(string device, HardwareWorkspace vendor, bool prune)
    {
        var saved = Read();
        if (!saved.TryGetValue(Scope(device, vendor), out var overrides)) return vendor;

        bool changed = false;
        int Resolve(string key, int value, Func<int, bool> valid)
        {
            if (!overrides.TryGetValue(key, out var local)) return value;
            int? vendorValue = value == Missing ? null : value;
            if (!valid(local.Value) || vendor.SourceWriteTimeUtc >= local.EditedAtUtc &&
                local.VendorValue != vendorValue)
            {
                overrides.Remove(key);
                changed = true;
                return value;
            }
            return local.Value;
        }

        var merged = Map(vendor, Resolve, overrides.Keys.ToArray());
        if (changed && prune) PresetStore.Write(path, saved);
        return merged;
    }

    internal void Save(string device, HardwareWorkspace vendor, HardwareWorkspace before, HardwareWorkspace after)
    {
        var original = Fields(vendor);
        var previous = Fields(before);
        var changed = Fields(after).Where(field => !previous.TryGetValue(field.Key, out int value) || value != field.Value).ToArray();
        if (changed.Length == 0) return;

        var saved = Read();
        string scope = Scope(device, vendor);
        if (!saved.TryGetValue(scope, out var overrides)) saved.Add(scope, overrides = []);
        var editedAt = DateTime.UtcNow;
        foreach (var (key, value) in changed)
        {
            int? baseline = original.TryGetValue(key, out int raw) ? raw : null;
            if (baseline == value) overrides.Remove(key);
            else overrides[key] = new(value, baseline, editedAt);
        }
        if (overrides.Count == 0) saved.Remove(scope);
        PresetStore.Write(path, saved);
    }

    private Dictionary<string, Dictionary<string, Override>> Read()
    {
        if (!File.Exists(path)) return new(StringComparer.OrdinalIgnoreCase);
        var saved = JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, Override>>>(File.ReadAllText(path))
            ?? throw new InvalidDataException("Invalid hardware state.");
        if (saved.Values.Any(fields => fields is null || fields.Values.Any(value => value is null)))
            throw new InvalidDataException("Invalid hardware overrides.");
        return new(saved, StringComparer.OrdinalIgnoreCase);
    }

    private static string Scope(string device, HardwareWorkspace vendor) => device + "\n" + vendor.SourcePath;

    private static Dictionary<string, int> Fields(HardwareWorkspace source)
    {
        var fields = new Dictionary<string, int>();
        Map(source, (key, value, _) => { fields.Add(key, value); return value; }, []);
        return fields;
    }

    private static HardwareWorkspace Map(HardwareWorkspace source, Func<string, int, Func<int, bool>, int> resolve,
        string[] extraKeys)
    {
        const string scalar = "scalar/";
        var values = new Dictionary<ushort, int>(source.Values);
        foreach (var key in extraKeys)
        {
            if (!key.StartsWith(scalar, StringComparison.Ordinal) || !ushort.TryParse(key.AsSpan(scalar.Length), out ushort selector) ||
                values.ContainsKey(selector)) continue;
            // Only previously written, known scalars can be restored without a vendor baseline.
            int value = resolve(key, Missing, candidate => E2x2OtgHidProtocol.IsWritableScalar(new(selector, candidate)));
            if (value != Missing) values.Add(selector, value);
        }
        foreach (var (selector, value) in source.Values)
            values[selector] = resolve(scalar + selector, value,
                candidate => E2x2OtgHidProtocol.IsStateFeedback(new(selector, candidate)));

        HardwareLevel Level(HardwareLevel level, string key, HardwareOutput? output = null) => level with
        {
            Db = OutputDb(resolve(key + "/db", level.Db, db => db is >= E2x2OtgHidProtocol.OffDb and <= 20), output),
            Pan = resolve(key + "/pan", level.Pan, pan => pan is >= 0 and <= 100),
            Muted = Flag(key + "/mute", level.Muted),
            Solo = Flag(key + "/solo", level.Solo),
            Phase = Flag(key + "/phase", level.Phase)
        };
        static int OutputDb(int db, HardwareOutput? output) =>
            output is { } hardware ? E2x2OtgHidProtocol.BoundOutputDb(hardware, db) : db;
        bool Flag(string key, bool value) => resolve(key, value ? 1 : 0, candidate => candidate is 0 or 1) == 1;
        HardwareStereo Stereo(HardwareStereo stereo, string key, HardwareOutput? output = null) =>
            new(Level(stereo.Left, key + "/left", output), Level(stereo.Right, key + "/right", output), Flag(key + "/link", stereo.Linked));

        return source with
        {
            Inputs = source.Inputs.Select((level, index) => Level(level, $"input/{index}")).ToArray(),
            Mixes = source.Mixes.Select((mix, bus) => mix.Select((strip, index) => Stereo(strip, $"mix/{bus}/{index}")).ToArray()).ToArray(),
            Outputs = source.Outputs.Select((strip, index) => Stereo(strip, $"output/{index}", (HardwareOutput)index)).ToArray(),
            Values = values
        };
    }
}
