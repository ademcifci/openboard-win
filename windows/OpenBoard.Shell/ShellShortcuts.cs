namespace OpenBoard.Shell;

/// <summary>One keyboard shortcut as shown to the user. Ids reuse the palette command ids.</summary>
public sealed record ShellShortcut(string Id, string Group, string Action, string Keys);

/// <summary>The single list the menus, palette, Settings row and Ctrl+/ dialog display.
/// Bindings are still registered by hand in MainWindow; this table only supplies the text.</summary>
public static class ShellShortcuts
{
    public static IReadOnlyList<ShellShortcut> All { get; } =
    [
        new("search", "General", "Search", "Ctrl+K"),
        new("shortcuts", "General", "Keyboard shortcuts", "Ctrl+/"),
        new("settings", "General", "Settings", "Ctrl+,"),
        new("full-screen", "General", "Full screen", "F11"),
        new("sidebar", "General", "Hide or show sidebar", "Ctrl+\\"),
        new("frame", "General", "Toggle page frame", "Ctrl+Alt+F"),
        new("import", "General", "Import JSON", "Ctrl+Shift+I"),
        new("export", "General", "Export JSON", "Ctrl+Shift+E"),

        new("project-picker", "Navigation", "All projects", "Ctrl+Shift+P"),
        new("manage-projects", "Navigation", "Manage projects", "Ctrl+Alt+P"),
        new("projects", "Navigation", "Home", "Ctrl+0"),
        new("tab-overview", "Navigation", "Overview", "Ctrl+1"),
        new("tab-board", "Navigation", "Board", "Ctrl+2"),
        new("tab-modules", "Navigation", "Modules", "Ctrl+3"),
        new("tab-labels", "Navigation", "Labels", "Ctrl+4"),
        new("go-project", "Navigation", "Go to project 1 to 9", "Alt+1-9"),
        new("next-project", "Navigation", "Next project", "Ctrl+Alt+Right"),
        new("prev-project", "Navigation", "Previous project", "Ctrl+Alt+Left"),
        new("move-project", "Navigation", "Move the focused project dot or row", "Alt+Shift+Arrow keys"),

        new("new-project", "Project", "New project", "Ctrl+Alt+O"),
        new("change-icon", "Project", "Change project icon", "Ctrl+Alt+I"),
        new("rename-project", "Project", "Rename project", "Ctrl+Alt+R"),
        new("rename-focused-project", "Project", "Rename the focused project dot or row", "F2 on a project dot or row"),
        new("theme", "Project", "Edit theme", "Ctrl+Shift+T"),
        new("project-settings", "Project", "Project settings", "Ctrl+Alt+,"),
        new("new-module", "Project", "New module", "Ctrl+Alt+M"),
        new("export-project", "Project", "Export project", "Ctrl+Alt+E"),
        new("archive-project", "Project", "Archive project", "Ctrl+Alt+A"),

        new("new-task", "Work items", "New work item", "Ctrl+N"),
        new("open-task", "Work items", "Open work item", "Ctrl+O"),
        new("save-task", "Work items", "Save work item", "Ctrl+S"),
        new("task-done", "Work items", "Mark as done", "Ctrl+Enter"),
        new("task-rename", "Work items", "Rename work item", "F2"),
        new("task-add-link", "Work items", "Add link", "Ctrl+Shift+L"),
        new("task-release", "Work items", "Release from agent", "Ctrl+Alt+L"),
        new("task-next-lane", "Work items", "Move to next lane", "Ctrl+]"),
        new("task-prev-lane", "Work items", "Move to previous lane", "Ctrl+["),
        new("task-archive", "Work items", "Archive work item", "Ctrl+Shift+A"),
        new("task-delete", "Work items", "Delete work item", "Del"),

        new("next-task", "Board", "Next work item", "Ctrl+J"),
        new("prev-task", "Board", "Previous work item", "Ctrl+Shift+J"),
        new("done-lane", "Board", "Show or hide the done lane", "Ctrl+Shift+D"),
        new("board-keys", "Board", "Tab enters the board, arrows move, Enter opens, Esc goes back", "Tab, arrows, Enter, Esc"),

        new("bold", "Notes", "Bold", "Ctrl+B"),
        new("italic", "Notes", "Italic", "Ctrl+I"),
        new("notes-act", "Notes", "Tick a checklist item or open a link at the cursor", "Ctrl+Enter or Ctrl+click in notes"),
    ];

    /// <summary>The keys for a command id, or "" when it has none.</summary>
    public static string Keys(string id) => All.FirstOrDefault(s => s.Id == id)?.Keys ?? "";
}
