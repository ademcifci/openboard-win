using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using OpenBoard.Core;
using OpenBoard.Shell;
using OpenBoard_Win.Design;
using Windows.System;
using Windows.UI;

namespace OpenBoard_Win;

public sealed partial class MainWindow
{
    private async void OnCreateProjectClick(object sender, RoutedEventArgs e) => await CreateProjectAsync();

    private async void OnNewProjectKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            await CreateProjectAsync();
            e.Handled = true;
        }
    }

    private async void OnGlobalNewTaskRequested() => await ShowNewTaskDialogAsync();

    public async Task ShowTaskEditorAsync()
    {
        if (ShellNav.ActiveProject is null || string.IsNullOrEmpty(_storePath) || Session.SelectedTask is not { } task
            || !CanLeaveDirtyInspector())
        {
            return;
        }

        try
        {
            var board = Session.Board ?? await Task.Run(() =>
                StoreClient.LoadBoard(_storePath, ShellNav.ActiveProject.Id));
            var context = await Task.Run(() =>
                StoreClient.LoadProjectContext(_storePath, ShellNav.ActiveProject.Id));
            var taskId = task.Id;
            Session.SelectTask(null);
            var dialog = new NewTaskDialog(_storePath, ShellNav.ActiveProject.Id, board, context, task)
            {
                XamlRoot = Content.XamlRoot,
            };
            await ShellDialogs.ShowAsync(dialog);
            if (dialog.SavedTask is not { } saved)
            {
                var restore = board.Tasks.FirstOrDefault(t => t.Id == taskId);
                if (restore is not null)
                {
                    Session.SelectTask(restore);
                }

                return;
            }

            var snapshot = await Task.Run(() => StoreClient.LoadBoard(_storePath, ShellNav.ActiveProject.Id));
            Session.SetBoard(snapshot);
            var updated = snapshot.Tasks.FirstOrDefault(t => t.Id == saved.Id) ?? saved;
            Session.SelectTask(updated);
        }
        catch
        {
            // Best-effort.
        }
    }

    public async Task ShowNewTaskDialogAsync()
    {
        if (ShellNav.ActiveProject is null || string.IsNullOrEmpty(_storePath))
        {
            return;
        }

        if (ShellNav.ActiveTab != ProjectPageTab.Board)
        {
            SwitchTab(ProjectPageTab.Board);
        }

        try
        {
            var board = await Task.Run(() => StoreClient.LoadBoard(_storePath, ShellNav.ActiveProject.Id));
            if (board.Lanes.Count == 0)
            {
                return;
            }

            var context = await Task.Run(() =>
                StoreClient.LoadProjectContext(_storePath, ShellNav.ActiveProject.Id));
            NewTaskDialog dialog;
            do
            {
                dialog = new NewTaskDialog(_storePath, ShellNav.ActiveProject.Id, board, context, defaults: Session.Filters.NewItem())
                {
                    XamlRoot = Content.XamlRoot,
                };
                await ShellDialogs.ShowAsync(dialog);
                if (dialog.SavedTask is null)
                {
                    return;
                }

                board = await Task.Run(() => StoreClient.LoadBoard(_storePath, ShellNav.ActiveProject.Id));
                ActiveBoardPage?.ExpectBoardFocus(BoardFocus.Show, dialog.SavedTask.Id);
                Session.SetBoard(board);
            }
            while (dialog.CreateMore);

            Session.SelectTask(board.Tasks.FirstOrDefault(t => t.Id == dialog.SavedTask.Id) ?? dialog.SavedTask);
        }
        catch (Exception error)
        {
            try
            {
                var log = global::System.IO.Path.Combine(global::System.IO.Path.GetTempPath(), "OpenBoard-win-crash.log");
                global::System.IO.File.AppendAllText(log, $"{DateTimeOffset.Now:u} ShowNewTaskDialog: {error}\n\n");
            }
            catch
            {
                // Best-effort only.
            }
            ShowShellError("Could not create work item", error.Message);
        }
    }

    private string _suggestedKey = string.Empty;

    private void OnNewProjectNameChanged(object sender, TextChangedEventArgs e) => _ = RefreshKeySuggestionAsync();

    private void OnNewProjectKeyChanged(object sender, TextChangedEventArgs e) => UpdateKeyHint();

    /// <summary>Asks the core for the key the name would get; a newer name makes an older answer stale.</summary>
    private async Task RefreshKeySuggestionAsync()
    {
        var name = NewProjectBox.Text.Trim();
        var suggestion = string.Empty;
        if (name.Length > 0)
        {
            try
            {
                EnsureStorePath();
                suggestion = await Task.Run(() => StoreClient.SuggestProjectKey(_storePath, name));
            }
            catch { }
        }

        if (NewProjectBox.Text.Trim() != name) return;
        _suggestedKey = suggestion;
        NewProjectKeyBox.PlaceholderText = suggestion.Length > 0 ? suggestion : "Key";
        UpdateKeyHint();
    }

    private void UpdateKeyHint()
    {
        var key = NewProjectKeyBox.Text.Trim().Length > 0 ? NewProjectKeyBox.Text.Trim().ToUpperInvariant() : _suggestedKey;
        var hint = key.Length > 0 && NewProjectBox.Text.Trim().Length > 0 ? $"Tasks show as {key}-1" : string.Empty;
        NewProjectKeyHint.Text = hint;
        NewProjectKeyHint.Visibility = hint.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        AutomationProperties.SetHelpText(NewProjectBox, hint);
        AutomationProperties.SetHelpText(NewProjectKeyBox, hint);
    }

    private async Task CreateProjectAsync()
    {
        var name = NewProjectBox.Text.Trim();
        if (string.IsNullOrEmpty(name))
        {
            return;
        }

        if (string.IsNullOrEmpty(_storePath))
        {
            _storePath = StoreClient.DefaultStorePath();
        }

        CreateProjectButton.IsEnabled = false;
        try
        {
            var key = NewProjectKeyBox.Text.Trim();
            var icon = _newProjectIcon;
            var colors = (NewProjectColorsBox.SelectedItem as ComboBoxItem)?.Tag as string[];
            string? saveError = null;
            var createdList = (await Task.Run(() =>
            {
                var list = StoreClient.CreateProject(_storePath, name, key).ToList();
                var made = list.FirstOrDefault(project => project.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                    ?? list.LastOrDefault();
                if (made is null || (icon is null && colors is null))
                {
                    return list;
                }

                try
                {
                    var request = ProjectUpdateRequest(made, icon: icon);
                    if (colors is not null)
                    {
                        request.ThemeColors = [.. colors];
                    }

                    return StoreClient.UpdateProject(_storePath, request).ToList();
                }
                catch (Exception error)
                {
                    saveError = error.Message;
                    return list;
                }
            })).ToList();
            await UiThread.InvokeAsync(DispatcherQueue, () =>
            {
                _projects = createdList;
                NewProjectBox.Text = string.Empty;
                HideSpaceComposer();
                var created = _projects.FirstOrDefault(project =>
                    project.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                    ?? _projects.LastOrDefault();
                if (created is not null)
                {
                    OpenProject(created);
                }
                else
                {
                    RefreshSidebarProjects();
                    RebuildSpaceDots();
                }

                if (saveError is not null)
                {
                    ShowShellError("Project created, but its icon or colors were not saved", saveError);
                }
            });
        }
        catch (Exception error)
        {
            ShowShellError("Could not create project", error.Message);
            NewProjectKeyBox.Focus(FocusState.Programmatic);
        }
        finally
        {
            CreateProjectButton.IsEnabled = true;
        }
    }

    private async void OnPaletteShortcutClick(object sender, RoutedEventArgs e) =>
        await ShowPaletteAsync();

    private async void OnAllSpacesClick(object sender, RoutedEventArgs e) =>
        await ShowProjectPickerAsync();

    private async void OnManageSpacesClick(object sender, RoutedEventArgs e) =>
        await ShowManageProjectsAsync();

    public async Task ShowPaletteAsync()
    {
        if (string.IsNullOrEmpty(_storePath))
        {
            try
            {
                _storePath = StoreClient.DefaultStorePath();
            }
            catch
            {
                return;
            }
        }

        var onBoard = ShellNav.ActiveProject is not null;
        var dialog = new CommandPaletteDialog(_storePath, onBoard, Session.SelectedTask, Session.Board?.Lanes, _projects) { XamlRoot = Content.XamlRoot };
        await ShellDialogs.ShowAsync(dialog);
        // Enter confirms via Hide(), which returns None; only cancel leaves Selection unset.
        if (dialog.Selection is not { } selection)
        {
            return;
        }

        await RoutePaletteSelectionAsync(selection, onBoard);
    }

    private async Task RoutePaletteSelectionAsync(PaletteSelection selection, bool onBoard)
    {
        switch (selection)
        {
            case PaletteSelection.Command command:
                if (await TryRunShellPaletteCommandAsync(command.Id))
                {
                }
                else if (command.Id is "project-picker")
                {
                    await ShowProjectPickerAsync();
                }
                else if (command.Id is "settings")
                {
                    await ShowSettingsAsync();
                }
                else if (command.Id is "connectors")
                {
                    await ShowConnectorsAsync();
                }
                else if (command.Id is "run-connectors")
                {
                    await RunAllConnectorsAsync();
                }
                else if (command.Id is "manage-projects")
                {
                    await ShowManageProjectsAsync();
                }
                else if (command.Id is "frame")
                {
                    TogglePageFrame();
                    SyncPageFrameMenuLabel();
                }
                else if (onBoard)
                {
                    if (command.Id is "new-task")
                    {
                        await ShowNewTaskDialogAsync();
                    }
                    else if (command.Id is "theme")
                    {
                        await OpenThemeEditorAsync();
                    }
                    else if (command.Id is "project-settings")
                    {
                        await OpenProjectSettingsAsync();
                    }
                    else if (command.Id is "change-icon")
                    {
                        await OpenChangeIconAsync();
                    }
                    else if (command.Id is "rename-project")
                    {
                        await BeginRenameProjectAsync();
                    }
                    else if (command.Id is "export-project")
                    {
                        await ExportActiveProjectAsync();
                    }
                    else
                    {
                        if (ShellNav.ActiveTab != ProjectPageTab.Board)
                        {
                            SwitchTab(ProjectPageTab.Board);
                        }

                        if (TryGetBoardPage(out var boardPage))
                        {
                            await boardPage.RunPaletteCommandAsync(command.Id);
                        }
                    }
                }
                else
                {
                    await RunHomePaletteCommandAsync(command.Id);
                }

                break;
            case PaletteSelection.Search search:
                var projects = await Task.Run(() => StoreClient.LoadProjects(_storePath));
                var project = projects.FirstOrDefault(project => project.Id == search.ProjectId);
                if (project is null)
                {
                    return;
                }

                OpenProject(project, search.TaskId);
                break;
            case PaletteSelection.Setting setting:
                var picked = SettingsCatalog.Entries.First(entry => entry.Key == setting.Key);
                await ShowSettingsAsync(picked.Title, picked.Key);
                break;
            case PaletteSelection.Module module:
                var moduleProjects = await Task.Run(() => StoreClient.LoadProjects(_storePath));
                var moduleProject = moduleProjects.FirstOrDefault(item => item.Id == module.ProjectId);
                if (moduleProject is not null)
                {
                    OpenProject(moduleProject);
                    FocusBoardWithModule(module.ModuleId);
                }
                break;
        }
    }

    /// <summary>Palette commands that call the same actions as the menus; false when the id is not one of them.</summary>
    private async Task<bool> TryRunShellPaletteCommandAsync(string id)
    {
        switch (id)
        {
            case "sidebar": ToggleSidebar(); break;
            case "shortcuts": await ShowShortcutsAsync(); break;
            case "about": await ShowAboutAsync(); break;
            case "new-project": FocusNewProjectComposer(); break;
            case "new-module": OnMenuNewModuleClick(this, new RoutedEventArgs()); break;
            case "archive-project": OnMenuArchiveProjectClick(this, new RoutedEventArgs()); break;
            case "tab-overview": SwitchTab(ProjectPageTab.Overview); break;
            case "tab-board": SwitchTab(ProjectPageTab.Board); break;
            case "tab-modules": SwitchTab(ProjectPageTab.Modules); break;
            case "tab-labels": SwitchTab(ProjectPageTab.Labels); break;
            case "layout-kanban":
            case "layout-list":
                // Re-navigating rebuilds the board page and drops focus (the task panel's title box, say).
                if (ShellNav.ActiveTab != ProjectPageTab.Board) SwitchTab(ProjectPageTab.Board);
                SetProjectLayout(id == "layout-list");
                break;
            case "task-done": await MarkSelectedTaskDoneAsync(); break;
            case "task-release":
                if (Session.SelectedTask is { HeldByAgent: true } held) await ReleaseTaskAsync(held);
                break;
            case "task-rename":
                // The dialog is closing; focus the title once the panel has settled.
                DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Normal, () => FocusSelectedTaskTitle());
                break;
            case "task-pin":
                if (Session.SelectedTask is { } task && TryGetBoardPage(out var board))
                {
                    await board.TogglePinAsync(task);
                }

                break;
            case "task-add-link": await AddLinkAsync(); break;
            case "task-next-lane": await NudgeSelectedTaskLaneAsync(1); break;
            case "task-prev-lane": await NudgeSelectedTaskLaneAsync(-1); break;
            case "task-archive": await ArchiveSelectedTaskAsync(); break;
            case "task-delete": await DeleteSelectedTaskAsync(); break;
            case "filter-hide-done": Session.ChangeFilters(f => f.HideDone = !f.HideDone); break;
            case "filter-due-soon": Session.ChangeFilters(f => f.DueSoon = !f.DueSoon); break;
            case "filter-clear": Session.ChangeFilters(f => f.Clear()); break;
            default:
                if (id.StartsWith("task-lane-", StringComparison.Ordinal)) await MoveSelectedTaskToLaneAsync(id["task-lane-".Length..]);
                else if (id.StartsWith("task-priority-", StringComparison.Ordinal)) await SetSelectedTaskPriorityAsync(id["task-priority-".Length..]);
                else if (id.StartsWith("filter-priority-", StringComparison.Ordinal))
                {
                    var p = id["filter-priority-".Length..];
                    Session.ChangeFilters(f => { if (!f.Priorities.Remove(p)) f.Priorities.Add(p); });
                }
                else return false;
                break;
        }

        return true;
    }

    private async Task RunHomePaletteCommandAsync(string id)
    {
        if (id == "project-picker")
        {
            await ShowProjectPickerAsync();
            return;
        }

        if (RootFrame.Content is MainPage home)
        {
            await home.RunPaletteCommandAsync(id);
        }
    }

    public async Task ShowProjectPickerAsync()
    {
        await ReloadProjectsAsync();
        if (_projects.Count == 0)
        {
            return;
        }

        var dialog = new ProjectPickerDialog(_projects) { XamlRoot = Content.XamlRoot };
        var result = await ShellDialogs.ShowAsync(dialog);
        if (result == ContentDialogResult.Primary && dialog.PickedProject is { } project)
        {
            OpenProject(project);
        }
    }

    public async Task ShowManageProjectsAsync()
    {
        if (!CanLeaveDirtyInspector()) return;
        if (string.IsNullOrEmpty(_storePath))
        {
            _storePath = StoreClient.DefaultStorePath();
        }

        var dialog = new ManageProjectsDialog(_storePath) { XamlRoot = Content.XamlRoot };
        await ShellDialogs.ShowAsync(dialog);
        var activeId = ShellNav.ActiveProject?.Id;
        await ReloadProjectsAsync();
        if (activeId is not null && _projects.All(project => project.Id != activeId))
        {
            ShowHome();
        }
    }

    public async Task ShowSettingsAsync(string? query = null, string? highlight = null)
    {
        if (string.IsNullOrEmpty(_storePath))
        {
            try
            {
                _storePath = StoreClient.DefaultStorePath();
            }
            catch
            {
                return;
            }
        }

        string? page = null;
        // One modal at a time: Settings closes itself to open Sync, and comes back when Sync closes.
        while (true)
        {
            var dialog = new AppSettingsDialog(_storePath, query, highlight, page) { XamlRoot = Content.XamlRoot };
            query = null;
            highlight = null; // only the first pass is filtered; coming back from Sync or Connectors reopens on Connections
            page = "Connections";
            await ShellDialogs.ShowAsync(dialog);
            if (dialog.ConnectorsRequested)
            {
                await ShellDialogs.ShowAsync(new ConnectorsDialog(_storePath) { XamlRoot = Content.XamlRoot });
                continue;
            }

            if (!dialog.SyncRequested) return;
            await ShellDialogs.ShowAsync(new SyncDialog(_storePath, await SyncDialog.LoadStatusAsync(_storePath)) { XamlRoot = Content.XamlRoot });
        }
    }

    private bool TryGetBoardPage(out BoardPage page)
    {
        page = null!;
        if (RootFrame.Content is not ProjectPage projectPage)
        {
            return false;
        }

        if (!projectPage.TryGetBoardPage(out var boardPage) || boardPage is null)
        {
            return false;
        }

        page = boardPage;
        return true;
    }

    private void EnsureStorePath()
    {
        if (string.IsNullOrEmpty(_storePath))
        {
            _storePath = StoreClient.DefaultStorePath();
        }
    }

    public async Task ExportAllDataAsync()
    {
        EnsureStorePath();
        var json = await Task.Run(() => StoreClient.ExportJson(_storePath));
        var path = await DataTransferHelper.ExportJsonAsync(this, json);
        if (path is not null)
        {
            ShowShellNotice("Export saved", path);
        }
    }

    public async Task ImportDataAsync()
    {
        if (!CanLeaveDirtyInspector()) return;
        EnsureStorePath();
        var json = await DataTransferHelper.PickImportJsonAsync(this);
        if (json is null)
        {
            return;
        }

        await ImportPickedJsonAsync(json);
    }

    private async Task ImportPickedJsonAsync(string json)
    {
        var modeDialog = new ImportJsonDialog { XamlRoot = Content.XamlRoot };
        if (await ShellDialogs.ShowAsync(modeDialog) != ContentDialogResult.Primary)
        {
            return;
        }

        var mode = modeDialog.Mode;
        if (mode == "replace")
        {
            var alsoOnPeers = await ReplaceAlsoOnPeersAsync();
            var confirm = DialogChrome.Confirm(
                "Replace all data?",
                "Every project and task in this store will be deleted before import. A backup is saved first (Settings, Show backups)."
                    + (alsoOnPeers.Length > 0 ? "\n\n" + alsoOnPeers : string.Empty),
                "Replace everything",
                destructive: true);
            confirm.XamlRoot = Content.XamlRoot;
            if (await ShellDialogs.ShowAsync(confirm) != ContentDialogResult.Primary)
            {
                return;
            }
        }

        if (!CanLeaveDirtyInspector()) return;
        ImportSummary summary;
        try
        {
            summary = await Task.Run(() => Backups.Import(_storePath, json, mode));
        }
        catch (Exception error)
        {
            ShowShellError("Import failed", error.Message);
            return;
        }

        await ReloadProjectsAsync();
        ShowHome();
        ShowShellNotice("Import complete", $"Imported {summary.Projects} project(s), {summary.Tasks} work item(s).");
    }

    /// <summary>The paired PCs a Replace reaches through sync, as a sentence; empty when sync is off or unpaired.</summary>
    private async Task<string> ReplaceAlsoOnPeersAsync()
    {
        try
        {
            var status = await Task.Run(() => StoreClient.SyncStatus(_storePath));
            return status.Enabled ? SyncText.ReplaceAlsoOnPeers(status.Peers.Select(p => p.Name).ToList()) : string.Empty;
        }
        catch
        {
            return string.Empty; // a core built without sync, or no status: nothing to add
        }
    }

    public async Task ExportActiveProjectAsync()
    {
        if (ShellNav.ActiveProject is null)
        {
            return;
        }

        EnsureStorePath();
        var json = await Task.Run(() => StoreClient.ExportProjectJson(_storePath, ShellNav.ActiveProject.Id));
        var path = await DataTransferHelper.ExportJsonAsync(this, json);
        if (path is not null)
        {
            ShowShellNotice("Project export saved", path);
        }
    }

    public async Task ArchiveActiveProjectAsync()
    {
        if (ShellNav.ActiveProject is null || !CanLeaveDirtyInspector())
        {
            return;
        }

        EnsureStorePath();
        var id = ShellNav.ActiveProject.Id;
        await Task.Run(() => StoreClient.SetProjectArchived(_storePath, id, true));
        await ReloadProjectsAsync();
        ShowHome();
    }

    public async Task DeleteActiveProjectAsync()
    {
        if (ShellNav.ActiveProject is null || !CanLeaveDirtyInspector())
        {
            return;
        }

        var dialog = DialogChrome.Confirm(
            "Delete project",
            $"Delete “{ShellNav.ActiveProject.Name}” and all of its work items? This cannot be undone.",
            "Delete",
            destructive: true);
        dialog.XamlRoot = Content.XamlRoot;
        if (await ShellDialogs.ShowAsync(dialog) != ContentDialogResult.Primary)
        {
            return;
        }

        EnsureStorePath();
        await Task.Run(() => StoreClient.DeleteProject(_storePath, ShellNav.ActiveProject.Id));
        await ReloadProjectsAsync();
        ShowHome();
    }

    public async Task ShowArchivedTasksForActiveProjectAsync()
    {
        if (ShellNav.ActiveProject is null)
        {
            return;
        }

        EnsureStorePath();
        var projectId = ShellNav.ActiveProject.Id;
        var key = ShellNav.ActiveProject.Key;
        string? selectId = null;
        string? status = null;
        ArchivedTasksDialog dialog;
        ContentDialogResult result;
        // One modal at a time: the dialog closes to confirm a delete, then comes back.
        while (true)
        {
            dialog = new ArchivedTasksDialog(_storePath, projectId, key, selectId, status)
            {
                XamlRoot = Content.XamlRoot,
            };
            result = await ShellDialogs.ShowAsync(dialog);
            if (result != ContentDialogResult.Secondary || dialog.DeleteTaskId is not { } deleteId)
            {
                break;
            }

            selectId = deleteId;
            status = null;
            try
            {
                var task = (await Task.Run(() => StoreClient.LoadArchivedTasks(_storePath, projectId)))
                    .FirstOrDefault(t => t.Id == deleteId);
                if (task is null)
                {
                    continue;
                }

                // Always asks, whatever "Confirm before deleting" says: an archived task is not on the board to undo from.
                var confirm = DialogChrome.Confirm(
                    "Delete task",
                    $"Delete \"{task.Title}\" permanently? This cannot be undone.",
                    "Delete",
                    destructive: true);
                confirm.XamlRoot = Content.XamlRoot;
                if (await ShellDialogs.ShowAsync(confirm) != ContentDialogResult.Primary)
                {
                    continue;
                }

                var snapshot = await Task.Run(() => StoreClient.DeleteTask(_storePath, projectId, deleteId));
                if (ShellNav.ActiveProject?.Id == projectId)
                {
                    Session.SetBoard(snapshot);
                }

                selectId = null;
                status = $"Deleted {key}-{task.Number}.";
            }
            catch (Exception error)
            {
                ShowShellError("Could not delete work item", error.Message);
                break;
            }
        }

        if (result == ContentDialogResult.Primary && dialog.RestoredTaskId is { } taskId)
        {
            try
            {
                var snapshot = await Task.Run(() => StoreClient.RestoreTask(_storePath, projectId, taskId));
                if (ShellNav.ActiveProject?.Id == projectId)
                {
                    ActiveBoardPage?.ExpectBoardFocus(BoardFocus.Show, taskId);
                    Session.SetBoard(snapshot);
                }
            }
            catch (Exception error)
            {
                ShowShellError("Could not restore work item", error.Message);
            }
        }
    }

    private void OnMenuNewTaskClick(object sender, RoutedEventArgs e) => App.RequestNewTask();

    private void OnMenuNewProjectClick(object sender, RoutedEventArgs e) => FocusNewProjectComposer();

    private async void OnMenuImportClick(object sender, RoutedEventArgs e)
    {
        try
        {
            await ImportDataAsync();
        }
        catch (Exception error)
        {
            await ShowMenuErrorAsync(error.Message);
        }
    }

    private async void OnMenuExportClick(object sender, RoutedEventArgs e)
    {
        try
        {
            await ExportAllDataAsync();
        }
        catch (Exception error)
        {
            await ShowMenuErrorAsync(error.Message);
        }
    }

    private async void OnMenuSettingsClick(object sender, RoutedEventArgs e) => await ShowSettingsAsync();

    private void FillNewProjectColors()
    {
        NewProjectColorsBox.Items.Add(new ComboBoxItem { Content = "Automatic colors" });
        foreach (var (name, colors) in ThemeEditorDialog.Presets)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            row.Children.Add(ThemeEditorDialog.PresetSwatch(colors));
            row.Children.Add(new TextBlock { Text = name, TextTrimming = TextTrimming.CharacterEllipsis });
            NewProjectColorsBox.Items.Add(new ComboBoxItem { Content = row, Tag = colors });
            AutomationProperties.SetName((ComboBoxItem)NewProjectColorsBox.Items[^1], name);
        }

        NewProjectColorsBox.SelectedIndex = 0;
        NewProjectIconButton.Content = "Icon...";
    }

    private async void OnNewProjectIconClick(object sender, RoutedEventArgs e)
    {
        var picker = new IconPickerDialog { XamlRoot = Content.XamlRoot };
        await ShellDialogs.ShowAsync(picker);
        if (picker.PickedIcon is { } icon)
        {
            _newProjectIcon = icon;
            NewProjectIconButton.Content = ProjectGlyph.Icon(icon);
        }
    }

    private async void OnMenuChangeIconClick(object sender, RoutedEventArgs e) => await OpenChangeIconAsync();

    private async void OnMenuRenameProjectClick(object sender, RoutedEventArgs e) => await BeginRenameProjectAsync();

    private async void OnMenuProjectSettingsClick(object sender, RoutedEventArgs e) => await OpenProjectSettingsAsync();

    public async Task OpenChangeIconAsync()
    {
        if (ShellNav.ActiveProject is null || string.IsNullOrEmpty(_storePath))
        {
            return;
        }

        var picker = new IconPickerDialog { XamlRoot = Content.XamlRoot };
        await ShellDialogs.ShowAsync(picker);
        if (picker.PickedIcon is not { } icon)
        {
            return;
        }

        var request = ProjectUpdateRequest(ShellNav.ActiveProject, icon: icon);
        var projects = await Task.Run(() => StoreClient.UpdateProject(_storePath, request));
        ShellNav.ReplaceActiveProject(projects.FirstOrDefault(project => project.Id == request.ProjectId) ?? ShellNav.ActiveProject!);
        await ReloadProjectsAsync();
        ApplyProjectTheme(ShellNav.ActiveProject);
        RebuildSidebarNav();
    }

    // Renames <paramref name="target"/>, or the active project; a sidebar row or dot can be another project than the active one.
    public async Task BeginRenameProjectAsync(ProjectSummary? target = null)
    {
        target ??= ShellNav.ActiveProject;
        if (target is null || string.IsNullOrEmpty(_storePath))
        {
            return;
        }

        var box = new TextBox
        {
            Text = target.Name,
            Header = "Project name",
        };
        DialogChrome.StyleField(box);
        var dialog = new ContentDialog
        {
            Title = "Rename project",
            PrimaryButtonText = "Save",
            CloseButtonText = "Cancel",
            XamlRoot = Content.XamlRoot,
            Content = DialogChrome.Panel(DialogChrome.EnsureLabeled(box)),
        };
        if (await ShellDialogs.ShowAsync(dialog) != ContentDialogResult.Primary)
        {
            return;
        }

        var name = box.Text.Trim();
        if (name.Length == 0)
        {
            return;
        }

        var request = ProjectUpdateRequest(target, name: name);
        var projects = await Task.Run(() => StoreClient.UpdateProject(_storePath, request));
        // ReplaceActiveProject makes its argument the active project, so only call it for the active one.
        if (ShellNav.ActiveProject?.Id == target.Id)
        {
            ShellNav.ReplaceActiveProject(projects.FirstOrDefault(project => project.Id == request.ProjectId) ?? ShellNav.ActiveProject);
            Title = $"{ShellNav.ActiveProject.Name} — OpenBoard";
        }
        await ReloadProjectsAsync();
        RebuildSidebarNav();
    }

    private static UpdateProjectThemeRequest ProjectUpdateRequest(
        ProjectSummary project,
        string? name = null,
        string? icon = null) =>
        new()
        {
            ProjectId = project.Id,
            Name = name ?? project.Name,
            Key = project.Key,
            Icon = icon ?? project.Icon,
            Notes = project.Notes,
            ThemeColors = project.ThemeColors,
            ThemeIntensity = project.ThemeIntensity,
            ThemeGrain = project.ThemeGrain,
            ThemeMode = project.ThemeMode,
        };

    private async void OnMenuEditThemeClick(object sender, RoutedEventArgs e) => await OpenThemeEditorAsync();

    private void OnMenuNewModuleClick(object sender, RoutedEventArgs e)
    {
        if (ShellNav.ActiveProject is null) return;
        if (ShellNav.ActiveTab != ProjectPageTab.Modules) SwitchTab(ProjectPageTab.Modules);
        if (RootFrame.Content is ProjectPage projectPage) projectPage.FocusNewModule();
    }

    private async void OnMenuExportProjectClick(object sender, RoutedEventArgs e)
    {
        try
        {
            await ExportActiveProjectAsync();
        }
        catch (Exception error)
        {
            await ShowMenuErrorAsync(error.Message);
        }
    }

    private async void OnMenuArchivedTasksClick(object sender, RoutedEventArgs e) =>
        await ShowArchivedTasksForActiveProjectAsync();

    private async void OnMenuManageProjectsClick(object sender, RoutedEventArgs e) => await ShowManageProjectsAsync();

    private async void OnMenuArchiveProjectClick(object sender, RoutedEventArgs e)
    {
        if (ShellNav.ActiveProject is null)
        {
            return;
        }

        var dialog = DialogChrome.Confirm(
            "Archive project",
            $"Archive “{ShellNav.ActiveProject.Name}”? You can restore it from Manage projects.",
            "Archive");
        dialog.XamlRoot = Content.XamlRoot;
        if (await ShellDialogs.ShowAsync(dialog) != ContentDialogResult.Primary)
        {
            return;
        }

        try
        {
            await ArchiveActiveProjectAsync();
        }
        catch (Exception error)
        {
            await ShowMenuErrorAsync(error.Message);
        }
    }

    private async void OnMenuDeleteProjectClick(object sender, RoutedEventArgs e)
    {
        try
        {
            await DeleteActiveProjectAsync();
        }
        catch (Exception error)
        {
            await ShowMenuErrorAsync(error.Message);
        }
    }

    private async void OnMenuSearchClick(object sender, RoutedEventArgs e) => await ShowPaletteAsync();

    private async void OnMenuShortcutsClick(object sender, RoutedEventArgs e) => await ShowShortcutsAsync();

    private async void OnMenuAboutClick(object sender, RoutedEventArgs e) => await ShowAboutAsync();

    internal async Task ShowAboutAsync() =>
        await ShellDialogs.ShowAsync(new AboutDialog { XamlRoot = Content.XamlRoot });

    internal async Task ShowShortcutsAsync() =>
        await ShellDialogs.ShowAsync(new KeyboardShortcutsDialog { XamlRoot = Content.XamlRoot });

    /// <summary>Menu shortcut text comes from <see cref="ShellShortcuts"/> via each item's Tag (the command id).</summary>
    private void ApplyMenuShortcutText()
    {
        foreach (var bar in ShellMenuBar.Items)
            foreach (var item in bar.Items)
                if (item is MenuFlyoutItem { Tag: string id } menuItem)
                    menuItem.KeyboardAcceleratorTextOverride = ShellShortcuts.Keys(id);
    }

    private void OnMenuHomeClick(object sender, RoutedEventArgs e) => ShowHome();

    private void OnMenuOverviewClick(object sender, RoutedEventArgs e) => SwitchTab(ProjectPageTab.Overview);

    private void OnMenuBoardClick(object sender, RoutedEventArgs e) => SwitchTab(ProjectPageTab.Board);

    private void OnMenuModulesClick(object sender, RoutedEventArgs e) => SwitchTab(ProjectPageTab.Modules);

    private void OnMenuLabelsClick(object sender, RoutedEventArgs e) => SwitchTab(ProjectPageTab.Labels);

    private void OnMenuNextProjectClick(object sender, RoutedEventArgs e) => CycleProject(1);

    private void OnMenuPrevProjectClick(object sender, RoutedEventArgs e) => CycleProject(-1);

    private void OnMenuToggleSidebarClick(object sender, RoutedEventArgs e) => ToggleSidebar();

    private void OnMenuFullScreenClick(object sender, RoutedEventArgs e) => ToggleFullScreen();

    private void OnMenuTogglePageFrameClick(object sender, RoutedEventArgs e)
    {
        TogglePageFrame();
        SyncPageFrameMenuLabel();
    }

    public void SyncPageFrameMenuLabel()
    {
        if (MenuTogglePageFrameItem is not null)
        {
            MenuTogglePageFrameItem.Text = AppPreferences.ShowsPageFrame
                ? "Hide page frame"
                : "Show page frame";
        }
    }

    private void OnMenuTaskOpenClick(object sender, RoutedEventArgs e) => _ = ShowTaskEditorAsync();

    private void OnMenuTaskRenameClick(object sender, RoutedEventArgs e) => FocusSelectedTaskTitle();

    internal void FocusSelectedTaskTitle(bool selectAll = true)
    {
        if (TaskPanelFrame.Content is TaskPanelPage panel)
        {
            panel.FocusTitleField(selectAll);
        }
    }

    private void OnMenuTaskAddLinkClick(object sender, RoutedEventArgs e) => _ = AddLinkAsync();

    private void OnMenuTaskNextLaneClick(object sender, RoutedEventArgs e) => _ = NudgeSelectedTaskLaneAsync(1);

    private void OnMenuTaskPrevLaneClick(object sender, RoutedEventArgs e) => _ = NudgeSelectedTaskLaneAsync(-1);

    private void OnMenuTaskDoneClick(object sender, RoutedEventArgs e) => _ = MarkSelectedTaskDoneAsync();

    private void OnMenuTaskReleaseClick(object sender, RoutedEventArgs e)
    {
        if (CommandTarget() is { HeldByAgent: true } held) _ = ReleaseTaskAsync(held);
    }

    private void OnMenuTaskArchiveClick(object sender, RoutedEventArgs e) => _ = ArchiveSelectedTaskAsync();

    private async void OnMenuTaskDeleteClick(object sender, RoutedEventArgs e) => await DeleteSelectedTaskAsync();
}
