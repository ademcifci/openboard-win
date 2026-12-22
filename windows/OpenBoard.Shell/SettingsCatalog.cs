using System.Globalization;
using System.Text;

namespace OpenBoard.Shell;

/// <summary>One searchable row of the Settings dialog. The dialog tags its row element with <see cref="Key"/>.</summary>
public sealed record SettingEntry(string Key, string Title, string Section, string[] Keywords);

public static class SettingsCatalog
{
    /// <summary>The Settings pages, in the order the dialog lists them. An entry's Section is its page.</summary>
    public static IReadOnlyList<string> Pages { get; } = ["General", "Board", "Appearance", "Data", "Connections", "Shortcuts"];

    public static IReadOnlyList<SettingEntry> Entries { get; } =
    [
        new("start-with-windows", "Start with Windows", "General", ["startup", "login", "sign", "tray", "minimised", "minimized", "boot"]),
        new("launch-page", "Open on launch", "General", ["startup", "home", "last", "viewed", "project", "page"]),
        new("open-task-in", "Opening a work item", "General", ["side", "panel", "dialog", "task", "editor", "inspector"]),
        new("confirm-deletes", "Confirm before deleting", "General", ["delete", "tasks", "warning", "ask", "prompt", "safety"]),
        new("default-layout", "Default board layout", "Board", ["kanban", "list", "view", "lanes", "project", "launch"]),
        new("new-task-position", "New work item position", "Board", ["add", "top", "lane", "task", "bottom", "order", "launch"]),
        new("swimlanes", "Swimlanes", "Board", ["rows", "group", "module", "priority", "label", "board", "display", "lanes", "launch"]),
        new("board-display", "Board display", "Board", ["column", "columns", "done", "window", "card", "fields", "tab"]),
        new("appearance", "Appearance", "Appearance", ["theme", "dark", "light", "mode", "colour", "color", "system", "contrast"]),
        new("theme-tint", "Theme colors", "Appearance", ["tint", "sidebar", "window", "project", "colour", "color", "wash", "off"]),
        new("page-frame", "Page frame", "Appearance", ["inset", "border", "padding", "margin", "edge"]),
        new("sidebar", "Sidebar modules and labels", "Appearance", ["show", "hide", "navigation", "planning"]),
        new("store", "Data file", "Data", ["store", "folder", "location", "path", "explorer", "sqlite", "database"]),
        new("auto-backup", "Back up automatically", "Data", ["backup", "daily", "every", "day", "copy"]),
        new("backups", "Backups", "Data", ["backup", "now", "restore", "copy", "last", "show", "folder"]),
        new("import-export", "Import and export", "Data", ["json", "merge", "replace", "file", "menu"]),
        new("sync", "Sync", "Connections", ["devices", "pc", "pair", "peers", "network", "computers"]),
        new("connectors", "Connectors", "Connections", ["connector", "run", "schedule", "integration", "s3", "inbox", "automation", "services", "plugin"]),
        new("cli", "Command line", "Connections", ["openboard", "path", "scripts", "agents", "ai", "terminal", "mcp", "claude", "copy", "wsl"]),
        new("shortcuts", "Keyboard shortcuts", "Shortcuts",
        [
            "keys", "hotkeys", "search", "projects", "home", "tabs", "jump", "new", "task", "export", "full", "screen", "fullscreen",
            "lane", "link", "release", "save", "done", "rename", "delete", "arrows", "enter", "esc",
            .. ShellShortcuts.All.Select(s => s.Keys),
        ]),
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
