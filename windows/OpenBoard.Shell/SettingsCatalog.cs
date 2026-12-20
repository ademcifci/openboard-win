using System.Globalization;
using System.Text;

namespace OpenBoard.Shell;

/// <summary>One searchable row of the Settings dialog. The dialog tags its row element with <see cref="Key"/>.</summary>
public sealed record SettingEntry(string Key, string Title, string Section, string[] Keywords);

public static class SettingsCatalog
{
    public static IReadOnlyList<SettingEntry> Entries { get; } =
    [
        new("store", "Data file", "Data", ["store", "folder", "location", "path", "explorer", "sqlite", "database"]),
        new("auto-backup", "Back up automatically", "Data", ["backup", "daily", "every", "day", "copy"]),
        new("backups", "Backups", "Data", ["backup", "now", "restore", "copy", "last", "show", "folder"]),
        new("import-export", "Import and export", "Data", ["json", "merge", "replace", "file", "menu"]),
        new("cli", "Command line", "Command line", ["openboard", "path", "scripts", "agents", "ai", "terminal", "mcp"]),
        new("connectors", "Connectors", "Connectors", ["connector", "run", "schedule", "integration", "s3", "inbox", "automation", "services", "plugin"]),
        new("sync", "Sync", "Sync", ["devices", "pc", "pair", "peers", "network", "computers"]),
        new("start-with-windows", "Start with Windows", "Launch", ["startup", "login", "sign", "tray", "minimised", "minimized", "boot"]),
        new("launch-page", "Open on launch", "Launch", ["startup", "home", "last", "viewed", "project", "page"]),
        new("default-layout", "Default board layout", "Launch", ["kanban", "list", "view", "lanes"]),
        new("new-task-position", "New work item position", "Launch", ["add", "top", "lane", "task", "bottom", "order"]),
        new("open-task-in", "Opening a work item", "Launch", ["side", "panel", "dialog", "task", "editor", "inspector"]),
        new("appearance", "Appearance", "Appearance", ["theme", "dark", "light", "mode", "colour", "color", "system", "contrast"]),
        new("page-frame", "Page frame", "Appearance", ["inset", "border", "padding", "margin", "edge"]),
        new("swimlanes", "Swimlanes", "Launch", ["rows", "group", "module", "priority", "label", "board", "display", "lanes"]),
        new("sidebar", "Sidebar modules and labels", "Sidebar", ["show", "hide", "navigation", "planning"]),
        new("confirm-deletes", "Confirm before deleting", "Safety", ["delete", "tasks", "warning", "ask", "prompt"]),
        new("shortcuts", "Keyboard shortcuts", "Shortcuts",
        [
            "keys", "hotkeys", "ctrl+k", "search", "ctrl+shift+p", "projects", "ctrl+0", "home", "ctrl+1", "tabs", "alt+1", "jump",
            "ctrl+n", "new", "task", "ctrl+alt+o", "ctrl+shift+i", "ctrl+shift+e", "export", "f11", "full", "screen", "fullscreen",
            "ctrl+alt+f", "ctrl+\\", "ctrl+j", "ctrl+shift+j", "ctrl+[", "ctrl+]", "lane", "ctrl+shift+l", "link", "ctrl+alt+l", "release", "ctrl+s", "save",
            "ctrl+enter", "done", "ctrl+o", "f2", "rename", "delete", "ctrl+,", "arrows", "enter", "esc",
        ]),
        new("board-display", "Board display", "Shortcuts", ["column", "columns", "done", "window", "card", "fields", "tab"]),
    ];

    /// <summary>Keys of the entries that match, in catalog order. Every query word must be a prefix of a word of the
    /// entry's title, section or keywords; case and accents are ignored. An empty query returns every key.</summary>
    public static IReadOnlyList<string> Search(string query)
    {
        var wanted = Words(query);
        return Entries
            .Where(entry =>
            {
                var words = Words($"{entry.Title} {entry.Section} {string.Join(' ', entry.Keywords)}");
                return wanted.All(word => words.Any(candidate => candidate.StartsWith(word, StringComparison.Ordinal)));
            })
            .Select(entry => entry.Key)
            .ToList();
    }

    private static string[] Words(string text)
    {
        var decomposed = text.Normalize(NormalizationForm.FormD);
        var plain = new StringBuilder(decomposed.Length);
        foreach (var c in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) plain.Append(c);
        }

        return plain.ToString().ToLowerInvariant()
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }
}
