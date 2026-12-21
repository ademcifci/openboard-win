using System.Text.Json;
using System.Text.Json.Serialization;
using OpenBoard.Shell;

namespace OpenBoard_Win;

internal static class AppPreferences
{
    public const string LaunchHome = "home";
    public const string LaunchLastProject = "lastProject";

    public const string AppearanceSystem = WindowAppearance.System;
    public const string AppearanceLight = WindowAppearance.Light;
    public const string AppearanceDark = WindowAppearance.Dark;

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public static event Action? BoardDisplayChanged;

    private static string PreferencesPath =>
        Path.Combine(
            Environment.GetEnvironmentVariable("OPENBOARD_PREFERENCES_DIR")
                ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "OpenBoard",
            "preferences.json");

    private static PreferenceBlob LoadBlob()
    {
        try
        {
            var path = PreferencesPath;
            if (!File.Exists(path))
            {
                return new PreferenceBlob();
            }

            var json = File.ReadAllText(path);
            return JsonSerializer.Deserialize<PreferenceBlob>(json, JsonOptions) ?? new PreferenceBlob();
        }
        catch
        {
            return new PreferenceBlob();
        }
    }

    private static void SaveBlob(PreferenceBlob blob)
    {
        try
        {
            var path = PreferencesPath;
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            File.WriteAllText(path, JsonSerializer.Serialize(blob, JsonOptions));
        }
        catch
        {
            // Best-effort; defaults apply next launch.
        }
    }

    /// <summary>"window", "sidebar" (default) or "off": where a project's colors tint the chrome.</summary>
    public static string ThemeTint
    {
        get => LoadBlob().ThemeTint is "window" or "off" ? LoadBlob().ThemeTint! : "sidebar";
        set
        {
            var blob = LoadBlob();
            blob.ThemeTint = value;
            SaveBlob(blob);
        }
    }

    public static string AppAppearance
    {
        get => LoadBlob().AppAppearance ?? AppearanceSystem;
        set
        {
            var blob = LoadBlob();
            blob.AppAppearance = value;
            SaveBlob(blob);
        }
    }

    public static bool ShowsPageFrame
    {
        get => LoadBlob().PageFrame ?? true;
        set
        {
            var blob = LoadBlob();
            blob.PageFrame = value;
            SaveBlob(blob);
        }
    }

    public static double SidebarWidth
    {
        get => Math.Clamp(LoadBlob().SidebarWidth ?? 248, 210, 320);
        set { var blob = LoadBlob(); blob.SidebarWidth = Math.Clamp(value, 210, 320); SaveBlob(blob); }
    }

    public static double InspectorWidth
    {
        get => Math.Clamp(LoadBlob().InspectorWidth ?? 360, 280, 720);
        set { var blob = LoadBlob(); blob.InspectorWidth = Math.Clamp(value, 280, 720); SaveBlob(blob); }
    }

    internal readonly record struct WindowPlacement(int X, int Y, int Width, int Height, bool Maximized);

    public static WindowPlacement? SavedWindowPlacement
    {
        get
        {
            var blob = LoadBlob();
            return blob.WindowX is int x && blob.WindowY is int y && blob.WindowWidth is int width && blob.WindowHeight is int height
                ? new WindowPlacement(x, y, width, height, blob.WindowMaximized ?? false) : null;
        }
        set
        {
            var blob = LoadBlob();
            blob.WindowX = value?.X; blob.WindowY = value?.Y;
            blob.WindowWidth = value?.Width; blob.WindowHeight = value?.Height;
            blob.WindowMaximized = value?.Maximized;
            SaveBlob(blob);
        }
    }

    public static double PageFrameInset
    {
        get => Math.Clamp(LoadBlob().PageFrameInset ?? 12, 0, 32);
        set
        {
            var blob = LoadBlob();
            blob.PageFrameInset = (int)Math.Clamp(value, 0, 32);
            SaveBlob(blob);
        }
    }

    public static string LaunchPage
    {
        get => LoadBlob().LaunchPage ?? LaunchLastProject;
        set
        {
            var blob = LoadBlob();
            blob.LaunchPage = value;
            SaveBlob(blob);
        }
    }

    public static string? LastProjectId
    {
        get => LoadBlob().LastProjectId;
        set
        {
            var blob = LoadBlob();
            blob.LastProjectId = string.IsNullOrEmpty(value) ? null : value;
            SaveBlob(blob);
        }
    }

    public static bool NotesPreviewWhileEditing
    {
        get => LoadBlob().NotesPreviewWhileEditing ?? false;
        set
        {
            var blob = LoadBlob();
            blob.NotesPreviewWhileEditing = value;
            SaveBlob(blob);
        }
    }

    public static bool DefaultBoardListView
    {
        get => LoadBlob().DefaultBoardListView ?? false;
        set
        {
            var blob = LoadBlob();
            blob.DefaultBoardListView = value;
            SaveBlob(blob);
        }
    }

    /// <summary>
    /// One project's board display. A project nobody has changed reads the old global values, which stay in the file
    /// as the default for every project; the first change copies them into the project's own entry.
    /// </summary>
    public static BoardDisplay Board(string projectId)
    {
        var blob = LoadBlob();
        return blob.Boards is not null && blob.Boards.TryGetValue(projectId, out var own) ? own : GlobalBoard(blob);
    }

    public static void UpdateBoard(string projectId, Func<BoardDisplay, BoardDisplay> change)
    {
        var blob = LoadBlob();
        var boards = blob.Boards ??= [];
        boards[projectId] = change(boards.TryGetValue(projectId, out var own) ? own : GlobalBoard(blob));
        SaveBlob(blob);
        BoardDisplayChanged?.Invoke();
    }

    /// <summary>Filters remembered for a project on this PC (not synced).</summary>
    public static BoardFilterState? Filters(string projectId) =>
        LoadBlob().Filters is { } all && all.TryGetValue(projectId, out var state) ? state : null;

    public static void SaveFilters(string projectId, BoardFilterState? state)
    {
        var blob = LoadBlob();
        var all = blob.Filters ??= [];
        if (state is null) { if (!all.Remove(projectId)) return; }
        else all[projectId] = state;
        SaveBlob(blob);
    }

    private static BoardDisplay GlobalBoard(PreferenceBlob blob) => new()
    {
        ShowBacklog = blob.ShowBacklogColumn ?? true,
        DoneWindow = blob.DoneWindow ?? BoardDisplay.DoneMonth,
        ShowTaskId = blob.ShowTaskIdOnCards ?? true,
        ShowPriority = blob.ShowPriorityOnCards ?? true,
        ShowDueDate = blob.ShowDueDateOnCards ?? true,
        ShowLabels = blob.ShowLabelsOnCards ?? true,
        ShowModule = blob.ShowModuleOnCards ?? false,
        Compact = blob.CompactCardDensity ?? false,
    };

    public static bool SidebarPinsExpanded
    {
        get => LoadBlob().SidebarPinsExpanded ?? true;
        set
        {
            var blob = LoadBlob();
            blob.SidebarPinsExpanded = value;
            SaveBlob(blob);
        }
    }

    /// <summary>Swimlanes are off until Settings turns them on; then each project's Display menu picks the grouping.</summary>
    public static bool SwimlanesEnabled
    {
        get => LoadBlob().SwimlanesEnabled ?? false;
        set
        {
            var blob = LoadBlob();
            blob.SwimlanesEnabled = value;
            SaveBlob(blob);
            BoardDisplayChanged?.Invoke();
        }
    }

    public static bool ShowSidebarModulesAndLabels
    {
        get => LoadBlob().ShowSidebarModulesAndLabels ?? true;
        set { var blob = LoadBlob(); blob.ShowSidebarModulesAndLabels = value; SaveBlob(blob); }
    }

    public static bool SidebarModulesExpanded
    {
        get => LoadBlob().SidebarModulesExpanded ?? true;
        set
        {
            var blob = LoadBlob();
            blob.SidebarModulesExpanded = value;
            SaveBlob(blob);
        }
    }

    public static bool SidebarLabelsExpanded
    {
        get => LoadBlob().SidebarLabelsExpanded ?? true;
        set
        {
            var blob = LoadBlob();
            blob.SidebarLabelsExpanded = value;
            SaveBlob(blob);
        }
    }

    public static bool ConfirmDeletes
    {
        get => LoadBlob().ConfirmDeletes ?? true;
        set
        {
            var blob = LoadBlob();
            blob.ConfirmDeletes = value;
            SaveBlob(blob);
        }
    }

    public static bool NewTasksAtTop
    {
        get => LoadBlob().NewTasksAtTop ?? false;
        set { var blob = LoadBlob(); blob.NewTasksAtTop = value; SaveBlob(blob); }
    }

    /// <summary>True: opening a work item shows the dialog; false: the side panel.</summary>
    public static bool OpenTaskInDialog
    {
        get => LoadBlob().OpenTaskInDialog ?? false;
        set { var blob = LoadBlob(); blob.OpenTaskInDialog = value; SaveBlob(blob); }
    }

    public static bool AutomaticBackups
    {
        get => LoadBlob().AutomaticBackups ?? true;
        set { var blob = LoadBlob(); blob.AutomaticBackups = value; SaveBlob(blob); }
    }

    public static long LastBackupUtc
    {
        get => LoadBlob().LastBackupUtc ?? 0;
        set { var blob = LoadBlob(); blob.LastBackupUtc = value; SaveBlob(blob); }
    }

    private sealed class PreferenceBlob
    {
        public bool? PageFrame { get; set; }
        public double? SidebarWidth { get; set; }
        public double? InspectorWidth { get; set; }
        public int? WindowX { get; set; }
        public int? WindowY { get; set; }
        public int? WindowWidth { get; set; }
        public int? WindowHeight { get; set; }
        public bool? WindowMaximized { get; set; }
        public int? PageFrameInset { get; set; }
        public string? LaunchPage { get; set; }
        public string? LastProjectId { get; set; }
        public bool? DefaultBoardListView { get; set; }
        public bool? NotesPreviewWhileEditing { get; set; }
        public bool? ShowBacklogColumn { get; set; }
        public string? DoneWindow { get; set; }
        public bool? ShowTaskIdOnCards { get; set; }
        public bool? ShowPriorityOnCards { get; set; }
        public bool? ShowDueDateOnCards { get; set; }
        public bool? ShowLabelsOnCards { get; set; }
        public bool? ShowModuleOnCards { get; set; }
        public bool? SidebarPinsExpanded { get; set; }
        public bool? ShowSidebarModulesAndLabels { get; set; }
        public bool? SwimlanesEnabled { get; set; }
        public bool? SidebarModulesExpanded { get; set; }
        public bool? SidebarLabelsExpanded { get; set; }
        public bool? CompactCardDensity { get; set; }
        public Dictionary<string, BoardDisplay>? Boards { get; set; }
        public Dictionary<string, BoardFilterState>? Filters { get; set; }
        public bool? ConfirmDeletes { get; set; }
        public bool? NewTasksAtTop { get; set; }
        public bool? OpenTaskInDialog { get; set; }
        public bool? AutomaticBackups { get; set; }
        public long? LastBackupUtc { get; set; }
        public string? AppAppearance { get; set; }
        public string? ThemeTint { get; set; }
    }
}
