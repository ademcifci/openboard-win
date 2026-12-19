using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpenBoard.Core;

namespace OpenBoard.Shell;

/// <summary>Turns what a connector setting holds into form text and back, and offers the schedule choices. Mirrors the Mac
/// screen (ConnectorFields.swift, ConnectorSheets.swift); the core checks every value, so nothing here validates.</summary>
public static class ConnectorForm
{
    private static JsonNode? Current(ConnectorField field, ConnectorValue? value)
    {
        var text = value?.ValueJson ?? field.DefaultJson;
        if (text is null) return null;
        try { return JsonNode.Parse(text); } catch (JsonException) { return null; }
    }

    /// <summary>The saved value, or the field's default, as text: a string as is, a number as written, anything else empty.</summary>
    public static string TextOf(ConnectorField field, ConnectorValue? value) => Current(field, value) switch
    {
        JsonValue v when v.TryGetValue<string>(out var s) => s,
        JsonValue v when v.TryGetValue<double>(out var d) => d.ToString("R", CultureInfo.InvariantCulture),
        _ => string.Empty,
    };

    public static bool BoolOf(ConnectorField field, ConnectorValue? value) =>
        Current(field, value) is JsonValue v && v.TryGetValue<bool>(out var b) && b;

    /// <summary>A list setting as one item per line.</summary>
    public static string ListOf(ConnectorField field, ConnectorValue? value) =>
        Current(field, value) is JsonArray items ? string.Join('\n', items.Select(i => i?.GetValue<string>() ?? string.Empty)) : string.Empty;

    public static SortedDictionary<string, string> MappingOf(ConnectorField field, ConnectorValue? value)
    {
        var map = new SortedDictionary<string, string>(StringComparer.Ordinal);
        if (Current(field, value) is JsonObject obj)
            foreach (var (key, item) in obj)
                if (item is JsonValue v && v.TryGetValue<string>(out var s)) map[key] = s;
        return map;
    }

    /// <summary>Text to save: empty clears the setting (null).</summary>
    public static string? JsonText(string text)
    {
        var trimmed = text.Trim();
        return trimmed.Length == 0 ? null : JsonSerializer.Serialize(trimmed);
    }

    /// <summary>A number when it parses as one (saved bare), else the text, which the core then refuses with a reason.</summary>
    public static string? JsonNumber(string text)
    {
        var trimmed = text.Trim();
        if (trimmed.Length == 0) return null;
        return double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
            ? number.ToString("R", CultureInfo.InvariantCulture)
            : JsonSerializer.Serialize(trimmed);
    }

    public static string? JsonList(string text)
    {
        var lines = text.Split('\n').Select(line => line.Trim()).Where(line => line.Length > 0).ToArray();
        return lines.Length == 0 ? null : JsonSerializer.Serialize(lines);
    }

    public static string? JsonMapping(IReadOnlyDictionary<string, string> map) =>
        map.Count == 0 ? null : JsonSerializer.Serialize(new SortedDictionary<string, string>(map.ToDictionary(p => p.Key, p => p.Value), StringComparer.Ordinal));

    public static string JsonBool(bool on) => on ? "true" : "false";

    private static readonly (string Value, ulong Seconds, string Label)[] Paces =
    [
        ("1m", 60, "Every minute"), ("5m", 300, "Every 5 minutes"), ("15m", 900, "Every 15 minutes"),
        ("30m", 1800, "Every 30 minutes"), ("1h", 3600, "Every hour"), ("6h", 21_600, "Every 6 hours"), ("1d", 86_400, "Every day"),
    ];

    /// <summary>The paces at or slower than the connector's fastest, led by its own pace when that is not one of them.</summary>
    public static IReadOnlyList<(string Value, string Label)> Choices(ConnectorInfo connector)
    {
        var choices = Paces.Where(p => p.Seconds >= connector.FastestSeconds).Select(p => (p.Value, p.Label)).ToList();
        if (connector.Fastest.Length > 0 && choices.All(c => c.Value != connector.Fastest))
            choices.Insert(0, (connector.Fastest, $"As often as it allows ({connector.Fastest})"));
        return choices;
    }

    /// <summary>True when the current pace is none of the choices: a cron line or an odd duration.</summary>
    public static bool IsCustom(ConnectorInfo connector) => Choices(connector).All(c => c.Value != connector.Every);

    /// <summary>The value to save for a chosen pace: the connector's own pace is saved as "nothing".</summary>
    public static string? EveryToSave(ConnectorInfo connector, string text)
    {
        var trimmed = text.Trim();
        return trimmed.Length == 0 || trimmed == connector.Fastest ? null : trimmed;
    }

    public static string NextRun(long millis, DateTimeOffset now)
    {
        var when = DateTimeOffset.FromUnixTimeMilliseconds(millis);
        if (when - now < TimeSpan.FromMinutes(1)) return "now";
        var local = when.ToLocalTime();
        return $"{(when > now ? "in " + ConnectorText.Span(when - now) : ConnectorText.Ago(when, now))}, {local:d MMM, HH:mm}";
    }
}
