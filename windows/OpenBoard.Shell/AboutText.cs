using System.Globalization;

namespace OpenBoard.Shell;

/// <summary>The version and release date lines of the About dialog (pure, so it is unit-testable).</summary>
public static class AboutText
{
    /// <summary>"Version 0.17.4" from the exe's informational version; anything after a '+' (a commit hash) is dropped.</summary>
    public static string Version(string? informational) =>
        "Version " + (informational?.Split('+')[0].Trim() is { Length: > 0 } version ? version : "unknown");

    /// <summary>"Released 22 December 2026" from the yyyy-MM-dd that package.ps1 stamps; a build without it is a development build.</summary>
    public static string Released(string? isoDate, CultureInfo culture) =>
        DateOnly.TryParseExact(isoDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            ? "Released " + date.ToString("D", culture)
            : "Development build";
}
