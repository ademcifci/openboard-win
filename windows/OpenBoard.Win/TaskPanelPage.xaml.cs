using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using OpenBoard.Core;
using OpenBoard.Shell;
using OpenBoard_Win.Design;
using Windows.System;

namespace OpenBoard_Win;

public sealed partial class TaskPanelPage : Page
{
    private readonly LiveMarkdownNotesControl NotesEditor = new();

    private MainWindow? Shell => App.MainWindowInstance as MainWindow;
    private Microsoft.UI.Xaml.DispatcherTimer? _autosaveTimer;
    private bool _suppressAutosave;
    private bool _dirty;
    private long _editRevision;
    private readonly SemaphoreSlim _saveGate = new(1, 1);
    private string? _loadedTaskId;
    internal bool IsReady => !_suppressAutosave && _loadedTaskId == Shell?.Session.SelectedTask?.Id; // self-test
    internal string StatusText => PanelStatus.Text; // self-test
    private TaskSummary? _baseline;

    public TaskPanelPage()
    {
        InitializeComponent();
        foreach (var (label, days) in DuePresets.All)
        {
            var item = new Button { Content = label, HorizontalAlignment = HorizontalAlignment.Stretch };
            // Changing the selection raises SelectedDatesChanged, which autosaves.
            item.Click += (_, _) =>
            {
                SetDue(DuePresets.Resolve(days, DateOnly.FromDateTime(DateTime.Today)));
                DueButton.Flyout.Hide();
            };
            DuePresetsPanel.Children.Add(item);
        }

        DueCalendar.SelectedDatesChanged += (_, _) =>
        {
            var due = DueText;
            DueButton.Content = due ?? "No due date";
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(DueButton, $"Due date: {due ?? "none"}");
            MarkDirty();
        };
        Loaded += (_, _) =>
        {
            SetPinLabel(false);
            ToolTipService.SetToolTip(OpenButton, "Open full editor");
            ToolTipService.SetToolTip(CloseButton, "Close inspector");
            if (NotesHost.Children.Count == 0)
            {
                NotesEditor.TextChanged += OnNotesChanged;
                NotesHost.Children.Add(NotesEditor);
            }

            EnsureChoices();
            StyleTab(TabDetails, true);
            StyleTab(TabHistory, false);
            ReloadFromSession();
            if (Shell is not null)
            {
                Shell.Session.Changed += OnSessionChanged;
            }
        };
        Unloaded += async (_, _) =>
        {
            if (Shell is not null)
            {
                Shell.Session.Changed -= OnSessionChanged;
            }

            await FlushSaveIfNeededAsync();
        };
    }

    internal void ReloadFromSession() => OnSessionChanged();
    internal Task<bool> SavePendingAsync() => FlushSaveIfNeededAsync();

    public void FocusTitleField(bool selectAll = true)
    {
        InspectorTitleBox.Focus(FocusState.Programmatic);
        if (selectAll) InspectorTitleBox.SelectAll();
        else InspectorTitleBox.Select(InspectorTitleBox.Text.Length, 0);
    }

    private void OnSessionChanged()
    {
        var session = Shell?.Session;
        var taskId = session?.SelectedTask?.Id;
        if (_dirty && _loadedTaskId is not null && taskId != _loadedTaskId)
        {
            var previous = session?.Board?.Tasks.FirstOrDefault(task => task.Id == _loadedTaskId);
            if (previous is not null)
            {
                session!.SelectTask(previous);
                SetSaveStatus("Save your changes before switching work items.", error: true);
            }
            return;
        }
        if (taskId is not null && taskId == _loadedTaskId)
        {
            // Changed on another PC or by the CLI while open: show it, unless the user has unsaved edits here.
            if (!_dirty && ShellTaskCommands.ChangedElsewhere(_baseline, session!.SelectedTask!))
            {
                _reload = ReloadCoreAsync();
                return;
            }
            if (!_dirty && session?.Board is { } board)
            {
                var prev = _suppressAutosave;
                _suppressAutosave = true;
                PopulateMoveLanes(board, session.SelectedTask?.LaneId);
                ShowFamily(session.SelectedTask!);
                _suppressAutosave = prev;
            }
            _ = RefreshLinksAsync(); // a linked item may have changed elsewhere; rebuilds only on a difference
            return;
        }

        _reload = ReloadCoreAsync();
    }

    private Task _reload = Task.CompletedTask; // await it before setting a status or focus that a reload would undo
    private int _loadGeneration;

    private async Task ReloadCoreAsync()
    {
        var session = Shell?.Session;
        if (session?.Project is not { } project || session.SelectedTask is not { } task)
        {
            return;
        }

        EnsureChoices();
        if (_dirty && _loadedTaskId is not null)
        {
            await FlushSaveIfNeededAsync();
        }

        // A later load, or a changed selection, makes this one stale: it must not apply anything after an await.
        var generation = ++_loadGeneration;
        bool Stale() => generation != _loadGeneration || session.SelectedTask?.Id != task.Id;
        var sameTask = task.Id == _loadedTaskId;
        if (!sameTask)
        {
            // The boxes are about to stop showing the old task; an abandoned load must not leave it "loaded".
            _loadedTaskId = null;
            _baseline = null;
        }

        _suppressAutosave = true;
        InspectorIdText.Text = task.Label(project.Project.Key);
        InspectorTitleBox.Text = task.Title;
        NotesEditor.Text = task.Notes;
        await UpdatePinButtonAsync(project, task.Id);
        if (Stale()) return;
        PriorityBox.PlaceholderText = Humanize(task.Priority);
        TypeBox.PlaceholderText = Humanize(task.Kind);
        SelectComboTag(PriorityBox, task.Priority);
        SelectComboTag(TypeBox, task.Kind);
        SetDue(task.DueDate);

        _checklist = null; // a failed load must not leave the previous task's labels to be saved
        ParentBox.Items.Clear(); // nothing selected saves as "keep the parent"
        _archivedParent = null;
        try
        {
            var context = await Task.Run(() =>
                StoreClient.LoadProjectContext(project.StorePath, project.Project.Id));
            if (Stale()) return;
            ModuleBox.Items.Clear();
            ModuleBox.Items.Add(Choice("(none)", string.Empty));
            foreach (var module in context.Modules.OrderBy(module => module.Name))
            {
                ModuleBox.Items.Add(Choice(module.Name, module.Id));
            }

            SelectComboTag(ModuleBox, task.ModuleId ?? string.Empty);
            ModuleBox.PlaceholderText = string.IsNullOrEmpty(task.ModuleId)
                ? "None"
                : context.Modules.FirstOrDefault(module => module.Id == task.ModuleId)?.Name ?? "None";
            RebuildLabelChoices(project, context.Labels, task.LabelIds);
            if (task.ParentId is { } parentId && session.Board?.Tasks.Any(other => other.Id == parentId) != true)
            {
                var archived = await Task.Run(() =>
                    StoreClient.LoadArchivedTasks(project.StorePath, project.Project.Id));
                if (Stale()) return;
                _archivedParent = archived.FirstOrDefault(other => other.Id == parentId);
            }
        }
        catch (Exception error)
        {
            if (Stale()) return;
            SetSaveStatus(error.Message, error: true);
        }

        PopulateMoveLanes(session.Board, task.LaneId);
        ShowFamily(task);
        MoveLaneBox.PlaceholderText =
            session.Board?.Lanes.FirstOrDefault(lane => lane.Id == task.LaneId)?.Name ?? "Lane";
        _loadedTaskId = task.Id;
        _baseline = task;
        _dirty = false;
        Shell?.Session.SetInspectorDirty(false);
        _suppressAutosave = false;
        SaveButton.Visibility = Visibility.Collapsed;
        if (!sameTask) SetSaveStatus(string.Empty);
        _linksKey = null;
        _ = RefreshLinksAsync();
        ShowFacts(task);
        if (TabHistory.IsChecked == true)
        {
            await LoadHistoryAsync(task.Id);
        }
    }

    private void EnsureChoices()
    {
        if (PriorityBox.Items.Count > 0)
        {
            return;
        }

        foreach (var value in new[] { "none", "low", "medium", "high", "urgent" })
        {
            PriorityBox.Items.Add(Choice(char.ToUpperInvariant(value[0]) + value[1..], value));
        }

        foreach (var value in new[] { "task", "bug", "feature", "improvement" })
        {
            TypeBox.Items.Add(Choice(char.ToUpperInvariant(value[0]) + value[1..], value));
        }
    }

    private void PopulateMoveLanes(BoardSnapshot? board, string? selectedLaneId)
    {
        MoveLaneBox.Items.Clear();
        if (board is null)
        {
            return;
        }

        foreach (var lane in board.Lanes.OrderBy(lane => lane.SortOrder))
        {
            var item = Choice(lane.Name, lane.Id);
            MoveLaneBox.Items.Add(item);
            if (lane.Id == selectedLaneId)
            {
                MoveLaneBox.SelectedItem = item;
            }
        }
    }

    private TaskSummary? _archivedParent;
    private string? _subtasksKey;

    /// <summary>The parent choices and the subtask rows. Each is rebuilt only when it differs, so focus stays put.</summary>
    private void ShowFamily(TaskSummary task)
    {
        if (Shell?.Session is not { Board: { } board, Project: { } project })
        {
            return;
        }

        var key = project.Project.Key;
        string Named(TaskSummary other) => $"{other.Label(key)} · {other.Title}";

        var choices = Subtasks.ParentCandidates(board.Tasks, task.Id).Select(other => (other.Id, Text: Named(other))).ToList();
        // The current parent must always be a choice, or saving would drop it.
        if (task.ParentId is { } parent && choices.All(choice => choice.Id != parent))
        {
            var old = ParentBox.Items.OfType<ComboBoxItem>().FirstOrDefault(item => (string)item.Tag == parent)?.Content as string;
            choices.Add((parent, _archivedParent?.Id == parent ? $"{Named(_archivedParent)} (archived)" : old ?? "Archived work item"));
        }

        choices.Insert(0, (string.Empty, "None"));
        var shown = ParentBox.Items.OfType<ComboBoxItem>().Select(item => ((string)item.Tag, (string)item.Content));
        // While there are unsaved edits the selection is the user's, not the stored one. An empty box (a reload) always fills.
        if (ParentBox.Items.Count == 0 || !ParentBox.IsDropDownOpen && !_dirty && (!shown.SequenceEqual(choices) || SelectedComboTag(ParentBox) != (task.ParentId ?? string.Empty)))
        {
            ParentBox.Items.Clear();
            foreach (var (id, text) in choices)
            {
                // Plain text content, so typing in the list jumps to an ID.
                ParentBox.Items.Add(new ComboBoxItem { Content = text, Tag = id, Foreground = (Brush)Application.Current.Resources["OpenBoardPageTextBrush"] });
            }

            SelectComboTag(ParentBox, task.ParentId ?? string.Empty);
        }

        var children = Subtasks.Of(board, task.Id);
        var lanes = board.Lanes.ToDictionary(lane => lane.Id);
        var rows = string.Join('\n', children.Select(child =>
            $"{child.Id}|{child.Title}|{lanes.GetValueOrDefault(child.LaneId)?.Name}|{lanes.GetValueOrDefault(child.LaneId)?.Status}|{child.Label(key)}"));
        SubtasksCard.Visibility = children.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        SubtasksSummary.Text = children.Count == 0 ? string.Empty : $"{Subtasks.Progress(board, task.Id).Done} of {children.Count} done";
        if (rows == _subtasksKey)
        {
            return;
        }

        _subtasksKey = rows;
        var focused = SubtasksHost.Children.OfType<Button>().FirstOrDefault(row => row.FocusState != FocusState.Unfocused)?.Tag as string;
        SubtasksHost.Children.Clear();
        foreach (var child in children)
        {
            var lane = lanes.GetValueOrDefault(child.LaneId);
            var grid = new Grid { ColumnDefinitions = { new() { Width = GridLength.Auto }, new() { Width = new GridLength(1, GridUnitType.Star) } }, ColumnSpacing = 8 };
            grid.Children.Add(TaskChrome.StatusIcon(lane?.Status ?? "todo", 14));
            var text = new TextBlock { Text = Named(child), FontSize = 13, TextWrapping = TextWrapping.WrapWholeWords };
            Grid.SetColumn(text, 1);
            grid.Children.Add(text);
            var row = new Button
            {
                Tag = child.Id,
                Content = grid,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Style = (Style)Application.Current.Resources["ObSubtleButtonStyle"],
            };
            var name = $"Open subtask {child.Label(key)}, {child.Title}, {lane?.Name}";
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(row, name);
            ToolTipService.SetToolTip(row, $"{lane?.Name}: {child.Title}");
            row.Click += async (_, _) => await OpenSubtaskAsync((string)row.Tag);
            SubtasksHost.Children.Add(row);
        }

        SubtasksHost.Children.OfType<Button>().FirstOrDefault(row => (string)row.Tag == focused)?.Focus(FocusState.Programmatic);
    }

    private async Task OpenSubtaskAsync(string id)
    {
        if (!await FlushSaveIfNeededAsync()) return;
        if (Shell?.Session is { } session && session.Board?.Tasks.FirstOrDefault(task => task.Id == id) is { } child)
        {
            session.SelectTask(child);
            FocusTitleField(selectAll: false); // the row that had focus is gone
        }
    }

    private void OnTabClick(object sender, RoutedEventArgs e)
    {
        if (sender is not ToggleButton { Tag: string tag })
        {
            return;
        }

        var history = tag == "history";
        TabDetails.IsChecked = !history;
        TabHistory.IsChecked = history;
        DetailsScroll.Visibility = history ? Visibility.Collapsed : Visibility.Visible;
        HistoryScroll.Visibility = history ? Visibility.Visible : Visibility.Collapsed;
        StyleTab(TabDetails, !history);
        StyleTab(TabHistory, history);
        if (history && Shell?.Session.SelectedTask is { } task)
        {
            _ = LoadHistoryAsync(task.Id);
        }
    }

    private static void StyleTab(ToggleButton tab, bool on)
    {
        tab.Background = on
            ? (Brush)Application.Current.Resources["OpenBoardComposerBrush"]
            : new SolidColorBrush(Windows.UI.Color.FromArgb(0, 0, 0, 0));
        tab.Foreground = (Brush)Application.Current.Resources[
            on ? "OpenBoardPageTextBrush" : "OpenBoardMutedBrush"];
        tab.FontWeight = on
            ? Microsoft.UI.Text.FontWeights.SemiBold
            : Microsoft.UI.Text.FontWeights.Normal;
    }

    private async void OnCloseClick(object sender, RoutedEventArgs e)
    {
        if (!await FlushSaveIfNeededAsync()) return;
        Shell?.Session.SelectTask(null);
    }

    private async void OnOpenEditorClick(object sender, RoutedEventArgs e)
    {
        if (Shell is not null)
        {
            if (!await FlushSaveIfNeededAsync()) return;
            await Shell.ShowTaskEditorAsync();
        }
    }

    private void OnNotesChanged(object? sender, EventArgs e) => MarkDirty();

    // "yyyy-MM-dd" or null; the calendar is the single source of truth.
    internal string? DueText => DueCalendar.SelectedDates.Count == 0
        ? null
        : DateOnly.FromDateTime(DueCalendar.SelectedDates[0].DateTime).ToString("yyyy-MM-dd");

    internal void SetDue(string? day)
    {
        DueCalendar.SelectedDates.Clear();
        if (DateTimeOffset.TryParse(day, out var date))
        {
            DueCalendar.SelectedDates.Add(date);
            DueCalendar.SetDisplayDate(date);
        }
    }

    // Reset dirty state so ClearTaskSelection is not blocked by spurious change events.
    internal void ResetDirty()
    {
        _autosaveTimer?.Stop();
        _dirty = false;
        Shell?.Session.SetInspectorDirty(false);
        SaveButton.Visibility = Visibility.Collapsed;
        SetSaveStatus(string.Empty);
    }

    private void OnFieldChanged(object sender, TextChangedEventArgs e) => MarkDirty();

    private void OnChoiceChanged(object sender, SelectionChangedEventArgs e) => MarkDirty();

    private void MarkDirty()
    {
        if (_suppressAutosave)
        {
            return;
        }

        // Deferred change events after a load leave the fields equal to what was loaded: not an edit.
        if (MatchesBaseline())
        {
            if (_dirty) ResetDirty();
            return;
        }

        _dirty = true;
        _editRevision++;
        Shell?.Session.SetInspectorDirty(true);
        SaveButton.Visibility = Visibility.Visible;
        SetSaveStatus("Unsaved changes");
        ScheduleAutosave();
    }

    private bool MatchesBaseline()
    {
        if (_baseline is not { } b) return false;
        try
        {
            var r = BuildSaveRequest(b);
            return !ShellTaskCommands.ChangedElsewhere(b, new TaskSummary
            {
                Id = b.Id, Title = r.Title, Notes = r.Notes, Priority = r.Priority, Kind = r.Kind,
                LaneId = r.MoveToLaneId ?? b.LaneId, ModuleId = r.ModuleId, DueDate = r.DueDate, LabelIds = r.LabelIds,
                ParentId = r.ParentId is null ? b.ParentId : r.ParentId.Length == 0 ? null : r.ParentId,
            });
        }
        catch (InvalidOperationException) { return false; } // empty title is an edit
    }

    private void ScheduleAutosave()
    {
        if (_suppressAutosave)
        {
            return;
        }

        _autosaveTimer ??= new Microsoft.UI.Xaml.DispatcherTimer();
        _autosaveTimer.Interval = TimeSpan.FromSeconds(2);
        _autosaveTimer.Tick -= OnAutosaveTick;
        _autosaveTimer.Tick += OnAutosaveTick;
        _autosaveTimer.Stop();
        _autosaveTimer.Start();
    }

    private async void OnAutosaveTick(object? sender, object e)
    {
        _autosaveTimer?.Stop();
        await AutoSaveAsync();
    }

    private async Task<bool> FlushSaveIfNeededAsync()
    {
        if (!_dirty)
        {
            Shell?.Session.FlushPendingExternalBoard();
            return true;
        }

        _autosaveTimer?.Stop();
        while (_dirty)
        {
            if (!await AutoSaveAsync()) return false;
        }
        return true;
    }

    private async Task<bool> AutoSaveAsync()
    {
        var hadFocus = false;
        await _saveGate.WaitAsync();
        try
        {
            if (!_dirty) return true;
            if (MatchesBaseline()) { ResetDirty(); return true; }
            var session = Shell?.Session;
            if (session?.Project is not { } project || session.SelectedTask is not { } task
                || task.Id != _loadedTaskId)
                return false;

            SetSaveStatus("Saving…", saving: true);
            hadFocus = SaveButton.FocusState != FocusState.Unfocused;
            SaveButton.IsEnabled = false;
            var revision = _editRevision;
            var request = BuildSaveRequest(task);

            var snapshot = await Task.Run(() =>
                StoreClient.SaveTask(project.StorePath, project.Project.Id, task.Id, request));
            if (session.Project?.Project.Id != project.Project.Id || session.SelectedTask?.Id != task.Id)
                return false;
            var stillDirty = revision != _editRevision;
            _dirty = stillDirty;
            var updated = snapshot.Tasks.FirstOrDefault(t => t.Id == task.Id) ?? task;
            _baseline = updated; // before SetBoard: its Changed compares the selection with this
            _suppressAutosave = true;
            session.SetBoard(snapshot);
            session.SelectTask(updated);
            _loadedTaskId = updated.Id;
            _suppressAutosave = false;
            session.SetInspectorDirty(stillDirty);
            if (stillDirty)
            {
                SetSaveStatus("Unsaved changes");
                ScheduleAutosave();
            }
            else
            {
                session.FlushPendingExternalBoard();
                SaveButton.Visibility = Visibility.Collapsed;
                ReloadTaskButton.Visibility = Visibility.Collapsed;
                SetSaveStatus("Saved");
            }
            return true;
        }
        catch (Exception error)
        {
            SetSaveStatus(error.Message, error: true);
            return false;
        }
        finally
        {
            SaveButton.IsEnabled = true;
            // Disabling a focused button drops keyboard focus; give it back so Save from the keyboard keeps working.
            if (hadFocus && SaveButton.Visibility == Visibility.Visible) SaveButton.Focus(FocusState.Programmatic);
            _saveGate.Release();
        }
    }

    private void OnCopyIdClick(object sender, RoutedEventArgs e)
    {
        var data = new Windows.ApplicationModel.DataTransfer.DataPackage();
        data.SetText(InspectorIdText.Text);
        Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(data);
    }

    private async void OnPinClick(object sender, RoutedEventArgs e)
    {
        var session = Shell?.Session;
        if (session?.Project is not { } project || session.SelectedTask is not { } task)
        {
            return;
        }

        try
        {
            var pins = await Task.Run(() =>
            {
                var list = StoreClient.LoadPins(project.StorePath, project.Project.Id);
                var pinned = list.Any(pin =>
                    pin.Kind == "task" && pin.ItemId == task.Id);
                return pinned
                    ? StoreClient.UnpinItem(project.StorePath, project.Project.Id, "task", task.Id)
                    : StoreClient.PinItem(project.StorePath, project.Project.Id, "task", task.Id);
            });
            _ = pins;
            await UpdatePinButtonAsync(project, task.Id);
            await (Shell?.ReloadSidebarPinsAsync() ?? Task.CompletedTask);
        }
        catch (Exception error)
        {
            SetSaveStatus(error.Message, error: true);
        }
    }

    // Filled pin for pinned, outline for not. The glyph alone must never carry the state,
    // so the tooltip and accessible name say it too (WCAG 2.2 AA, 1.4.1 Use of Colour).
    private void SetPinLabel(bool pinned)
    {
        var label = pinned ? "Unpin from sidebar" : "Pin to sidebar";
        PinIcon.Glyph = pinned ? "" : "";
        ToolTipService.SetToolTip(PinButton, label);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(PinButton, label);
    }

    private async Task UpdatePinButtonAsync(ProjectNavigationArgs project, string taskId)
    {
        try
        {
            var pins = await Task.Run(() =>
                StoreClient.LoadPins(project.StorePath, project.Project.Id));
            var pinned = pins.Any(pin => pin.Kind == "task" && pin.ItemId == taskId);
            SetPinLabel(pinned);
        }
        catch
        {
            SetPinLabel(false);
        }
    }

    private async void OnSaveClick(object sender, RoutedEventArgs e) => await AutoSaveAsync();

    private async void OnReloadTaskClick(object sender, RoutedEventArgs e)
    {
        var session = Shell?.Session;
        if (session?.Project is not { } project || _loadedTaskId is not { } taskId) return;
        var confirm = DialogChrome.Confirm("Discard unsaved edits?",
            "Reloading replaces your unsaved edits with the current saved work item.", "Discard and reload", destructive: true);
        confirm.XamlRoot = XamlRoot;
        if (await ShellDialogs.ShowAsync(confirm) != ContentDialogResult.Primary) return;
        _autosaveTimer?.Stop();
        var revision = _editRevision;
        await _saveGate.WaitAsync();
        try
        {
            var snapshot = await Task.Run(() => StoreClient.LoadBoard(project.StorePath, project.Project.Id));
            if (_editRevision != revision || session.Project?.Project.Id != project.Project.Id || _loadedTaskId != taskId)
            {
                SetSaveStatus("The work item changed while reloading. Please try again.", error: true);
                return;
            }
            _dirty = false;
            _loadedTaskId = null;
            _baseline = null;
            session.SetInspectorDirty(false);
            session.SetBoard(snapshot);
            session.SelectTask(snapshot.Tasks.FirstOrDefault(task => task.Id == taskId));
            ReloadTaskButton.Visibility = Visibility.Collapsed;
        }
        catch (Exception error) { SetSaveStatus(error.Message, error: true); }
        finally { _saveGate.Release(); }
    }

    private void ShowFacts(TaskSummary task)
    {
        static string When(long millis) => DateTimeOffset.FromUnixTimeMilliseconds(millis).ToLocalTime().ToString("g");
        var facts = $"Created {When(task.CreatedAt)}";
        if (task.CompletedAt is { } done)
        {
            facts += $"\nCompleted {When(done)}";
        }

        TaskFactsText.Text = facts;
        var commit = task.CommitId ?? string.Empty;
        var linked = commit.Length > 0;
        var day = DateTimeOffset.TryParse(task.CommitDate, out var when) ? ", " + when.ToString("d MMM yyyy") : string.Empty;
        CommitText.Text = linked ? $"Commit {commit[..Math.Min(7, commit.Length)]}{day}" : "No commit linked";
        UnlinkCommitItem.IsEnabled = CopyCommitItem.IsEnabled = CommitDetailsItem.IsEnabled = linked;
        AgentRow.Visibility = task.HeldByAgent ? Visibility.Visible : Visibility.Collapsed;
        AgentText.Text = $"Held by {task.Agent} ({task.AgentSession})";
    }

    private async void OnLinkCommitClick(object sender, RoutedEventArgs e)
    {
        var session = Shell?.Session;
        if (session?.Project is not { } project || session.SelectedTask is not { } task)
        {
            return;
        }

        var box = new TextBox { Header = "Commit ID (at least 4 characters)", MaxLength = 64 };
        var error = new InfoBar { Severity = InfoBarSeverity.Error, IsOpen = false };
        var dialog = new ContentDialog
        {
            Title = "Link a Git commit",
            PrimaryButtonText = "Link",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            Content = new StackPanel { Spacing = 8, Children = { box, error } },
            XamlRoot = XamlRoot,
        };
        dialog.PrimaryButtonClick += async (_, args) =>
        {
            var deferral = args.GetDeferral();
            try
            {
                var id = box.Text.Trim();
                await Task.Run(() => StoreClient.SetTaskCommit(project.StorePath, task.Id, id));
            }
            catch (Exception failure)
            {
                args.Cancel = true;
                error.Message = failure.Message;
                error.IsOpen = true;
            }
            finally { deferral.Complete(); }
        };
        if (await ShellDialogs.ShowAsync(dialog) == ContentDialogResult.Primary)
        {
            await ReloadBoardAfterCommitAsync(project, "Commit linked.");
        }
    }

    private async void OnUnlinkCommitClick(object sender, RoutedEventArgs e)
    {
        var session = Shell?.Session;
        if (session?.Project is not { } project || session.SelectedTask is not { } task)
        {
            return;
        }

        try
        {
            await Task.Run(() => StoreClient.SetTaskCommit(project.StorePath, task.Id, null));
            await ReloadBoardAfterCommitAsync(project, "Commit unlinked.");
        }
        catch (Exception failure)
        {
            SetSaveStatus(failure.Message, error: true);
        }
    }

    private async Task ReloadBoardAfterCommitAsync(ProjectNavigationArgs project, string status)
    {
        Shell?.Session.SetBoard(await Task.Run(() => StoreClient.LoadBoard(project.StorePath, project.Project.Id)));
        await _reload;
        SetSaveStatus(status);
        CommitButton.Focus(FocusState.Programmatic);
    }

    private void OnCopyCommitClick(object sender, RoutedEventArgs e)
    {
        if (Shell?.Session.SelectedTask?.CommitId is not { Length: > 0 } id)
        {
            return;
        }

        var data = new Windows.ApplicationModel.DataTransfer.DataPackage();
        data.SetText(id);
        Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(data);
        SetSaveStatus("Copied the full commit ID.");
    }

    private async void OnCommitDetailsClick(object sender, RoutedEventArgs e)
    {
        var session = Shell?.Session;
        if (session?.Project is not { } project || session.SelectedTask?.CommitId is not { Length: > 0 } id)
        {
            return;
        }

        CommitDetails details;
        try
        {
            SetSaveStatus("Reading the commit…");
            details = await Task.Run(() => StoreClient.LoadCommitDetails(project.StorePath, project.Project.Id, id)); // runs git
            SetSaveStatus(string.Empty);
        }
        catch (Exception failure)
        {
            SetSaveStatus(failure.Message, error: true);
            return;
        }

        var text = new TextBox
        {
            Text = details.Text,
            IsReadOnly = true,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.NoWrap,
            FontFamily = new FontFamily("Cascadia Mono"),
            FontSize = 12,
            MinWidth = 520,
            MinHeight = 200,
            MaxHeight = 360,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(text, "Commit details");
        ScrollViewer.SetHorizontalScrollBarVisibility(text, ScrollBarVisibility.Auto);
        ScrollViewer.SetVerticalScrollBarVisibility(text, ScrollBarVisibility.Auto);
        var dialog = new ContentDialog
        {
            Title = $"Commit {details.Id[..Math.Min(7, details.Id.Length)]}",
            CloseButtonText = "Close",
            DefaultButton = ContentDialogButton.Close,
            Content = text,
            XamlRoot = XamlRoot,
        };
        // The core only builds github.com addresses from a validated owner and repository name.
        if (details.GithubUrl is { } url && LinkTargets.IsWeb(url))
        {
            dialog.PrimaryButtonText = "Open on GitHub";
            dialog.PrimaryButtonClick += (_, _) => _ = Windows.System.Launcher.LaunchUriAsync(new Uri(url));
        }

        await ShellDialogs.ShowAsync(dialog);
        CommitButton.Focus(FocusState.Programmatic);
    }

    private async void OnReleaseClick(object sender, RoutedEventArgs e)
    {
        if (Shell is { } shell && shell.Session.SelectedTask is { } task)
        {
            await shell.ReleaseTaskAsync(task);
        }
    }

    private async void OnDoneClick(object sender, RoutedEventArgs e)
    {
        var session = Shell?.Session;
        if (session?.Project is not { } project || session.SelectedTask is not { } task)
        {
            return;
        }

        if (!await FlushSaveIfNeededAsync()) return;
        try
        {
            var snapshot = await Task.Run(() =>
                StoreClient.MarkDone(project.StorePath, project.Project.Id, task.Id));
            session.SetBoard(snapshot);
            session.SelectTask(null);
        }
        catch (Exception error)
        {
            SetSaveStatus(error.Message, error: true);
        }
    }

    private async void OnArchiveClick(object sender, RoutedEventArgs e)
    {
        var session = Shell?.Session;
        if (session?.Project is not { } project || session.SelectedTask is not { } task)
        {
            return;
        }

        if (!await FlushSaveIfNeededAsync()) return;
        try
        {
            var snapshot = await Task.Run(() =>
                StoreClient.ArchiveTask(project.StorePath, project.Project.Id, task.Id));
            session.SetBoard(snapshot);
            session.SelectTask(null);
        }
        catch (Exception error)
        {
            SetSaveStatus(error.Message, error: true);
        }
    }

    private SaveTaskRequest BuildSaveRequest(TaskSummary task)
    {
        var title = InspectorTitleBox.Text.Trim();
        if (title.Length == 0)
        {
            throw new InvalidOperationException("Title cannot be empty.");
        }

        var moveLane = (MoveLaneBox.SelectedItem as ComboBoxItem)?.Tag as string;
        var moduleTag = SelectedComboTag(ModuleBox);
        return new SaveTaskRequest
        {
            Title = title,
            Notes = NotesEditor.Text,
            Priority = SelectedComboTag(PriorityBox) ?? task.Priority,
            Kind = SelectedComboTag(TypeBox) ?? task.Kind,
            ModuleId = string.IsNullOrEmpty(moduleTag) ? null : moduleTag,
            DueDate = DueText,
            ParentId = SelectedComboTag(ParentBox),
            LabelIds = [.. _checklist?.SelectedIds ?? task.LabelIds],
            MoveToLaneId = moveLane is not null && moveLane != task.LaneId ? moveLane : null,
            Expected = _baseline,
        };
    }

    private async Task RestoreAsync(TaskChangeEntry entry)
    {
        var session = Shell?.Session;
        if (session?.Project is not { } project || session.SelectedTask is not { } task)
        {
            return;
        }

        if (!await FlushSaveIfNeededAsync()) return;
        try
        {
            await Task.Run(() => StoreClient.RestoreChange(project.StorePath, entry.Seq));
            session.SetBoard(await Task.Run(() => StoreClient.LoadBoard(project.StorePath, project.Project.Id)));
            await _reload;
            await LoadHistoryAsync(task.Id);
            // The restore is a new edit at the top of History: put focus there, not on a button that is gone.
            if (HistoryHost.Children.OfType<Border>().FirstOrDefault()?.Child is StackPanel { Children: var parts })
            {
                parts.OfType<Button>().FirstOrDefault()?.Focus(FocusState.Programmatic);
            }

            SetSaveStatus($"Restored {HumanizeField(entry.Field)}.");
        }
        catch (Exception error)
        {
            SetSaveStatus(error.Message, error: true);
        }
    }

    private async Task LoadHistoryAsync(string taskId)
    {
        if (Shell?.Session.Project is not { } project)
        {
            return;
        }

        try
        {
            var history = await Task.Run(() =>
                StoreClient.LoadTaskHistory(project.StorePath, taskId));
            HistoryHost.Children.Clear();
            var muted = (Brush)Application.Current.Resources["OpenBoardMutedBrush"];
            var text = (Brush)Application.Current.Resources["OpenBoardPageTextBrush"];
            var entries = history.OrderByDescending(entry => entry.At).ToList();
            if (entries.Count == 0)
            {
                HistoryHost.Children.Add(new TextBlock
                {
                    Text = "No history yet.",
                    Foreground = muted,
                    FontSize = 13,
                    Margin = new Thickness(4, 0, 0, 0),
                });
                return;
            }

            foreach (var entry in entries)
            {
                var when = DateTimeOffset.FromUnixTimeMilliseconds(entry.At).LocalDateTime;
                var detail = string.IsNullOrEmpty(entry.OldValue)
                    ? entry.NewValue
                    : $"{entry.OldValue} → {entry.NewValue}";
                var card = new Border { Style = (Style)Application.Current.Resources["ObPanelStyle"] };
                card.Child = new StackPanel
                {
                    Spacing = 4,
                    Children =
                    {
                        new TextBlock
                        {
                            Text = when.ToString("g"),
                            FontFamily = new FontFamily("Cascadia Mono"),
                            FontSize = 11,
                            Foreground = muted,
                        },
                        new TextBlock
                        {
                            Text = HumanizeField(entry.Field),
                            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                            FontSize = 13,
                            Foreground = text,
                        },
                        new TextBlock
                        {
                            Text = detail,
                            FontSize = 13,
                            Foreground = text,
                            TextWrapping = TextWrapping.WrapWholeWords,
                        },
                    },
                };
                var source = SyncText.HistorySource(entry.Actor, entry.Outcome);
                if (source is not null)
                {
                    ((StackPanel)card.Child).Children.Add(new TextBlock
                    {
                        Text = source,
                        FontSize = 12,
                        Foreground = entry.Outcome is "refused" or "older"
                            ? (Brush)Application.Current.Resources["OpenBoardErrorBrush"]
                            : muted,
                        TextWrapping = TextWrapping.WrapWholeWords,
                    });
                }

                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(
                    card, $"{HumanizeField(entry.Field)}, {detail}, {(source is null ? "" : source + ", ")}{when:g}");
                if (entry.CanRestore)
                {
                    var restore = new Button
                    {
                        Content = "Restore this value",
                        HorizontalAlignment = HorizontalAlignment.Left,
                        Style = (Style)Application.Current.Resources["ObSubtleButtonStyle"],
                    };
                    Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(
                        restore, $"Restore this value: {HumanizeField(entry.Field)}, {when:g}");
                    restore.Click += async (_, _) => await RestoreAsync(entry);
                    ((StackPanel)card.Child).Children.Add(restore);
                }

                HistoryHost.Children.Add(card);
            }
        }
        catch (Exception error)
        {
            SetSaveStatus(error.Message, error: true);
        }
    }

    private void SetSaveStatus(string message, bool saving = false, bool error = false)
    {
        PanelStatus.Text = message;
        PanelStatus.Foreground = error
            ? (Brush)Application.Current.Resources["OpenBoardErrorBrush"]
            : (Brush)Application.Current.Resources["OpenBoardMutedBrush"];
        PanelStatus.FontStyle = saving ? Windows.UI.Text.FontStyle.Italic : Windows.UI.Text.FontStyle.Normal;
        if (error || _dirty)
        {
            SaveButton.Visibility = Visibility.Visible;
        }
        if (error && _dirty) ReloadTaskButton.Visibility = Visibility.Visible;
    }

    private static void SelectComboTag(ComboBox box, string? tag)
    {
        foreach (var item in box.Items)
        {
            if (item is ComboBoxItem combo
                && string.Equals(
                    combo.Tag as string ?? string.Empty,
                    tag ?? string.Empty,
                    StringComparison.OrdinalIgnoreCase))
            {
                box.SelectedItem = combo;
                return;
            }
        }

        if (box.Items.Count > 0)
        {
            box.SelectedIndex = 0;
        }
    }

    private static string? SelectedComboTag(ComboBox box) =>
        (box.SelectedItem as ComboBoxItem)?.Tag as string;

    private static string Humanize(string value) =>
        string.IsNullOrEmpty(value)
            ? "None"
            : char.ToUpperInvariant(value[0]) + value[1..];

    private static string HumanizeField(string field) =>
        field.Replace('_', ' ') switch
        {
            var name when name.Length == 0 => "Change",
            var name => char.ToUpperInvariant(name[0]) + name[1..],
        };

    private static ComboBoxItem Choice(string label, string tag) =>
        new()
        {
            Content = new TextBlock
            {
                Text = label,
                Foreground = (Brush)Application.Current.Resources["OpenBoardPageTextBrush"],
            },
            Tag = tag,
            Foreground = (Brush)Application.Current.Resources["OpenBoardPageTextBrush"],
        };

    private LabelChecklist? _checklist;
    private WrapFlowPanel? _chipHost;

    /// <summary>Assigned labels as chips plus a "+" button whose flyout checks labels on or off and can create one.</summary>
    private void RebuildLabelChoices(ProjectNavigationArgs project, IReadOnlyList<LabelSummary> labels, IReadOnlyList<string> selected)
    {
        var checklist = _checklist = new LabelChecklist(project.StorePath, project.Project.Id, labels, selected);
        checklist.Changed += edited =>
        {
            if (!ReferenceEquals(checklist, _checklist)) return; // a late result for a task we have left
            RefreshLabelChips();
            if (edited) MarkDirty();
        };
        var add = new Button
        {
            // The style's MinHeight is 36, which beats Height = 28 and made this button 28 wide and 36 tall.
            Width = 28,
            Height = 28,
            MinWidth = 28,
            MinHeight = 28,
            Padding = new Thickness(0),
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Content = new FontIcon { FontFamily = ProjectGlyph.FontFamilyResource, Glyph = "", FontSize = 12 },
            Style = (Style)Application.Current.Resources["BoardToolbarButtonStyle"],
            Flyout = _checklist.CreateFlyout(),
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(add, "Add or remove labels");
        ToolTipService.SetToolTip(add, "Add or remove labels");
        _chipHost = new WrapFlowPanel { Gap = 6 };
        _chipHost.Children.Add(add);
        LabelsPanel.Children.Clear();
        LabelsPanel.Children.Add(_chipHost);
        RefreshLabelChips();
    }

    private void RefreshLabelChips()
    {
        if (_chipHost is null || _checklist is null) return;
        while (_chipHost.Children.Count > 1) _chipHost.Children.RemoveAt(0);
        var names = _checklist.SelectedIds
            .Select(id => _checklist.Labels.FirstOrDefault(label => label.Id == id)?.Name)
            .Where(name => !string.IsNullOrEmpty(name))
            .Cast<string>()
            .ToList();
        if (names.Count == 0)
        {
            _chipHost.Children.Insert(0, new TextBlock
            {
                Text = "None",
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = (Brush)Application.Current.Resources["OpenBoardMutedBrush"],
            });
            return;
        }

        for (var i = 0; i < names.Count; i++)
        {
            _chipHost.Children.Insert(i, TaskChrome.CreateLabelChip(names[i]));
        }
    }

    internal void SyncChromeFromShell(ElementTheme windowTheme)
    {
        var project = Shell?.ActiveProject;
        var pageTheme = ObTheme.PageChromeTheme(project, windowTheme);
        RequestedTheme = pageTheme;
        ObChrome.ApplyPageResources(pageTheme);
        StyleTab(TabDetails, TabDetails.IsChecked == true);
        StyleTab(TabHistory, TabHistory.IsChecked == true);
    }
}
