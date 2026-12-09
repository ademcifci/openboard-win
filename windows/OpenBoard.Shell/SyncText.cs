namespace OpenBoard.Shell;

/// <summary>The words the Sync dialog and the Settings summary show.</summary>
public static class SyncText
{
    public static string Summary(bool enabled, int peers) =>
        !enabled ? "Off" : peers == 0 ? "On · No paired devices" : $"On · {Count(peers, "paired device")}";

    public static string Presence(bool online) => online ? "Online" : "Offline";

    /// <summary>"Last synced 5 minutes ago"; <paramref name="lastSyncUnix"/> is null until the first sync of this session.</summary>
    public static string LastSynced(long? lastSyncUnix, DateTimeOffset now)
    {
        if (lastSyncUnix is not { } unix) return "Not synced yet";
        var age = now - DateTimeOffset.FromUnixTimeSeconds(unix);
        if (age < TimeSpan.FromMinutes(1)) return "Last synced just now";
        if (age < TimeSpan.FromHours(1)) return $"Last synced {Ago((int)age.TotalMinutes, "minute")}";
        if (age < TimeSpan.FromDays(1)) return $"Last synced {Ago((int)age.TotalHours, "hour")}";
        return $"Last synced {Ago((int)age.TotalDays, "day")}";
    }

    public static string PairedWith(string name) => $"Paired with {name}";

    /// <summary>The name to send to the core: trimmed, and the computer's name when the box is empty.</summary>
    public static string DeviceName(string? typed, string fallback) =>
        string.IsNullOrWhiteSpace(typed) ? fallback : typed.Trim();

    private static string Ago(int n, string unit) => $"{Count(n, unit)} ago";

    private static string Count(int n, string unit) => n == 1 ? $"1 {unit}" : $"{n} {unit}s";
}
