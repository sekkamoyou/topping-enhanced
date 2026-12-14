using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ToppingEnhanced.App;

internal sealed record DeckTarget(string Id, string Name, bool Available, bool Writable,
    double? Db = null, bool? Muted = null, bool? Off = null, int? MinDb = null, int? MaxDb = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] double? Peak = null, bool? Enabled = null,
    double? PeakL = null, double? PeakR = null)
{
    internal DeckTarget WithMeterPeaks(double? left = null, double? right = null, double? mono = null)
    {
        double? Measured(double? value) => Available && value is double db && double.IsFinite(db) ? db : null;
        left = Measured(left);
        right = Measured(right);
        double? peak = left is double l && right is double r ? Math.Max(l, r) : left ?? right ?? Measured(mono);
        if (Peak == peak && PeakL == left && PeakR == right) return this;
        return this with { Peak = peak, PeakL = left, PeakR = right };
    }
}

internal sealed record DeckSnapshot(bool Online, bool Locked, IReadOnlyList<DeckTarget> Targets)
{
    public int V => 1;
    public string Type => "state";

    internal bool SameState(DeckSnapshot? other)
    {
        if (ReferenceEquals(this, other)) return true;
        if (other is null || Online != other.Online || Locked != other.Locked || Targets.Count != other.Targets.Count)
            return false;
        for (int i = 0; i < Targets.Count; i++)
            if (Targets[i] != other.Targets[i]) return false;
        return true;
    }
}

internal sealed record DeckResult(string Id, bool Ok, string? Error)
{
    public int V => 1;
    public string Type => "result";
}

internal sealed record DeckCommand(string Id, string Op, string? Target, int? Db, bool? Flag);

internal static class StreamDeckProtocol
{
    public const string PipeName = "ToppingEnhanced.StreamDeck.v1";
    public const int MaxRequestBytes = 4096;
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public static byte[] Encode<T>(T message) => JsonSerializer.SerializeToUtf8Bytes(message, Json);

    public static (DeckCommand? Command, string? Id, string Error) Parse(ReadOnlyMemory<byte> json)
    {
        string? id = null;
        try
        {
            using var parsed = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 4 });
            var root = parsed.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return (null, null, "invalid_request");
            id = root.TryGetProperty("id", out var identifier) && identifier.ValueKind == JsonValueKind.String
                ? identifier.GetString() : null;
            if (!ValidId(id)) return (null, null, "invalid_request");

            var fields = new HashSet<string>(StringComparer.Ordinal);
            foreach (var field in root.EnumerateObject())
                if (field.Name is not ("v" or "id" or "op" or "target" or "value") || !fields.Add(field.Name))
                    return (null, id, "invalid_request");
            if (!root.TryGetProperty("v", out var version) || version.ValueKind != JsonValueKind.Number ||
                !version.TryGetInt32(out int v) || v != 1)
                return (null, id, "invalid_version");
            if (!root.TryGetProperty("op", out var operation) || operation.ValueKind != JsonValueKind.String)
                return (null, id, "invalid_request");

            string op = operation.GetString()!;
            bool hasTarget = root.TryGetProperty("target", out var rawTarget);
            bool hasValue = root.TryGetProperty("value", out var value);
            if (op is "show" or "hide" or "snapshot")
                return hasTarget || hasValue ? (null, id, "invalid_request") : (new(id!, op, null, null, null), id, "");
            if (op is not ("adjust" or "set" or "toggleMute" or "mute" or "toggleGate" or "gate"))
                return (null, id, "unsupported");

            string? target = hasTarget && rawTarget.ValueKind == JsonValueKind.String ? rawTarget.GetString() : null;
            if (target is null || !ValidTarget(target)) return (null, id, "invalid_target");
            bool isGate = target.StartsWith("gate:", StringComparison.Ordinal);
            if (isGate != (op is "toggleGate" or "gate")) return (null, id, "unsupported");

            if (op is "set" or "adjust")
            {
                if (!hasValue || value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out int db) ||
                    db is < -120 or > 120 || op == "adjust" && db == 0)
                    return (null, id, "invalid_value");
                return (new(id!, op, target, db, null), id, "");
            }
            if (op is "mute" or "gate")
                return value.ValueKind is JsonValueKind.True or JsonValueKind.False
                    ? (new(id!, op, target, null, value.GetBoolean()), id, "") : (null, id, "invalid_value");
            return hasValue ? (null, id, "invalid_request") : (new(id!, op, target, null, null), id, "");
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or ArgumentException)
        {
            return (null, id, "invalid_request");
        }
    }

    private static bool ValidId(string? id)
    {
        if (id is null || id.Length is < 1 or > 64) return false;
        foreach (char c in id)
            if (!(char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' or ':')) return false;
        return true;
    }

    internal static bool ValidTarget(string target)
    {
        if (target is "stream" or "gate:headphones" or "gate:trs" or "gate:aux") return true;
        if (target.Length > 14) return false;
        string[] parts = target.Split(':');
        if (parts.Length is < 2 or > 3) return false;
        int maximum = parts[0] switch
        {
            "virtual" or "loopback" or "send" => 11,
            "bus" => 3,
            "input" or "output" or "hwloop" => 2,
            _ => -1
        };
        string index = parts[1];
        if (index.Length is < 1 or > 2 || index[0] == '0' && index.Length > 1) return false;
        foreach (char c in index)
            if (!char.IsAsciiDigit(c)) return false;
        return int.Parse(index, System.Globalization.CultureInfo.InvariantCulture) <= maximum &&
            (parts.Length == 2 || parts[0] is "output" or "hwloop" && parts[2] is "l" or "r");
    }
}
