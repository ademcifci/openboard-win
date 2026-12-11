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

    /// <param name="focusKey">A <see cref="SettingsCatalog"/> key: that row is scrolled into view and its first control focused when the dialog opens.</param>
    public AppSettingsDialog(string storePath, string? focusKey = null)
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
                Row("cli", DialogChrome.Hint("openboard lets scripts and AI agents read and change your tasks."), addToPath, pathStatus),
                Heading("Sync"),
                Row("sync", syncSummary, openSync),
                Heading("Launch"),
                Row("start-with-windows", DialogChrome.EnsureLabeled(startWithWindows)),
                Row("launch-page", DialogChrome.EnsureLabeled(launchBox)),
                Row("default-layout", DialogChrome.EnsureLabeled(defaultLayout)),
                Row("new-task-position", DialogChrome.EnsureLabeled(newTaskPosition)),
                Row("open-task-in", DialogChrome.EnsureLabeled(openTaskIn)),
                Heading("Appearance"),
                Row("appearance",
                    DialogChrome.EnsureLabeled(appearanceBox),
                    WindowAppearance.EnvironmentOverrides
                        ? DialogChrome.Hint("OPENBOARD_APP_THEME overrides window appearance for this session.")
                        : DialogChrome.Hint("Sidebar colors stay per project (Theme on the board).")),
                Row("page-frame", DialogChrome.EnsureLabeled(frameToggle), DialogChrome.EnsureLabeled(insetSlider)),
                Heading("Sidebar"),
                Row("sidebar",
                    DialogChrome.EnsureLabeled(sidebarPlanning),
                    DialogChrome.Hint("Modules and labels remain available from their project pages.")),
                Heading("Safety"),
                Row("confirm-deletes", DialogChrome.EnsureLabeled(confirmDeletes)),
                Heading("Shortcuts"),
                Row("shortcuts", DialogChrome.Mono(
                    "Ctrl+K  Search · Ctrl+Shift+P  Projects · Ctrl+0  Home\n" +
                    "Ctrl+1–4  Tabs · Alt+1–9  Jump to project\n" +
                    "Ctrl+N  New task · Ctrl+Alt+O  New project\n" +
                    "Ctrl+Shift+I/E  Import / Export · F11  Full screen\n" +
                    "Ctrl+Alt+←/→  Previous / next project\n" +
                    "Ctrl+Alt+F  Toggle page frame · Ctrl+\\  Sidebar\n" +
                    "Ctrl+J / Ctrl+Shift+J  Next / previous task on board\n" +
                    "Ctrl+[ / Ctrl+]  Move task to previous / next lane\n" +
                    "Ctrl+Shift+L  Add link to task\n" +
                    "Ctrl+S  Save task · Ctrl+Enter  Mark done · Ctrl+O  Open task editor\n" +
                    "F2  Rename task · Delete  Delete task · Ctrl+,  Settings\n" +
                    "Board: Tab to enter · arrows move · Enter opens · Esc goes back")),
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
        // Search box is focused synchronously (as NewTaskDialog does) so it beats the chrome's Close button and the user's first key; the row focus is deferred to Low so it lands after ShellDialogs re-wraps the content.
        _searchBox.TabIndex = 0; // lowest TabIndex makes it the first focusable element, ahead of the chrome's Close button, whatever focus pass runs later
        // Race: after Opened, ContentDialog runs its own initial-focus pass, before or after our Low-priority work. It either re-focuses the
        // search box (selecting the user's first typed character) or pulls focus off the palette's target row. For about 1 s, or until the
        // user's first key or pointer press, programmatic focus moves away from the intended element are redirected to it.
        UIElement intended = _searchBox;
        var opening = false;
        Microsoft.UI.Dispatching.DispatcherQueueTimer? timer = null;
        void EndOpening()
        {
            if (!opening) return;
            opening = false;
            GettingFocus -= OnGettingFocus;
            PreviewKeyDown -= OnKey;
            RemoveHandler(PointerPressedEvent, (Microsoft.UI.Xaml.Input.PointerEventHandler)OnPointer);
            timer?.Stop();
        }
        // Observe only (never set Handled): the key or press still goes where focus is.
        void OnKey(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e) => EndOpening();
        void OnPointer(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e) => EndOpening();
        void OnGettingFocus(UIElement sender, Microsoft.UI.Xaml.Input.GettingFocusEventArgs args)
        {
            if (args.NewFocusedElement == intended)
            {
                if (args.OldFocusedElement == intended) args.TryCancel(); // re-focusing the same element selects typed text
                return;
            }

            if (args.InputDevice != Microsoft.UI.Xaml.Input.FocusInputDeviceKind.None) return; // user-driven: Tab, pointer
            if (!args.TrySetNewFocusedElement(intended)) args.TryCancel();
        }
        Opened += (_, _) =>
        {
            opening = true;
            GettingFocus += OnGettingFocus;
            PreviewKeyDown += OnKey;
            AddHandler(PointerPressedEvent, (Microsoft.UI.Xaml.Input.PointerEventHandler)OnPointer, true);
            timer = DispatcherQueue.CreateTimer();
            timer.Interval = TimeSpan.FromSeconds(1);
            timer.IsRepeating = false;
            timer.Tick += (_, _) => EndOpening();
            timer.Start();
            _searchBox.Focus(FocusState.Programmatic);
            if (focusKey is null) return;
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                if (!_rows.TryGetValue(focusKey, out var row)) return;
                row.StartBringIntoView();
                if (FirstControl(row) is not { } target) return;
                intended = target;
                target.Focus(FocusState.Programmatic);
            });
        };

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

    private static Control? FirstControl(DependencyObject node)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
        {
            var child = VisualTreeHelper.GetChild(node, i);
            if (child is Control { IsTabStop: true, IsEnabled: true } control && child is Button or ToggleSwitch or ComboBox or Slider) return control;
            if (FirstControl(child) is { } found) return found;
        }

        return null;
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
