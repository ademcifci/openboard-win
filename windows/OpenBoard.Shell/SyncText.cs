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

    public static string ServerCodeExpiry(DateTimeOffset expires, DateTimeOffset now)
    {
        var seconds = Math.Max(0, (int)Math.Ceiling((expires - now).TotalSeconds));
        return seconds == 0 ? "Code expired. Choose Show sign-in code for a fresh code."
            : $"Code expires in {Count(seconds, "second")}.";
    }

    public static string PairedWith(string name) => $"Paired with {name}";

    /// <summary>
    /// What Import &gt; Replace also does on the paired PCs; empty when there are none. Sync passes the replace on as
    /// deletes, so whatever this PC had that the file lacks goes on the others too.
    /// </summary>
    public static string ReplaceAlsoOnPeers(IReadOnlyList<string> peerNames)
    {
        var names = peerNames.Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => n.Trim()).Distinct().ToList();
        if (names.Count == 0) return string.Empty;
        var who = names.Count switch
        {
            1 => names[0],
            2 => $"{names[0]} and {names[1]}",
            _ => $"{string.Join(", ", names.Take(names.Count - 1))} and {names[^1]}",
        };
        return $"Sync also replaces it on {who}: anything this PC has that the file does not is deleted there as well.";
    }

    /// <summary>The name to send to the core: trimmed, and the computer's name when the box is empty.</summary>
    public static string DeviceName(string? typed, string fallback) =>
        string.IsNullOrWhiteSpace(typed) ? fallback : typed.Trim();

    public const string FirewallHint =
        "Windows Firewall must allow OpenBoard on this network. Public networks block it until you allow it.";

    /// <summary>
    /// With Local network only on, an unreachable PC is usually Windows Firewall; says where to allow OpenBoard.
    /// The core words it "Could not reach the other PC" (pairing) or "...other device" (sync).
    /// </summary>
    public static string ReachError(string message, bool localOnly) =>
        localOnly && message.Contains("Could not reach the other", StringComparison.Ordinal)
            ? $"{message} Windows Firewall may be blocking OpenBoard. Open Windows Security, Firewall & network protection, " +
              "Allow an app through firewall, and allow OpenBoard for the network type this PC uses (Private or Public)."
            : message;

    /// <summary>"actor · outcome" for a History entry (the Mac app's wording); null when there is neither.</summary>
    public static string? HistorySource(string actor, string outcome)
    {
        var what = outcome switch
        {
            "applied" => "synced",
            "older" => "not applied: a newer edit won",
            "refused" => "refused",
            "renumbered" => "renumbered",
            _ => string.Empty,
        };
        var parts = new[] { actor, what }.Where(p => p.Length > 0).ToArray();
        return parts.Length == 0 ? null : string.Join(" · ", parts);
    }

    private static string Ago(int n, string unit) => $"{Count(n, unit)} ago";

    private static string Count(int n, string unit) => n == 1 ? $"1 {unit}" : $"{n} {unit}s";
}
