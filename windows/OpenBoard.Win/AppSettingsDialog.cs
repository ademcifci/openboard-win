using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using OpenBoard.Core;
using OpenBoard.Shell;
using OpenBoard_Win.Design;

namespace OpenBoard_Win;

public sealed class AppSettingsDialog : ContentDialog
{
    /// <summary>Set when the Sync button closed this dialog: the caller shows the Sync dialog, then this one again.</summary>
    public bool SyncRequested { get; private set; }

    /// <summary>Set when the Connectors button closed this dialog: the caller shows the Connectors dialog, then this one again.</summary>
    public bool ConnectorsRequested { get; private set; }

    private readonly Dictionary<string, StackPanel> _rows = [];
    private readonly Dictionary<string, TextBlock> _headings = [];
    private readonly TextBox _searchBox = new() { Header = "Search settings" };
    private readonly TextBlock _searchStatus = DialogChrome.LiveHint();
    private readonly TextBlock _noMatch = DialogChrome.Hint("No settings match");

    /// <summary>The rows by catalog key; the self-test checks they match <see cref="SettingsCatalog"/>.</summary>
    internal IReadOnlyDictionary<string, StackPanel> Rows => _rows;
    internal IReadOnlyDictionary<string, TextBlock> Headings => _headings;
    internal TextBox SearchBox => _searchBox;
    internal TextBlock SearchStatus => _searchStatus;

    public AppSettingsDialog(string storePath, string? query = null, string? highlight = null)
    {
        Title = "Settings";
        CloseButtonText = "Close";
        var frameToggle = new ToggleSwitch
        {
            Header = "Page frame",
            IsOn = AppPreferences.ShowsPageFrame,
        };
        var insetSlider = new Slider
        {
            Header = "Page inset",
            Minimum = 0,
            Maximum = 24,
            StepFrequency = 2,
            Value = AppPreferences.PageFrameInset,
            IsEnabled = frameToggle.IsOn,
        };
        frameToggle.Toggled += (_, _) => insetSlider.IsEnabled = frameToggle.IsOn == true;

        var launchBox = new ComboBox { Header = "Open on launch" };
        DialogChrome.StyleCombo(launchBox);
        launchBox.Items.Add(new ComboBoxItem { Content = "Last viewed project", Tag = AppPreferences.LaunchLastProject });
        launchBox.Items.Add(new ComboBoxItem { Content = "Home", Tag = AppPreferences.LaunchHome });
        SelectTag(launchBox, AppPreferences.LaunchPage);

        var defaultLayout = new ComboBox { Header = "Default board layout" };
        DialogChrome.StyleCombo(defaultLayout);
        defaultLayout.Items.Add(new ComboBoxItem { Content = "Board (Kanban)", Tag = "kanban" });
        defaultLayout.Items.Add(new ComboBoxItem { Content = "List", Tag = "list" });
        SelectTag(defaultLayout, AppPreferences.DefaultBoardListView ? "list" : "kanban");

        var openTaskIn = new ComboBox { Header = "Opening a work item shows" };
        DialogChrome.StyleCombo(openTaskIn);
        openTaskIn.Items.Add(new ComboBoxItem { Content = "Side panel", Tag = "panel" });
        openTaskIn.Items.Add(new ComboBoxItem { Content = "Dialog", Tag = "dialog" });
        SelectTag(openTaskIn, AppPreferences.OpenTaskInDialog ? "dialog" : "panel");

        var confirmDeletes = new ToggleSwitch
        {
            Header = "Confirm before deleting tasks",
            IsOn = AppPreferences.ConfirmDeletes,
        };
        var newTaskPosition = new ToggleSwitch
        {
            Header = "Add new work items to the top of the lane",
            IsOn = AppPreferences.NewTasksAtTop,
        };
        var swimlanes = new ToggleSwitch
        {
            Header = "Swimlanes: offer rows by module, priority or label in the Display menu",
            IsOn = AppPreferences.SwimlanesEnabled,
            Name = "SwimlanesToggle",
        };
        var sidebarPlanning = new ToggleSwitch
        {
            Header = "Show modules and labels in the sidebar",
            IsOn = AppPreferences.ShowSidebarModulesAndLabels,
            Name = "SidebarPlanningToggle",
        };
        var startWithWindows = new ToggleSwitch { Header = "Start with Windows (minimised to the tray)", IsOn = StartWithWindows.IsEnabled };
        var autoBackup = new ToggleSwitch { Header = "Back up automatically every day", IsOn = AppPreferences.AutomaticBackups };
        var backupStatus = DialogChrome.Hint("Backups are saved next to the store. The 14 newest backups per store are kept; older backups from before this update are left untouched.");
        var latestBackup = Backups.LastBackup(storePath);
        var lastBackup = DialogChrome.Hint(latestBackup is not null
            ? $"Last backup: {latestBackup.Value.ToLocalTime():g}"
            : "Last backup: Never");
        var showBackups = new Button { Content = "Show backups" };
        showBackups.Click += async (_, _) =>
        {
            try
            {
                var folder = Backups.Folder(storePath);
                Directory.CreateDirectory(folder);
                var storageFolder = await Windows.Storage.StorageFolder.GetFolderFromPathAsync(folder);
                if (!await Windows.System.Launcher.LaunchFolderAsync(storageFolder))
                    backupStatus.Text = "Could not open the backups folder.";
            }
            catch (Exception error) { backupStatus.Text = $"Could not open backups: {error.Message}"; }
        };
        var backupNow = new Button { Content = "Back up now" };
        backupNow.Click += async (_, _) =>
        {
            backupNow.IsEnabled = false;
            try
            {
                backupStatus.Text = $"Backup saved: {await Task.Run(() => Backups.Create(storePath))}";
                lastBackup.Text = $"Last backup: {Backups.LastBackup(storePath)?.ToLocalTime():g}";
            }
            catch (Exception error) { backupStatus.Text = $"Backup failed: {error.Message}"; }
            finally { backupNow.IsEnabled = true; }
        };
        var showStore = new Button { Content = "Show in Explorer" };
        showStore.Click += (_, _) => MainWindow.ShowStoreInExplorer(storePath);
        var pathStatus = DialogChrome.Hint(string.Empty);
        var addToPath = new Button { Content = "Add openboard to PATH" };
        addToPath.Click += (_, _) =>
        {
            try { pathStatus.Text = CliPath.AddToUserPath(); }
            catch (Exception error) { pathStatus.Text = $"Could not change PATH: {error.Message}"; }
        };
        var mcpStatus = DialogChrome.LiveHint();
        Button McpButton(string label, Func<string, string> command)
        {
            var button = new Button { Content = label, IsEnabled = CliPath.CliPresent };
            button.Click += (_, _) =>
            {
                var text = command(Path.Combine(CliPath.Folder, "openboard.exe"));
                var data = new Windows.ApplicationModel.DataTransfer.DataPackage();
                data.SetText(text);
                Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(data);
                mcpStatus.Text = $"Copied: {text}";
            };
            return button;
        }
        var copyMcp = McpButton("Copy MCP command", OpenBoard.Shell.McpCommand.Windows);
        var copyMcpWsl = McpButton("Copy MCP command for WSL", OpenBoard.Shell.McpCommand.Wsl);
        if (!CliPath.CliPresent) mcpStatus.Text = "openboard.exe was not found next to the app. Run windows\\build.ps1 first.";
        SyncStatus syncStatus;
        try { syncStatus = OpenBoard.Core.StoreClient.SyncStatus(storePath); }
        catch { syncStatus = new(); } // a DLL without sync, or a store that will not open: show "Off"
        var syncSummary = DialogChrome.Hint(OpenBoard.Shell.SyncText.Summary(syncStatus.Enabled, syncStatus.Peers.Count));
        var openSync = new Button { Content = "Sync settings" };
        openSync.Click += (_, _) =>
        {
            SyncRequested = true;
            Hide();
        };
        var openConnectors = new Button { Content = "Connectors" };
        openConnectors.Click += (_, _) =>
        {
            ConnectorsRequested = true;
            Hide();
        };
        var appearanceBox = WindowAppearance.BuildAppearanceCombo();
        appearanceBox.SelectionChanged += (_, _) =>
        {
            var choice = WindowAppearance.SelectedAppearance(appearanceBox);
            if (choice is null || WindowAppearance.EnvironmentOverrides)
            {
                return;
            }

            AppPreferences.AppAppearance = choice;
            WindowAppearance.ApplyFromPreferences();
        };

        var tintBox = new ComboBox { Header = "Theme colors" };
        DialogChrome.StyleCombo(tintBox);
        tintBox.Items.Add(new ComboBoxItem { Content = "Window and sidebar", Tag = "window" });
        tintBox.Items.Add(new ComboBoxItem { Content = "Sidebar only", Tag = "sidebar" });
        tintBox.Items.Add(new ComboBoxItem { Content = "Off", Tag = "off" });
        SelectTag(tintBox, AppPreferences.ThemeTint);
        tintBox.SelectionChanged += (_, _) =>
        {
            var choice = SelectedTag(tintBox);
            if (choice is null || choice == AppPreferences.ThemeTint) return;
            AppPreferences.ThemeTint = choice;
            if (App.MainWindowInstance is MainWindow main) main.ApplyProjectTheme(main.ActiveProject);
        };

        Closing += (_, _) =>
        {
            AppPreferences.ShowsPageFrame = frameToggle.IsOn == true;
            AppPreferences.PageFrameInset = insetSlider.Value;
            AppPreferences.LaunchPage = SelectedTag(launchBox) ?? AppPreferences.LaunchLastProject;
            AppPreferences.DefaultBoardListView = SelectedTag(defaultLayout) == "list";
            AppPreferences.OpenTaskInDialog = SelectedTag(openTaskIn) == "dialog";
            AppPreferences.ConfirmDeletes = confirmDeletes.IsOn == true;
            AppPreferences.NewTasksAtTop = newTaskPosition.IsOn;
            AppPreferences.AutomaticBackups = autoBackup.IsOn;
            if (startWithWindows.IsOn != StartWithWindows.IsEnabled)
            {
                try { StartWithWindows.Set(startWithWindows.IsOn); }
                catch { /* policy can block the Run key; the toggle reads the real state next time */ }
            }

            AppPreferences.ShowSidebarModulesAndLabels = sidebarPlanning.IsOn;
            if (swimlanes.IsOn != AppPreferences.SwimlanesEnabled) AppPreferences.SwimlanesEnabled = swimlanes.IsOn;
            var appearance = WindowAppearance.SelectedAppearance(appearanceBox);
            if (appearance is not null && !WindowAppearance.EnvironmentOverrides)
            {
                AppPreferences.AppAppearance = appearance;
            }

            WindowAppearance.ApplyFromPreferences(App.MainWindowInstance as MainWindow);
            if (App.MainWindowInstance is MainWindow shell)
            {
                shell.SyncPageFrameMenuLabel();
                shell.RefreshSidebarSettings();
            }
        };

        // One wrapper per searchable row, tagged with its catalog key; a heading hides when none of its rows show.
        StackPanel Row(string key, params UIElement[] children)
        {
            var row = new StackPanel { Spacing = 12, Tag = key };
            foreach (var child in children) row.Children.Add(child);
            _rows.Add(key, row);
            return row;
        }

        TextBlock Heading(string name) => _headings[name] = DialogChrome.Section(name);

        var body = new StackPanel
        {
            Spacing = 12,
            Children =
            {
                _noMatch,
                Heading("Data"),
                Row("store", DialogChrome.Mono(storePath), showStore),
                Row("auto-backup", DialogChrome.EnsureLabeled(autoBackup)),
                Row("backups", backupNow, showBackups, lastBackup, backupStatus),
                Row("import-export", DialogChrome.Hint("Import supports merge or replace (File menu). Export is the full store JSON.")),
                Heading("Command line"),
                Row("cli", DialogChrome.Hint("openboard lets scripts and AI agents read and change your tasks."), addToPath, pathStatus, copyMcp, copyMcpWsl, mcpStatus),
                Heading("Sync"),
                Row("sync", syncSummary, openSync),
                Heading("Connectors"),
                Row("connectors", DialogChrome.Hint("Connectors keep OpenBoard in step with the services you use."), openConnectors),
                Heading("Launch"),
                Row("start-with-windows", DialogChrome.EnsureLabeled(startWithWindows)),
                Row("launch-page", DialogChrome.EnsureLabeled(launchBox)),
                Row("default-layout",
    DialogChrome.EnsureLabeled(defaultLayout),
    DialogChrome.Hint("Projects use this until you switch one to Kanban or List on its Board tab.")),
                Row("new-task-position", DialogChrome.EnsureLabeled(newTaskPosition)),
                Row("open-task-in", DialogChrome.EnsureLabeled(openTaskIn)),
                Row("swimlanes",
                    DialogChrome.EnsureLabeled(swimlanes),
                    DialogChrome.Hint("Off by default. When on, Board → Display → Swimlanes splits the Kanban board into rows, per project.")),
                Heading("Appearance"),
                Row("appearance",
                    DialogChrome.EnsureLabeled(appearanceBox),
                    WindowAppearance.EnvironmentOverrides
                        ? DialogChrome.Hint("OPENBOARD_APP_THEME overrides window appearance for this session.")
                        : DialogChrome.Hint("Each project's colors are set in Edit theme. High Contrast turns them off.")),
                Row("theme-tint", DialogChrome.EnsureLabeled(tintBox)),
                Row("page-frame", DialogChrome.EnsureLabeled(frameToggle), DialogChrome.EnsureLabeled(insetSlider)),
                Heading("Sidebar"),
                Row("sidebar",
                    DialogChrome.EnsureLabeled(sidebarPlanning),
                    DialogChrome.Hint("Modules and labels remain available from their project pages.")),
                Heading("Safety"),
                Row("confirm-deletes", DialogChrome.EnsureLabeled(confirmDeletes)),
                Heading("Shortcuts"),
                Row("shortcuts",
                    DialogChrome.Mono(string.Join("\n\n", ShellShortcuts.All.GroupBy(s => s.Group).Select(g =>
                        g.Key + "\n" + string.Join("\n", g.Select(s => $"{s.Keys}  {s.Action}"))))),
                    DialogChrome.Hint("Ctrl+/ shows this list anywhere.")),
                Row("board-display", DialogChrome.Hint("Board display (backlog column, done window, card fields) lives on the Board tab → Display.")),
            },
        };
        _noMatch.Visibility = Visibility.Collapsed;

        // The search box stays above the scrolling list. Its visible label is the automation name (EnsureLabeled).
        _searchBox.TextChanged += (_, _) => ApplySearch();
        _searchBox.KeyDown += (_, e) =>
        {
            if (e.Key == Windows.System.VirtualKey.Escape && ClearSearch()) e.Handled = true; // empty box: Esc closes the dialog as before
        };
        var search = DialogChrome.EnsureLabeled(_searchBox);
        _searchBox.TabIndex = 0; // ContentDialog's initial-focus pass picks the first tab stop; otherwise it lands on the chrome's Close button
        Opened += (_, _) => _searchBox.Focus(FocusState.Programmatic); // as NewTaskDialog does
        if (!string.IsNullOrEmpty(query))
        {
            _searchBox.Text = query;
            ApplySearch(); // TextChanged does not fire before the dialog is loaded
        }

        if (highlight is not null && _rows.TryGetValue(highlight, out var picked))
        {
            // The pick from the palette: outline it and scroll to it; focus stays in the search box.
            Opened += (_, _) =>
            {
                picked.BorderBrush = Application.Current.Resources.TryGetValue("AccentFillColorDefaultBrush", out var accent) ? (Brush)accent : new SolidColorBrush(Windows.UI.Color.FromArgb(255, 44, 71, 196));
                picked.BorderThickness = new Thickness(2);
                picked.Padding = new Thickness(8);
                picked.CornerRadius = new CornerRadius(6);
                DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => picked.StartBringIntoView());
            };
        }

        // The search box and status take about 70 px, so the list gets that much less: the dialog keeps its height at 800 x 600.
        Content = new StackPanel { Spacing = 8, Children = { search, _searchStatus, DialogChrome.Scroll(body, 410) } };
    }

    /// <summary>Clears the search box; false when it was already empty.</summary>
    internal bool ClearSearch()
    {
        if (_searchBox.Text.Length == 0) return false;
        _searchBox.Text = string.Empty;
        return true;
    }

    private void ApplySearch()
    {
        var query = _searchBox.Text.Trim();
        var matches = SettingsCatalog.Search(query).ToHashSet();
        foreach (var (key, row) in _rows) row.Visibility = matches.Contains(key) ? Visibility.Visible : Visibility.Collapsed;
        foreach (var (name, heading) in _headings)
        {
            heading.Visibility = SettingsCatalog.Entries.Any(entry => entry.Section == name && matches.Contains(entry.Key))
                ? Visibility.Visible : Visibility.Collapsed;
        }

        _noMatch.Visibility = matches.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        _searchStatus.Text = query.Length == 0 ? string.Empty
            : matches.Count == 0 ? "No settings match"
            : matches.Count == 1 ? "1 setting found" : $"{matches.Count} settings found";
    }

    private static void SelectTag(ComboBox box, string tag)
    {
        foreach (var item in box.Items)
        {
            if (item is ComboBoxItem combo && (combo.Tag as string) == tag)
            {
                box.SelectedItem = combo;
                return;
            }
        }
    }

    private static string? SelectedTag(ComboBox box) =>
        (box.SelectedItem as ComboBoxItem)?.Tag as string;
}
