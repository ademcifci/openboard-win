using OpenBoard.Core;

namespace OpenBoard.Shell;

/// <summary>The words the Connectors dialog shows. Follows upstream's Mac wording (AppModel+Connectors.swift).</summary>
public static class ConnectorText
{
    /// <summary>What a connector's row says under its name: running now, why it needs a look, or how the last run went.</summary>
    public static string Summary(ConnectorInfo connector, DateTimeOffset now)
    {
        if (connector.Running) return connector.LiveStatus.Length == 0 ? "Running…" : connector.LiveStatus;
        if (connector.Attention.Length > 0) return connector.Attention;
        if (connector.LastRun is not { } run) return connector.Enabled || connector.Projects.Count > 0 ? "Not run yet" : "Off";
        var when = Ago(DateTimeOffset.FromUnixTimeMilliseconds(run.EndedAt), now);
        return run.Status.Length == 0 ? $"Ran {when}" : $"{run.Status} · {when}";
    }

    /// <summary>The title-bar button's name: why connectors need a look (questions included), or null when none do.</summary>
    public static string? AttentionLabel(IReadOnlyList<ConnectorInfo> needing) => needing.Count switch
    {
        0 => null,
        1 => $"{needing[0].Name} needs a look: {needing[0].Attention}",
        var n => $"{n} connectors need a look",
    };

    public static string ModeTitle(ConnectorInfo connector) => connector.Mode switch
    {
        "schedule" => connector.Every.Length == 0 ? "On a schedule"
            : connector.Every.Contains(' ') || connector.Every.StartsWith('@') ? $"At {connector.Every}" : $"Every {connector.Every}",
        "always" => "Always running",
        "on-change" => "When the board changes",
        _ => "When you run it",
    };

    /// <summary>On, or on for at least one project: what "Run all" and "Run now" need.</summary>
    public static bool IsOn(ConnectorInfo connector) => connector.Enabled || connector.Projects.Count > 0;

    public static bool CanRunAll(ConnectorInfo connector) => IsOn(connector) && connector.Missing.Count == 0 && !connector.Running;

    /// <summary>S3 Sync is upstream's sync; ours is a second engine on the same store. Warn, never block.</summary>
    public static string? SyncWarning(ConnectorInfo connector, bool ourSyncIsOn) =>
        ourSyncIsOn && connector.Id == "s3"
            ? "This PC also has OpenBoard's own sync on. Two sync engines on one store can send the same change twice. Use one of them."
            : null;

    internal static string Ago(DateTimeOffset then, DateTimeOffset now)
    {
        var age = now - then;
        if (age < TimeSpan.FromMinutes(1)) return "just now";
        if (age < TimeSpan.FromHours(1)) return Count((int)age.TotalMinutes, "minute");
        if (age < TimeSpan.FromDays(1)) return Count((int)age.TotalHours, "hour");
        return Count((int)age.TotalDays, "day");
    }

    /// <summary>"5 minutes", "2 hours", "3 days": how far off a time is.</summary>
    internal static string Span(TimeSpan span)
    {
        if (span < TimeSpan.FromHours(1)) return Plain((int)Math.Max(1, span.TotalMinutes), "minute");
        if (span < TimeSpan.FromDays(1)) return Plain((int)span.TotalHours, "hour");
        return Plain((int)span.TotalDays, "day");
    }

    private static string Plain(int n, string unit) => n == 1 ? $"1 {unit}" : $"{n} {unit}s";

    private static string Count(int n, string unit) => (n == 1 ? $"1 {unit}" : $"{n} {unit}s") + " ago";
}
