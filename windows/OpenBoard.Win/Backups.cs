using OpenBoard.Core;
using System.Security.Cryptography;
using System.Text;

namespace OpenBoard_Win;

internal static class Backups
{
    internal static string Folder(string storePath) => Path.Combine(Path.GetDirectoryName(storePath)!, "Backups");

    private static string StoreFolder(string storePath)
    {
        var normalized = Path.GetFullPath(storePath).ToUpperInvariant();
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalized)))[..16];
        return Path.Combine(Folder(storePath), hash);
    }

    private static IEnumerable<string> BackupFiles(string folder) =>
        Directory.Exists(folder)
            ? Directory.EnumerateFiles(folder, "OpenBoard *.json")
                .Where(path => DateTime.TryParseExact(
                    Path.GetFileNameWithoutExtension(path)["OpenBoard ".Length..],
                    "yyyy-MM-dd'T'HH-mm-ss-fffffff'Z'",
                    System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.None, out _))
            : [];

    internal static DateTimeOffset? LastBackup(string storePath)
    {
        var newest = BackupFiles(StoreFolder(storePath)).OrderByDescending(path => path, StringComparer.Ordinal).FirstOrDefault();
        return newest is null ? null : new DateTimeOffset(File.GetLastWriteTimeUtc(newest));
    }

    internal static string Create(string storePath)
    {
        var json = StoreClient.ExportJson(storePath);
        var folder = StoreFolder(storePath);
        Directory.CreateDirectory(folder);
        var destination = Path.Combine(folder, $"OpenBoard {DateTime.UtcNow:yyyy-MM-ddTHH-mm-ss-fffffffZ}.json");
        var temporary = destination + ".tmp";
        File.WriteAllText(temporary, json);
        File.Move(temporary, destination);
        CopyAttachments(storePath);
        AppPreferences.LastBackupUtc = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        foreach (var old in BackupFiles(folder).OrderByDescending(path => path, StringComparer.Ordinal).Skip(14))
            File.Delete(old);
        return destination;
    }

    /// <summary>Import, backing up first when it replaces everything. A failed backup means nothing is replaced.</summary>
    internal static ImportSummary Import(string storePath, string json, string mode)
    {
        if (mode == "replace")
            Create(storePath);
        return StoreClient.ImportJson(storePath, json, mode);
    }

    // The export lists attachments but not their bytes. Files never change once stored, so copy only the new ones.
    // Never pruned: upstream's prune reads Backups/*.json, not our per-store folders, and would delete files still needed.
    private static void CopyAttachments(string storePath)
    {
        var source = Path.Combine(Path.GetDirectoryName(storePath)!, "attachments");
        if (!Directory.Exists(source))
            return;
        var target = Path.Combine(Folder(storePath), "attachments");
        Directory.CreateDirectory(target);
        foreach (var file in Directory.EnumerateFiles(source))
        {
            var copy = Path.Combine(target, Path.GetFileName(file));
            if (Path.GetFileName(file).StartsWith(".tmp-", StringComparison.Ordinal) || File.Exists(copy))
                continue;
            File.Copy(file, copy + ".tmp", true);
            File.Move(copy + ".tmp", copy);
        }
    }

    internal static string? CreateIfDue(string storePath)
    {
        if (!AppPreferences.AutomaticBackups)
            return null;
        var last = LastBackup(storePath);
        if (last is not null && DateTimeOffset.UtcNow - last.Value < TimeSpan.FromDays(1))
            return null;
        return Create(storePath);
    }
}
