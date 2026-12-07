using System.Text.Json;
using System.Text.Json.Serialization;

namespace OpenBoard_Win;

internal static class AppPreferences
{
    public const string LaunchHome = "home";
    public const string LaunchLastProject = "lastProject";
    public const string DoneWindowWeek = "week";
    public const string DoneWindowMonth = "month";
    public const string DoneWindowAll = "all";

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

    public static bool ShowBacklogColumn
    {
        get => LoadBlob().ShowBacklogColumn ?? true;
        set
        {
            var blob = LoadBlob();
            blob.ShowBacklogColumn = value;
            SaveBlob(blob);
            BoardDisplayChanged?.Invoke();
        }
    }

    public static string DoneWindow
    {
        get => LoadBlob().DoneWindow ?? DoneWindowMonth;
        set
        {
            var blob = LoadBlob();
            blob.DoneWindow = value;
            SaveBlob(blob);
            BoardDisplayChanged?.Invoke();
        }
    }

    public static bool ShowTaskIdOnCards
    {
        get => LoadBlob().ShowTaskIdOnCards ?? true;
        set
        {
            var blob = LoadBlob();
            blob.ShowTaskIdOnCards = value;
            SaveBlob(blob);
            BoardDisplayChanged?.Invoke();
        }
    }

    public static bool ShowPriorityOnCards
    {
        get => LoadBlob().ShowPriorityOnCards ?? true;
        set
        {
            var blob = LoadBlob();
            blob.ShowPriorityOnCards = value;
            SaveBlob(blob);
            BoardDisplayChanged?.Invoke();
        }
    }

    public static bool ShowDueDateOnCards
    {
        get => LoadBlob().ShowDueDateOnCards ?? true;
        set
        {
            var blob = LoadBlob();
            blob.ShowDueDateOnCards = value;
            SaveBlob(blob);
            BoardDisplayChanged?.Invoke();
        }
    }

    public static bool ShowLabelsOnCards
    {
        get => LoadBlob().ShowLabelsOnCards ?? true;
        set
        {
            var blob = LoadBlob();
            blob.ShowLabelsOnCards = value;
            SaveBlob(blob);
            BoardDisplayChanged?.Invoke();
        }
    }

    public static bool ShowModuleOnCards
    {
        get => LoadBlob().ShowModuleOnCards ?? false;
        set
        {
            var blob = LoadBlob();
            blob.ShowModuleOnCards = value;
            SaveBlob(blob);
            BoardDisplayChanged?.Invoke();
        }
    }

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

    public static bool BoardDisplayIsCustom() =>
        !ShowBacklogColumn
        || DoneWindow != DoneWindowMonth
        || !ShowTaskIdOnCards
        || !ShowPriorityOnCards
        || !ShowDueDateOnCards
        || !ShowLabelsOnCards
        || ShowModuleOnCards
        || CompactCardDensity;

    public static bool CompactCardDensity
    {
        get => LoadBlob().CompactCardDensity ?? false;
        set
        {
            var blob = LoadBlob();
            blob.CompactCardDensity = value;
            SaveBlob(blob);
            BoardDisplayChanged?.Invoke();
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

    /// <summary>Hide done tasks completed before this UTC millis; null shows all.</summary>
    public static long? DoneCutoffUtcMillis()
    {
        var days = DoneWindow switch
        {
            DoneWindowWeek => 7,
            DoneWindowMonth => 30,
            DoneWindowAll => (int?)null,
            _ => 30,
        };
        if (days is null)
        {
            return null;
        }

        var cutoff = DateTimeOffset.UtcNow.AddDays(-days.Value);
        return cutoff.ToUnixTimeMilliseconds();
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
        public bool? ShowBacklogColumn { get; set; }
        public string? DoneWindow { get; set; }
        public bool? ShowTaskIdOnCards { get; set; }
        public bool? ShowPriorityOnCards { get; set; }
        public bool? ShowDueDateOnCards { get; set; }
        public bool? ShowLabelsOnCards { get; set; }
        public bool? ShowModuleOnCards { get; set; }
        public bool? SidebarPinsExpanded { get; set; }
        public bool? ShowSidebarModulesAndLabels { get; set; }
        public bool? SidebarModulesExpanded { get; set; }
        public bool? SidebarLabelsExpanded { get; set; }
        public bool? CompactCardDensity { get; set; }
        public bool? ConfirmDeletes { get; set; }
        public bool? NewTasksAtTop { get; set; }
        public bool? OpenTaskInDialog { get; set; }
        public bool? AutomaticBackups { get; set; }
        public long? LastBackupUtc { get; set; }
        public string? AppAppearance { get; set; }
    }
}
