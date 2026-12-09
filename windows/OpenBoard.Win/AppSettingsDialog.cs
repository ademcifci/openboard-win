using Microsoft.UI.Xaml.Controls;
using OpenBoard.Core;
using OpenBoard_Win.Design;

namespace OpenBoard_Win;

public sealed class AppSettingsDialog : ContentDialog
{
    /// <summary>Set when the Sync button closed this dialog: the caller shows the Sync dialog, then this one again.</summary>
    public bool SyncRequested { get; private set; }

    public AppSettingsDialog(string storePath)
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

        var body = new StackPanel
        {
            Spacing = 12,
            Children =
            {
                DialogChrome.Section("Data"),
                DialogChrome.Mono(storePath),
                showStore,
                DialogChrome.EnsureLabeled(autoBackup),
                backupNow,
                showBackups,
                lastBackup,
                backupStatus,
                DialogChrome.Hint("Import supports merge or replace (File menu). Export is the full store JSON."),
                DialogChrome.Section("Command line"),
                DialogChrome.Hint("openboard lets scripts and AI agents read and change your tasks."),
                addToPath,
                pathStatus,
                DialogChrome.Section("Sync"),
                syncSummary,
                openSync,
                DialogChrome.Section("Launch"),
                DialogChrome.EnsureLabeled(startWithWindows),
                DialogChrome.EnsureLabeled(launchBox),
                DialogChrome.EnsureLabeled(defaultLayout),
                DialogChrome.EnsureLabeled(newTaskPosition),
                DialogChrome.EnsureLabeled(openTaskIn),
                DialogChrome.Section("Appearance"),
                DialogChrome.EnsureLabeled(appearanceBox),
                WindowAppearance.EnvironmentOverrides
                    ? DialogChrome.Hint("OPENBOARD_APP_THEME overrides window appearance for this session.")
                    : DialogChrome.Hint("Sidebar colors stay per project (Theme on the board)."),
                DialogChrome.EnsureLabeled(frameToggle),
                DialogChrome.EnsureLabeled(insetSlider),
                DialogChrome.Section("Sidebar"),
                DialogChrome.EnsureLabeled(sidebarPlanning),
                DialogChrome.Hint("Modules and labels remain available from their project pages."),
                DialogChrome.Section("Safety"),
                DialogChrome.EnsureLabeled(confirmDeletes),
                DialogChrome.Section("Shortcuts"),
                DialogChrome.Mono(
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
                    "Board: Tab to enter · arrows move · Enter opens · Esc goes back"),
                DialogChrome.Hint("Board display (backlog column, done window, card fields) lives on the Board tab → Display."),
            },
        };

        Content = DialogChrome.Scroll(body);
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
