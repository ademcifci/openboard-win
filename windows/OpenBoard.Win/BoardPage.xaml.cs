using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using OpenBoard.Core;
using OpenBoard.Shell;
using OpenBoard_Win.Design;
using Windows.Foundation;
using Windows.System;

namespace OpenBoard_Win;

public sealed partial class BoardPage : Page, IContentPage
{
    private ProjectNavigationArgs? _args;
    private BoardDisplay? _displayCache;
    private string? _displayCacheFor;

    /// <summary>This project's display options, read once until a preference changes (cards ask per card).</summary>
    private BoardDisplay Display
    {
        get
        {
            var id = _args!.Project.Id;
            if (_displayCache is null || _displayCacheFor != id)
            {
                _displayCache = AppPreferences.Board(id);
                _displayCacheFor = id;
            }

            return _displayCache;
        }
    }
    private BoardSnapshot? _board;
    private ProjectContext? _projectContext;
    private TaskSummary? _selectedTask;
    private string? _highlightedTaskId;
    private long _lastDataVersion = -1;
    private double _laneWidth = BoardMetrics.LaneWidth;
    private BoardFilters _filters = new();
    private bool _listView;
    private ElementTheme _pageTheme = ElementTheme.Light;
    internal ElementTheme BoardChromeTheme => _pageTheme;

    internal FrameworkElement BoardPointerHost => _listView ? ListHost : LanesHost;

    internal bool UsesListLayout => _listView;

    internal int VisibleTaskCount => _board is null ? 0 : VisibleTasks(_board).Count();

    public BoardPage()
    {
        InitializeComponent();
        LanesHost.PreviewKeyDown += OnLanesPreviewKeyDown;
        ListHost.PreviewKeyDown += OnLanesPreviewKeyDown;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private MainWindow? Shell => App.MainWindowInstance as MainWindow;

    private void OnLoaded(object sender, Microsoft.UI.Xaml.RoutedEventArgs e)
    {
        if (_chromeAttached)
        {
            RequestBoardLoad(selectInitialTask: !string.IsNullOrEmpty(_args?.SelectedTaskId));
            return;
        }

        _chromeAttached = true;
        RefreshPageTheme();
        ActualThemeChanged += (_, _) => RefreshPageTheme();
        UpdateLaneWidthFromViewport();
        if (Shell is not null)
        {
            Shell.Session.BoardDisplayChanged += OnSessionDisplayChanged;
            Shell.Session.BoardUpdated += OnSessionBoardUpdated;
            Shell.Session.Changed += OnSessionSelectionChanged;
            Shell.Session.StoreWritten += OnStoreWritten;
        }

        AppPreferences.BoardDisplayChanged += OnBoardPreferencesChanged;

        BoardScroll.Tapped += OnBoardBackgroundTapped;
        WireBoardShortcuts();
        ClearTaskSelection();
        RequestBoardLoad(selectInitialTask: true);
    }

    /// <summary>Label/module edits elsewhere change chips without changing the board snapshot's version.</summary>
    private async void OnStoreWritten()
    {
        if (_args is null || _board is null) return;
        try
        {
            var args = _args;
            var context = await Task.Run(() => StoreClient.LoadProjectContext(args.StorePath, args.Project.Id));
            if (_args != args || _board is null) return;
            _projectContext = context;
            PruneStaleFilters(context);
            RenderBoardView(_board);
        }
        catch
        {
            // Best-effort: the board itself still refreshes through the poll.
        }
    }

    private void PruneStaleFilters(ProjectContext context) =>
        Shell?.Session.PruneFilters(
            context.Labels.Select(l => l.Id).ToHashSet(), context.Modules.Select(m => m.Id).ToHashSet());

    private void OnSessionBoardUpdated(BoardSnapshot board)
    {
        // Same version with a focus request waiting: the store poll can draw this board first; draw again to place focus.
        if (_args is null || (board.DataVersion == _lastDataVersion && _pending is null))
        {
            return;
        }

        _board = board;
        _lastDataVersion = board.DataVersion;
        var selectedId = Shell?.Session.SelectedTask?.Id;
        RenderBoardView(board);
        if (!string.IsNullOrEmpty(selectedId))
        {
            var task = board.Tasks.FirstOrDefault(task => task.Id == selectedId);
            if (task is not null)
            {
                _selectedTask = task;
                _highlightedTaskId = task.Id;
                UpdateCardHighlights();
            }
        }
    }

    private void OnSessionDisplayChanged()
    {
        if (Shell?.Session is not { } session || _board is null)
        {
            return;
        }

        ApplySessionDisplay(session);
        RenderBoardView(_board);
    }

    private void ApplySessionDisplay(AppSession session)
    {
        _listView = session.BoardListView;
        _filters = session.Filters;
    }

    private readonly List<TaskSummary> _visibleTaskOrder = [];

    private void OnSessionSelectionChanged()
    {
        var task = Shell?.Session.SelectedTask;
        if (task?.Id == _highlightedTaskId)
        {
            return;
        }

        _selectedTask = task;
        _highlightedTaskId = task?.Id;
        UpdateCardHighlights();
    }

    private void OnBoardBackgroundTapped(object sender, TappedRoutedEventArgs e)
    {
        if (ReferenceEquals(e.OriginalSource, BoardScroll)
            || ReferenceEquals(e.OriginalSource, LanesHost)
            || ReferenceEquals(e.OriginalSource, ListHost))
        {
            ClearTaskSelection();
        }
    }

    private void WireBoardShortcuts()
    {
        var taskNext = new KeyboardAccelerator
        {
            Key = VirtualKey.J,
            Modifiers = VirtualKeyModifiers.Control,
        };
        taskNext.Invoked += (_, _) =>
        {
            MoveTaskSelection(1);
            return;
        };
        KeyboardAccelerators.Add(taskNext);

        var taskPrev = new KeyboardAccelerator
        {
            Key = VirtualKey.J,
            Modifiers = VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift,
        };
        taskPrev.Invoked += (_, _) =>
        {
            MoveTaskSelection(-1);
            return;
        };
        KeyboardAccelerators.Add(taskPrev);
    }

    private void MoveTaskSelection(int delta)
    {
        if (_visibleTaskOrder.Count == 0)
        {
            return;
        }

        var index = _highlightedTaskId is null
            ? (delta > 0 ? 0 : _visibleTaskOrder.Count - 1)
            : _visibleTaskOrder.FindIndex(task => task.Id == _highlightedTaskId);
        if (index < 0)
        {
            index = 0;
        }

        var next = Math.Clamp(index + delta, 0, _visibleTaskOrder.Count - 1);
        var task = _visibleTaskOrder[next];
        SelectTask(task);
        FocusTaskCard(task.Id);
    }

    internal void BringTaskIntoView(string taskId) => FocusTaskCard(taskId);

    private void FocusTaskCard(string taskId)
    {
        foreach (var stack in _laneStacks.Values)
        {
            foreach (var child in stack.Children)
            {
                if (CardBorder(child) is { Tag: TaskSummary task } border && task.Id == taskId)
                {
                    border.StartBringIntoView();
                    return;
                }
            }
        }
    }

    private void RebuildVisibleTaskOrder(BoardSnapshot board)
    {
        _visibleTaskOrder.Clear();
        foreach (var lane in BoardLanes(board))
        {
            foreach (var task in VisibleTasks(board)
                         .Where(item => item.LaneId == lane.Id)
                         .OrderBy(item => item.SortOrder))
            {
                _visibleTaskOrder.Add(task);
            }
        }
    }

    private async Task LoadBoardAndContextAsync(bool selectInitialTask)
    {
        if (_args is null)
        {
            return;
        }

        try
        {
            _projectContext = await Task.Run(() =>
                StoreClient.LoadProjectContext(_args.StorePath, _args.Project.Id));
            PruneStaleFilters(_projectContext);
            await UiThread.InvokeAsync(DispatcherQueue, () => { });
        }
        catch (Exception error)
        {
            ShowBoardStatus(error.Message, error: true);
        }

        await ReloadBoardAsync(selectInitialTask);
    }

    private void OnUnloaded(object sender, Microsoft.UI.Xaml.RoutedEventArgs e)
    {
        BoardScroll.Tapped -= OnBoardBackgroundTapped;
        if (Shell is not null)
        {
            Shell.Session.BoardDisplayChanged -= OnSessionDisplayChanged;
            Shell.Session.BoardUpdated -= OnSessionBoardUpdated;
            Shell.Session.Changed -= OnSessionSelectionChanged;
            Shell.Session.StoreWritten -= OnStoreWritten;
        }

        AppPreferences.BoardDisplayChanged -= OnBoardPreferencesChanged;
    }

    private void OnBoardPreferencesChanged()
    {
        _displayCache = null;
        if (_board is null)
        {
            return;
        }

        UpdateLaneWidthFromViewport();
        RenderBoardView(_board);
    }

    public async Task RunPaletteCommandAsync(string id) => await RunBoardPaletteCommandAsync(id);

    private void OnBoardScrollSizeChanged(object sender, SizeChangedEventArgs e)
    {
        BoardContent.MinHeight = Math.Max(320, BoardScroll.ViewportHeight);
        UpdateLaneWidthFromViewport();
    }

    private void UpdateLaneWidthFromViewport()
    {
        var viewport = BoardScroll.ViewportWidth;
        if (viewport < 100 || double.IsNaN(viewport))
        {
            return;
        }

        var lanes = Math.Max(1, _board is null ? 3 : BoardLanes(_board).Count());
        var spacing = BoardMetrics.LaneSpacing * Math.Max(0, lanes - 1);
        var candidate = (viewport - spacing - 24) / lanes;
        _laneWidth = Math.Clamp(candidate, BoardMetrics.MinLaneWidth, BoardMetrics.LaneWidth);
        if (_board is not null && !_listView)
        {
            RenderLanes(_board);
        }
    }

    private void OnEmptyAddClick(object sender, RoutedEventArgs e) => App.RequestNewTask();

    private async Task ReloadBoardAsync(bool selectInitialTask = false)
    {
        if (_args is null)
        {
            return;
        }

        ShowBoardStatus("Loading board…", error: false);
        try
        {
            var snapshot = await Task.Run(() => StoreClient.LoadBoard(_args.StorePath, _args.Project.Id));
            await UiThread.InvokeAsync(DispatcherQueue, () =>
            {
                ApplyBoard(snapshot, reselect: true);
                if (selectInitialTask && !string.IsNullOrEmpty(_args.SelectedTaskId))
                {
                    var task = snapshot.Tasks.FirstOrDefault(task => task.Id == _args.SelectedTaskId);
                    if (task is not null)
                    {
                        // A task opened from Home/search must not hide behind a remembered filter.
                        if (!VisibleTasks(snapshot).Any(t => t.Id == task.Id))
                        {
                            Shell?.Session.ClearFilters();
                        }

                        SelectTask(task);
                    }

                    _args = new ProjectNavigationArgs
                    {
                        Project = _args.Project,
                        StorePath = _args.StorePath,
                        Tab = ProjectPageTab.Board,
                    };
                }

            });
        }
        catch (Exception error)
        {
            ShowBoardStatus(error.Message, error: true);
        }
    }

    private void ApplyBoard(BoardSnapshot board, bool reselect)
    {
        _board = board;
        _lastDataVersion = board.DataVersion;
        if (Shell?.Session is { } session)
        {
            ApplySessionDisplay(session);
        }

        Shell?.Session.SetBoard(board);
        var selectedId = reselect ? _selectedTask?.Id : null;
        RenderBoardView(board);
        if (!string.IsNullOrEmpty(selectedId))
        {
            var task = board.Tasks.FirstOrDefault(task => task.Id == selectedId);
            if (task is not null)
            {
                SelectTask(task);
            }
        }

        MaybeApplyCapturePrep(board);
    }

    private void MaybeApplyCapturePrep(BoardSnapshot board)
    {
        if (_capturePrepApplied || !CapturePrepEnabled || Shell is null)
        {
            return;
        }

        _capturePrepApplied = true;
        Shell.Session.ClearFilters();
        Shell.Session.SetBoardListView(true);
        ApplySessionDisplay(Shell.Session);
        RenderBoardView(board);
        var first = board.Tasks.OrderBy(task => task.SortOrder).FirstOrDefault();
        if (first is not null)
        {
            SelectTask(first);
        }
    }

    private void ResetFilterToAll() => Shell?.Session.ClearFilters();

    private async Task CreateTaskInLaneAsync(string laneId, string title, bool clearComposer = false, TextBox? laneComposer = null)
    {
        if (_args is null)
        {
            return;
        }

        var trimmed = title.Trim();
        if (trimmed.Length == 0)
        {
            ShowBoardStatus("Enter a task title.", error: true);
            return;
        }

        BeginStoreMutation();
        try
        {
            var storePath = _args.StorePath;
            var projectId = _args.Project.Id;
            var fields = _filters.NewItem();
            var request = new SaveTaskRequest
            {
                Title = trimmed,
                Kind = fields.Kind,
                Priority = fields.Priority,
                ModuleId = fields.ModuleId,
                LabelIds = fields.LabelIds,
            };
            var atTop = AppPreferences.NewTasksAtTop;
            var (created, snapshot) = await Task.Run(() =>
            {
                var task = StoreClient.CreateTaskWithFields(storePath, projectId, laneId, request, atTop);
                return (task, StoreClient.LoadBoard(storePath, projectId));
            });
            await UiThread.InvokeAsync(DispatcherQueue, () =>
            {
                // Hide done and Due soon can't be satisfied by a field: drop the filters rather than lose the new item.
                if (!VisibleTasks(snapshot).Any(task => task.Id == created.Id)) ResetFilterToAll();
                ExpectBoardFocus(BoardFocus.Show, created.Id);
                ApplyBoard(snapshot, reselect: false);
                SelectTask(created);

                if (laneComposer is not null)
                {
                    laneComposer.Text = string.Empty;
                }

                ShowBoardStatus($"Created {created.Label(_args.Project.Key)}.", error: false);
            });
        }
        catch (Exception error)
        {
            ShowBoardStatus(error.Message, error: true);
        }
        finally
        {
            EndStoreMutation();
        }
    }

    private void RenderLanes(BoardSnapshot board, NavFocus? saved = null)
    {
        ClearDragVisuals();
        saved ??= CaptureNavFocus();
        LanesHost.Children.Clear();
        _laneStacks.Clear();
        _navItems.Clear();
        _navLanes.Clear();
        _cellInfo.Clear();
        var laneWidth = _laneWidth;
        var lanes = BoardLanes(board).ToList();
        if (BoardSwimlanes.IsGrouped(ActiveSwimlanes))
        {
            RenderSwimlanes(board, lanes, saved);
            return;
        }

        var laneCount = lanes.Count;
        var laneIndex = -1;
        foreach (var lane in lanes)
        {
            laneIndex++;
            var laneTasks = VisibleTasks(board)
                .Where(task => task.LaneId == lane.Id)
                .OrderBy(task => task.SortOrder)
                .ToList();
            if (Display.DoneLane == DoneLaneState.Collapsed && IsDoneLane(lane))
            {
                var rail = CreateDoneRail(lane, laneTasks.Count, vertical: true);
                AutomationProperties.SetPositionInSet(rail, laneIndex + 1);
                AutomationProperties.SetSizeOfSet(rail, laneCount);
                // Row 1 is the same rail, so Down and the Add-row landing spots stay valid with no cards.
                _navItems[new(laneIndex, 0)] = (rail, null);
                _navItems[new(laneIndex, 1)] = (rail, null);
                _navLanes.Add((lane.Id, []));
                // An empty stack the size of the rail is what a dragged card is dropped on.
                var dropStack = new StackPanel { VerticalAlignment = VerticalAlignment.Stretch, HorizontalAlignment = HorizontalAlignment.Stretch };
                _laneStacks[lane.Id] = dropStack;
                var railGrid = new Grid();
                railGrid.Children.Add(dropStack);
                railGrid.Children.Add(rail);
                LanesHost.Children.Add(new Border
                {
                    Width = 48,
                    Background = ObTheme.Brush(ObTheme.LaneColor(_pageTheme)),
                    CornerRadius = new CornerRadius((int)BoardMetrics.LaneCorner),
                    Child = railGrid,
                });
                continue;
            }

            var headerItem = BuildLaneHeader(lane, laneIndex, laneCount, laneTasks.Select(t => t.Id).ToList(), laneWidth);

            var taskStack = new StackPanel { Spacing = 8, VerticalAlignment = VerticalAlignment.Stretch };
            _laneStacks[lane.Id] = taskStack;
            if (laneTasks.Count == 0)
            {
                // Not a card (see CardBorder), so drag hit-testing skips it.
                var placeholder = new Grid { Height = 56 };
                placeholder.Children.Add(new Microsoft.UI.Xaml.Shapes.Rectangle
                {
                    RadiusX = BoardMetrics.CardCorner,
                    RadiusY = BoardMetrics.CardCorner,
                    Stroke = TryBrush("OpenBoardMutedBrush"),
                    StrokeThickness = 1,
                    StrokeDashArray = [4, 3],
                    Opacity = 0.6,
                });
                placeholder.Children.Add(new TextBlock
                {
                    Text = "Drop tasks here",
                    FontSize = 12,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    Foreground = TryBrush("OpenBoardMutedBrush"),
                });
                taskStack.Children.Add(placeholder);
            }

            for (var i = 0; i < laneTasks.Count; i++)
            {
                var card = CreateTaskCard(laneTasks[i]);
                var cardId = laneTasks[i].Id;
                card.InvokeAction = () => _ = OpenTaskFromKeyboardAsync(cardId);
                _navItems[new(laneIndex, i + 1)] = (card, card.Inner);
                AutomationProperties.SetPositionInSet(card, i + 1);
                AutomationProperties.SetSizeOfSet(card, laneTasks.Count);
                taskStack.Children.Add(card);
            }

            var hiddenDone = HiddenDoneTaskCount(board, lane);
            if (hiddenDone > 0)
            {
                taskStack.Children.Add(new TextBlock
                {
                    Text = $"{hiddenDone} older completed hidden",
                    FontSize = 11,
                    Margin = new Thickness(4, 4, 4, 0),
                    Foreground = TryBrush("OpenBoardMutedBrush"),
                    TextWrapping = TextWrapping.WrapWholeWords,
                });
            }

            var laneId = lane.Id;
            var composer = LaneChrome.BuildComposer(
                laneId,
                async (id, box) => await CreateTaskInLaneAsync(id, box?.Text ?? string.Empty, laneComposer: box));
            var addButton = (Button)composer.Children[0];
            addButton.IsTabStop = false;
            _navItems[new(laneIndex, laneTasks.Count + 1)] = (addButton, null);
            taskStack.Children.Add(composer);

            var laneGrid = new Grid { RowDefinitions = { new RowDefinition { Height = GridLength.Auto }, new RowDefinition() } };
            laneGrid.Children.Add(headerItem);
            Grid.SetRow(taskStack, 1);
            laneGrid.Children.Add(taskStack);
            LanesHost.Children.Add(new Border
            {
                Width = laneWidth,
                Padding = new Thickness(10, 10, 10, 12),
                Background = ObTheme.Brush(ObTheme.LaneColor(_pageTheme)),
                CornerRadius = new CornerRadius((int)BoardMetrics.LaneCorner),
                Child = laneGrid,
            });
        }

        AppendAddLaneColumn();
        RestoreNavFocus(saved);
    }

    /// <summary>A lane's header: status icon, name, count and the Lane actions button, registered as the lane's first nav stop.</summary>
    private BoardFocusItem BuildLaneHeader(LaneSummary lane, int laneIndex, int laneCount, IReadOnlyList<string> taskIds, double laneWidth, int? shownCount = null)
    {
        var count = shownCount ?? taskIds.Count;
        var header = new Grid
        {
            Margin = new Thickness(2, 0, 0, 10),
            ColumnDefinitions = { new ColumnDefinition(), new ColumnDefinition { Width = GridLength.Auto } },
        };
        var titleRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        titleRow.Children.Add(TaskChrome.StatusIcon(lane.Status, 16));
        titleRow.Children.Add(new TextBlock
        {
            Text = lane.Name,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            FontSize = 14,
            MaxWidth = Math.Max(80, laneWidth - 120),
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = TryBrush("OpenBoardPageTextBrush"),
        });
        titleRow.Children.Add(new Border
        {
            MinWidth = 22,
            Height = 20,
            Padding = new Thickness(6, 0, 6, 0),
            CornerRadius = new CornerRadius(10),
            Background = TryBrush("OpenBoardComposerBrush")
                ?? ObTheme.Brush(Windows.UI.Color.FromArgb(40, 60, 50, 90)),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = count.ToString(),
                FontSize = 12,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = TryBrush("OpenBoardMutedBrush"),
            },
        });
        Grid.SetColumn(titleRow, 0);
        header.Children.Add(titleRow);
        var menuButton = new Button
        {
            Width = 28,
            Height = 28,
            Padding = new Thickness(0),
            Content = new FontIcon { FontFamily = ProjectGlyph.FontFamilyResource, Glyph = "", FontSize = 12 },
            Style = (Style)Application.Current.Resources["ObButtonChrome"],
            CornerRadius = new CornerRadius(14),
            Foreground = TryBrush("OpenBoardMutedBrush"),
            VerticalAlignment = VerticalAlignment.Center,
        };
        ToolTipService.SetToolTip(menuButton, "Lane actions");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(menuButton, "Lane actions");
        Grid.SetColumn(menuButton, 1);
        header.Children.Add(menuButton);
        var laneCopy = lane;
        menuButton.IsTabStop = false;
        var headerItem = new BoardFocusItem { Content = header, LaneId = lane.Id, Inner = menuButton, Margin = header.Margin, CornerRadius = new CornerRadius(8) };
        header.Margin = new Thickness(0);
        AutomationProperties.SetName(headerItem, BoardNav.LaneName(lane.Name, count));
        AutomationProperties.SetPositionInSet(headerItem, laneIndex + 1);
        AutomationProperties.SetSizeOfSet(headerItem, laneCount);
        header.DoubleTapped += async (_, _) => await RenameLaneAsync(laneCopy);
        _navItems[new(laneIndex, 0)] = (headerItem, menuButton);
        _navLanes.Add((lane.Id, taskIds));
        AttachLaneHeaderMenu(headerItem, laneCopy);
        AttachLaneHeaderMenu(menuButton, laneCopy);
        menuButton.Click += (_, _) => menuButton.ContextFlyout?.ShowAt(menuButton);
        return headerItem;
    }

    private void AppendAddLaneColumn()
    {
        var column = new StackPanel { Width = _laneWidth, Spacing = 10, VerticalAlignment = VerticalAlignment.Top };
        var form = new StackPanel { Spacing = 10 };
        form.Children.Add(new TextBlock
        {
            Text = "New lane",
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            FontSize = 14,
            Foreground = TryBrush("OpenBoardPageTextBrush"),
        });
        Border? formCard = null;
        Button? reveal = null;
        var nameBox = new TextBox
        {
            PlaceholderText = "Name",
        };
        DialogChrome.StyleField(nameBox);
        var statusBox = new ComboBox
        {
            Header = "Type",
        };
        DialogChrome.StyleCombo(statusBox);
        foreach (var value in new[] { ("To do", "todo"), ("In progress", "doing"), ("Done", "done") })
        {
            statusBox.Items.Add(new ComboBoxItem { Content = value.Item1, Tag = value.Item2 });
        }

        statusBox.SelectedIndex = 1;
        var add = new Button
        {
            Content = "Add lane",
            HorizontalAlignment = HorizontalAlignment.Left,
            Style = (Style)Application.Current.Resources["ObAccentButtonStyle"],
        };
        add.Click += async (_, _) =>
        {
            var status = (statusBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "doing";
            await CreateLaneAsync(nameBox.Text.Trim(), status);
        };
        Ime.OnKeyDown(nameBox, async (_, e) =>
        {
            if (e.Key == VirtualKey.Enter)
            {
                var status = (statusBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "doing";
                await CreateLaneAsync(nameBox.Text.Trim(), status);
            }
            else if (e.Key == VirtualKey.Escape)
            {
                nameBox.Text = string.Empty;
                formCard!.Visibility = Visibility.Collapsed;
                reveal!.Visibility = Visibility.Visible;
                reveal.UpdateLayout();
                reveal.Focus(FocusState.Keyboard); // Esc puts focus back on "Add lane"
            }
        });
        form.Children.Add(nameBox);
        form.Children.Add(statusBox);
        form.Children.Add(add);
        formCard = new Border
        {
            Padding = new Thickness(14),
            Background = TryBrush("OpenBoardComposerBrush"),
            BorderBrush = TryBrush("OpenBoardDividerBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius((int)BoardMetrics.LaneCorner),
            Child = form,
            Visibility = Visibility.Collapsed,
        };
        reveal = new Button
        {
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 7,
                Children =
                {
                    new FontIcon { FontFamily = ProjectGlyph.FontFamilyResource, Glyph = "\ue00d", FontSize = 12 },
                    new TextBlock { Text = "Add lane", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold },
                },
            },
            Padding = new Thickness(12, 8, 12, 8),
            Style = (Style)Application.Current.Resources["ObSubtleButtonStyle"],
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(reveal, "Add lane");
        reveal!.Click += (_, _) =>
        {
            reveal!.Visibility = Visibility.Collapsed;
            formCard!.Visibility = Visibility.Visible;
            nameBox.Focus(FocusState.Programmatic);
        };
        column.Children.Add(reveal!);
        column.Children.Add(formCard!);
        LanesHost.Children.Add(column);
    }

    private void AttachLaneHeaderMenu(UIElement host, LaneSummary lane)
    {
        var flyout = new MenuFlyout();
        TrackMenuOrigin(flyout);
        var rename = new MenuFlyoutItem { Text = "Rename…" };
        rename.Click += async (_, _) => await RenameLaneAsync(lane);
        flyout.Items.Add(rename);
        if (!lane.Status.Equals("backlog", StringComparison.OrdinalIgnoreCase))
        {
            flyout.Items.Add(new MenuFlyoutSeparator());
            var countsAs = new MenuFlyoutSubItem { Text = "Counts as" };
            foreach (var (label, status) in new[] { ("To do", "todo"), ("In progress", "doing"), ("Done", "done") })
            {
                var item = new ToggleMenuFlyoutItem
                {
                    Text = label,
                    Tag = status,
                    IsChecked = lane.Status.Equals(status, StringComparison.OrdinalIgnoreCase),
                };
                item.Click += async (_, _) => await SetLaneStatusAsync(lane.Id, (string)item.Tag!);
                countsAs.Items.Add(item);
            }

            flyout.Items.Add(countsAs);

            flyout.Items.Add(new MenuFlyoutSeparator());
            var moveLeft = new MenuFlyoutItem { Text = "Move left" };
            moveLeft.Click += async (_, _) => await MoveLaneOrderAsync(lane.Id, -1);
            var moveRight = new MenuFlyoutItem { Text = "Move right" };
            moveRight.Click += async (_, _) => await MoveLaneOrderAsync(lane.Id, 1);
            flyout.Items.Add(moveLeft);
            flyout.Items.Add(moveRight);
            var delete = new MenuFlyoutItem { Text = "Delete lane…" };
            delete.Click += async (_, _) => await DeleteLaneAsync(lane);
            flyout.Items.Add(delete);
        }

        host.ContextFlyout = flyout;
    }

    private async Task SetLaneStatusAsync(string laneId, string status)
    {
        if (_args is null)
        {
            return;
        }

        var origin = FocusOrigin();
        try
        {
            BeginStoreMutation();
            var snapshot = await Task.Run(() =>
                StoreClient.SetLaneStatus(_args.StorePath, _args.Project.Id, laneId, status));
            await UiThread.InvokeAsync(DispatcherQueue, () => { ExpectBoardFocus(BoardFocus.Keep, origin: origin); ApplyBoard(snapshot, reselect: false); });
        }
        catch (Exception error)
        {
            ShowBoardStatus(error.Message, error: true);
        }
        finally
        {
            EndStoreMutation();
        }
    }

    private async Task MoveLaneOrderAsync(string laneId, int delta)
    {
        if (_args is null || _board is null)
        {
            return;
        }

        var lanes = _board.Lanes.OrderBy(item => item.SortOrder).ToList();
        var index = lanes.FindIndex(item => item.Id == laneId);
        if (index < 0)
        {
            return;
        }

        var target = index + delta;
        if (target < 0 || target >= lanes.Count)
        {
            return;
        }

        var origin = FocusOrigin();
        try
        {
            BeginStoreMutation();
            var snapshot = await Task.Run(() =>
                StoreClient.MoveLane(_args.StorePath, _args.Project.Id, laneId, (uint)target));
            await UiThread.InvokeAsync(DispatcherQueue, () => { ExpectBoardFocus(BoardFocus.Keep, origin: origin); ApplyBoard(snapshot, reselect: false); });
        }
        catch (Exception error)
        {
            ShowBoardStatus(error.Message, error: true);
        }
        finally
        {
            EndStoreMutation();
        }
    }

    private async Task DeleteLaneAsync(LaneSummary lane)
    {
        if (_args is null || _board is null)
        {
            return;
        }

        var origin = FocusOrigin();
        var fallback = _board.Lanes
            .Where(item => item.Id != lane.Id)
            .OrderBy(item => item.SortOrder)
            .FirstOrDefault();
        if (fallback is null)
        {
            ShowBoardStatus("Cannot delete the only lane.", error: true);
            return;
        }

        var dialog = new ContentDialog
        {
            Title = "Delete lane",
            Content = $"Move tasks from “{lane.Name}” to “{fallback.Name}” and delete the lane?",
            PrimaryButtonText = "Delete",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = XamlRoot,
        };
        if (await ShellDialogs.ShowAsync(dialog) != ContentDialogResult.Primary)
        {
            return;
        }

        try
        {
            BeginStoreMutation();
            var snapshot = await Task.Run(() =>
                StoreClient.DeleteLane(_args.StorePath, _args.Project.Id, lane.Id, fallback.Id));
            await UiThread.InvokeAsync(DispatcherQueue, () => { ExpectBoardFocus(BoardFocus.Keep, origin: origin); ApplyBoard(snapshot, reselect: false); });
        }
        catch (Exception error)
        {
            ShowBoardStatus(error.Message, error: true);
        }
        finally
        {
            EndStoreMutation();
        }
    }

    private async Task CreateLaneAsync(string name, string status = "doing")
    {
        if (_args is null || name.Length == 0)
        {
            return;
        }

        try
        {
            BeginStoreMutation();
            var snapshot = await Task.Run(() =>
                StoreClient.CreateLane(_args.StorePath, _args.Project.Id, name, status));
            await UiThread.InvokeAsync(DispatcherQueue, () =>
            {
                var created = snapshot.Lanes.FirstOrDefault(l => _board is null || _board.Lanes.All(o => o.Id != l.Id));
                if (created is not null) ExpectBoardFocus(BoardFocus.Show, laneId: created.Id);
                ApplyBoard(snapshot, reselect: false);
            });
        }
        catch (Exception error)
        {
            ShowBoardStatus(error.Message, error: true);
        }
        finally
        {
            EndStoreMutation();
        }
    }

    private async Task RenameLaneAsync(LaneSummary lane)
    {
        if (_args is null)
        {
            return;
        }

        var box = new TextBox { Text = lane.Name };
        DialogChrome.StyleField(box);
        box.Header = "Lane name";
        var dialog = new ContentDialog
        {
            Title = "Rename lane",
            Content = DialogChrome.EnsureLabeled(box),
            PrimaryButtonText = "Save",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = XamlRoot,
        };
        var origin = FocusOrigin();
        var result = await ShellDialogs.ShowAsync(dialog);
        if (result != ContentDialogResult.Primary)
        {
            return;
        }

        var name = box.Text.Trim();
        if (name.Length == 0)
        {
            return;
        }

        try
        {
            BeginStoreMutation();
            var snapshot = await Task.Run(() =>
                StoreClient.RenameLane(_args.StorePath, _args.Project.Id, lane.Id, name));
            await UiThread.InvokeAsync(DispatcherQueue, () => { ExpectBoardFocus(BoardFocus.Keep, origin: origin); ApplyBoard(snapshot, reselect: false); });
        }
        catch (Exception error)
        {
            ShowBoardStatus(error.Message, error: true);
        }
        finally
        {
            EndStoreMutation();
        }
    }

    internal string? SelectedTaskId => _selectedTask?.Id;

    internal void SelectTask(TaskSummary task)
    {
        _selectedTask = task;
        _highlightedTaskId = task.Id;
        UpdateCardHighlights();
        Shell?.Session.SelectTask(task);
    }

    internal void ClearTaskSelection()
    {
        _selectedTask = null;
        _highlightedTaskId = null;
        UpdateCardHighlights();
        Shell?.Session.SelectTask(null);
        ShowBoardStatus(string.Empty, error: false);
    }

    internal async Task MarkTaskDoneAsync(TaskSummary task)
    {
        if (_args is not { } args) return;
        var origin = FocusOrigin();
        var inPanel = Shell?.FocusInTaskPanel == true && task.Id == SelectedTaskId;
        if (Shell is { } shell && !await shell.FlushInspectorAsync()) return;

        try
        {
            BeginStoreMutation();
            var snapshot = await Task.Run(() =>
                StoreClient.MarkDone(args.StorePath, args.Project.Id, task.Id));
            await UiThread.InvokeAsync(DispatcherQueue, () =>
            {
                ExpectBoardFocus(BoardFocus.Leave, task.Id, fromPanel: inPanel, origin: origin);
                Shell?.ResetInspectorDirty();
                ClearTaskSelection();
                ApplyBoard(snapshot, reselect: false);
            });
        }
        catch (Exception error)
        {
            ShowBoardStatus(error.Message, error: true);
        }
        finally
        {
            EndStoreMutation();
        }
    }

    private async Task RunBoardPaletteCommandAsync(string id)
    {
        switch (id)
        {
            case "projects":
                (App.MainWindowInstance as MainWindow)?.ShowHome();
                break;
            case "new-task":
                if (App.MainWindowInstance is MainWindow newTaskShell)
                {
                    await newTaskShell.ShowNewTaskDialogAsync();
                }

                break;
            case "archived":
                // One path with the File menu: it also handles Delete for good.
                if (Shell is { } archivedShell)
                {
                    await archivedShell.ShowArchivedTasksForActiveProjectAsync();
                }

                break;
            case "refresh-board":
                await ReloadBoardAsync();
                break;
            case "project-picker":
                if (App.MainWindowInstance is MainWindow shell)
                {
                    await shell.ShowProjectPickerAsync();
                }

                break;
            case "theme":
                if (App.MainWindowInstance is MainWindow themeShell)
                {
                    await themeShell.OpenThemeEditorAsync();
                }

                break;
            case "project-settings":
                if (App.MainWindowInstance is MainWindow settingsShell)
                {
                    await settingsShell.OpenProjectSettingsAsync();
                }

                break;
        }
    }

    private async Task OpenSearchHitAsync(SearchHit hit)
    {
        if (_args is null)
        {
            return;
        }

        if (hit.ProjectId == _args.Project.Id)
        {
            if (hit.TaskId is not null)
            {
                var task = _board?.Tasks.FirstOrDefault(task => task.Id == hit.TaskId);
                if (task is not null)
                {
                    SelectTask(task);
                }
            }

            return;
        }

        var projects = await Task.Run(() => StoreClient.LoadProjects(_args.StorePath));
        var project = projects.FirstOrDefault(project => project.Id == hit.ProjectId);
        if (project is null)
        {
            return;
        }

        (App.MainWindowInstance as MainWindow)?.OpenProject(project, hit.TaskId);
    }

    public void SyncChromeFromShell(ElementTheme windowTheme) => RefreshPageTheme();

    private void RefreshPageTheme()
    {
        if (_args is null)
        {
            return;
        }

        var windowTheme = Shell?.WindowElementTheme ?? ActualTheme;
        _pageTheme = ObTheme.PageChromeTheme(_args.Project, windowTheme);
        RequestedTheme = _pageTheme;
        ObChrome.ApplyPageResources(_pageTheme);
        if (_board is not null)
        {
            RenderBoardView(_board);
        }
    }

    private IEnumerable<TaskSummary> VisibleTasks(BoardSnapshot board)
    {
        var doneLanes = board.Lanes
            .Where(lane => lane.Status.Equals("done", StringComparison.OrdinalIgnoreCase))
            .Select(lane => lane.Id)
            .ToHashSet();
        var today = DateOnly.FromDateTime(DateTime.Today);
        return board.Tasks.Where(task =>
            _filters.Matches(task, doneLanes, today) && PassesDoneWindow(board, task));
    }

    private static bool IsDoneLane(LaneSummary lane) => lane.Status.Equals("done", StringComparison.OrdinalIgnoreCase);

    /// <summary>Ctrl+Shift+D: collapse the Done lane to a rail, or open it again.</summary>
    internal void ToggleDoneLane() => SetDoneLane(BoardDisplay.Toggled(Display.DoneLane));

    private void SetDoneLane(DoneLaneState state)
    {
        if (_args is null) return;
        // Focus follows the lane: onto the rail when it collapses, onto the lane header when it opens.
        if (_board?.Lanes.FirstOrDefault(IsDoneLane) is { } done) ExpectBoardFocus(BoardFocus.Show, laneId: done.Id);
        AppPreferences.UpdateBoard(_args.Project.Id, display => display with { DoneLane = state });
    }

    /// <summary>The Done lane while collapsed: a narrow button that opens it, and still a place to drop a card.</summary>
    private BoardFocusItem CreateDoneRail(LaneSummary lane, int count, bool vertical)
    {
        var name = $"{lane.Name}, {count} work item{(count == 1 ? string.Empty : "s")}, collapsed. Press Enter to expand";
        var content = new StackPanel
        {
            Orientation = vertical ? Orientation.Vertical : Orientation.Horizontal,
            Spacing = vertical ? 10 : 8,
            HorizontalAlignment = vertical ? HorizontalAlignment.Center : HorizontalAlignment.Left,
            VerticalAlignment = vertical ? VerticalAlignment.Top : VerticalAlignment.Center,
            Margin = vertical ? new Thickness(0, 12, 0, 0) : new Thickness(6, 8, 6, 8),
        };
        content.Children.Add(new FontIcon
        {
            FontFamily = ProjectGlyph.FontFamilyResource,
            Glyph = vertical ? "\ue76b" : "\ue70d",
            FontSize = 12,
            Foreground = TryBrush("OpenBoardMutedBrush"),
        });
        content.Children.Add(TaskChrome.StatusIcon(lane.Status, 16));
        if (!vertical)
        {
            content.Children.Add(new TextBlock
            {
                Text = lane.Name,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = TryBrush("OpenBoardPageTextBrush"),
                VerticalAlignment = VerticalAlignment.Center,
            });
        }

        content.Children.Add(new TextBlock
        {
            Text = count.ToString(),
            FontSize = 12,
            Foreground = TryBrush("OpenBoardMutedBrush"),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        });
        var expand = () => SetDoneLane(DoneLaneState.Expanded);
        var rail = new BoardFocusItem
        {
            Content = content,
            LaneId = lane.Id,
            IsRail = true,
            InvokeAction = expand,
            CornerRadius = new CornerRadius(8),
            Background = ObTheme.Brush(Windows.UI.Color.FromArgb(1, 0, 0, 0)), // so a click anywhere on it lands
        };
        AutomationProperties.SetName(rail, name);
        ToolTipService.SetToolTip(rail, $"Expand {lane.Name} (Ctrl+Shift+D)");
        rail.Tapped += (_, _) => expand();
        return rail;
    }

    private IEnumerable<LaneSummary> BoardLanes(BoardSnapshot board)
    {
        IEnumerable<LaneSummary> lanes = board.Lanes.OrderBy(lane => lane.SortOrder);
        if (!Display.ShowBacklog)
        {
            lanes = lanes.Where(lane => !lane.Status.Equals("backlog", StringComparison.OrdinalIgnoreCase));
        }

        return Display.DoneLane == DoneLaneState.Hidden ? lanes.Where(lane => !IsDoneLane(lane)) : lanes;
    }

    private int HiddenDoneTaskCount(BoardSnapshot board, LaneSummary lane)
    {
        if (!lane.Status.Equals("done", StringComparison.OrdinalIgnoreCase))
        {
            return 0;
        }

        var cutoff = Display.DoneCutoffUtcMillis(DateTimeOffset.UtcNow);
        if (cutoff is null)
        {
            return 0;
        }

        return board.Tasks.Count(task =>
            task.LaneId == lane.Id
            && task.CompletedAt is not null
            && task.CompletedAt < cutoff);
    }

    private bool PassesDoneWindow(BoardSnapshot board, TaskSummary task)
    {
        var lane = board.Lanes.FirstOrDefault(lane => lane.Id == task.LaneId);
        if (lane is null || !lane.Status.Equals("done", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var cutoff = Display.DoneCutoffUtcMillis(DateTimeOffset.UtcNow);
        if (cutoff is null)
        {
            return true;
        }

        if (task.CompletedAt is null)
        {
            return true;
        }

        return task.CompletedAt >= cutoff;
    }

    private void RenderBoardView(BoardSnapshot board)
    {
        // Before any Visibility change: collapsing the host that holds focus throws focus away.
        var saved = CaptureNavFocus();
        ShowScopeFilterStatus();
        var visibleCount = VisibleTasks(board).Count();
        UpdateEmptyState(board, visibleCount);
        if (_listView)
        {
            LanesHost.Visibility = Visibility.Collapsed;
            ListHost.Visibility = Visibility.Visible;
            BoardScroll.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
            RenderList(board, saved);
        }
        else
        {
            LanesHost.Visibility = Visibility.Visible;
            ListHost.Visibility = Visibility.Collapsed;
            BoardScroll.HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
            RenderLanes(board, saved);
        }

        RebuildVisibleTaskOrder(board);

        // The scope banner above the board already says how many tasks are in scope, and the empty state says
        // when there are none, so there is nothing to add here.
        ShowBoardStatus(string.Empty, error: false);
    }

    private void UpdateEmptyState(BoardSnapshot board, int visibleCount)
    {
        if (visibleCount > 0 || (!_listView && board.Tasks.Count == 0))
        {
            EmptyState.Visibility = Visibility.Collapsed;
            BoardScroll.Visibility = Visibility.Visible;
            return;
        }

        BoardScroll.Visibility = Visibility.Collapsed;
        EmptyState.Visibility = Visibility.Visible;
        if (board.Tasks.Count == 0)
        {
            EmptyStateTitle.Text = "No work items yet";
            EmptyStateMessage.Text = "Create your first task on this board. You can drag it between lanes later.";
            EmptyStateAddButton.Visibility = Visibility.Visible;
            return;
        }

        var filtered = _filters.IsActive;
        EmptyStateTitle.Text = filtered ? "No tasks match" : "Nothing in view";
        EmptyStateMessage.Text = filtered
            ? "Try different filters or clear them."
            : "All tasks are hidden by the current filter.";
        EmptyStateAddButton.Visibility = filtered ? Visibility.Collapsed : Visibility.Visible;
    }

    private void RenderList(BoardSnapshot board, NavFocus? saved = null)
    {
        ClearDragVisuals();
        saved ??= CaptureNavFocus();
        ListHost.Children.Clear();
        _laneStacks.Clear();
        _navItems.Clear();
        _navLanes.Clear();
        var groups = BoardLanes(board)
            .Select(lane => (lane, tasks: VisibleTasks(board).Where(task => task.LaneId == lane.Id).OrderBy(task => task.SortOrder).ToList()))
            .Where(g => g.tasks.Count > 0)
            .ToList();
        var groupIndex = -1;
        foreach (var (lane, laneTasks) in groups)
        {
            groupIndex++;

            if (Display.DoneLane == DoneLaneState.Collapsed && IsDoneLane(lane))
            {
                var rail = CreateDoneRail(lane, laneTasks.Count, vertical: false);
                AutomationProperties.SetPositionInSet(rail, groupIndex + 1);
                AutomationProperties.SetSizeOfSet(rail, groups.Count);
                _navItems[new(groupIndex, 0)] = (rail, null);
                _navLanes.Add((lane.Id, []));
                // An empty stack under the rail is what a dragged row is dropped on (Done: mark done).
                var dropStack = new StackPanel { VerticalAlignment = VerticalAlignment.Stretch, HorizontalAlignment = HorizontalAlignment.Stretch };
                _laneStacks[lane.Id] = dropStack;
                var railGrid = new Grid();
                railGrid.Children.Add(dropStack);
                railGrid.Children.Add(rail);
                ListHost.Children.Add(railGrid);
                continue;
            }

            // Header and rows share one stack so a drop on the header lands first in that lane (the header is not a card, so hit-testing skips it).
            var taskStack = new StackPanel { Spacing = 8, Margin = new Thickness(0, 0, 0, 4) };
            _laneStacks[lane.Id] = taskStack;

            var laneHeader = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 12, 0, 6) };
            laneHeader.Children.Add(new Border
            {
                Width = 3,
                Height = 14,
                CornerRadius = new CornerRadius(2),
                Background = LaneAccentBrush(lane.Status),
                VerticalAlignment = VerticalAlignment.Center,
            });
            laneHeader.Children.Add(new TextBlock
            {
                Text = lane.Name,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = TryBrush("OpenBoardPageTextBrush"),
                VerticalAlignment = VerticalAlignment.Center,
            });
            laneHeader.Children.Add(new TextBlock
            {
                Text = laneTasks.Count.ToString(),
                FontFamily = new FontFamily("Cascadia Mono"),
                FontSize = 11,
                Foreground = TryBrush("OpenBoardMutedBrush"),
                VerticalAlignment = VerticalAlignment.Center,
            });
            var headerItem = new BoardFocusItem { Content = laneHeader, LaneId = lane.Id, Margin = new Thickness(0, 12, 0, 4), CornerRadius = new CornerRadius(8) };
            laneHeader.Margin = new Thickness(0);
            AutomationProperties.SetName(headerItem, BoardNav.LaneName(lane.Name, laneTasks.Count));
            AutomationProperties.SetPositionInSet(headerItem, groupIndex + 1);
            AutomationProperties.SetSizeOfSet(headerItem, groups.Count);
            _navItems[new(groupIndex, 0)] = (headerItem, null);
            _navLanes.Add((lane.Id, laneTasks.Select(t => t.Id).ToList()));
            taskStack.Children.Add(headerItem);
            for (var i = 0; i < laneTasks.Count; i++)
            {
                var row = CreateListRow(laneTasks[i]);
                var rowId = laneTasks[i].Id;
                row.InvokeAction = () => _ = OpenTaskFromKeyboardAsync(rowId);
                _navItems[new(groupIndex, i + 1)] = (row, row.Inner);
                AutomationProperties.SetPositionInSet(row, i + 1);
                AutomationProperties.SetSizeOfSet(row, laneTasks.Count);
                taskStack.Children.Add(row);
            }

            ListHost.Children.Add(taskStack);
        }

        RestoreNavFocus(saved);
    }

    private void UpdateCardHighlights()
    {
        foreach (var stack in _laneStacks.Values)
        {
            foreach (var child in stack.Children)
            {
                if (CardBorder(child) is { Tag: TaskSummary task } card)
                {
                    StyleTaskCard(card, task.Id == _highlightedTaskId);
                }
            }
        }
    }

    private static Brush? TryBrush(string key) =>
        Application.Current.Resources.TryGetValue(key, out var value) ? value as Brush : null;

    private static Brush LaneAccentBrush(string status)
    {
        var key = status.ToLowerInvariant() switch
        {
            "backlog" => "LaneAccentBacklogBrush",
            "todo" => "LaneAccentTodoBrush",
            "doing" => "LaneAccentDoingBrush",
            "done" => "LaneAccentDoneBrush",
            _ => "LaneAccentTodoBrush",
        };
        return TryBrush(key) ?? new SolidColorBrush(Colors.SteelBlue);
    }

    private void ShowScopeFilterStatus()
    {
        var visibleCount = _board is null ? 0 : VisibleTasks(_board).Count();
        if (!string.IsNullOrEmpty(_filters.ModuleId) && _projectContext is not null)
        {
            var name = _projectContext.Modules.FirstOrDefault(m => m.Id == _filters.ModuleId)?.Name ?? "module";
            ScopeBannerText.Text = visibleCount == 0
                ? $"Module · {name}"
                : $"Module · {name} · {visibleCount} task{(visibleCount == 1 ? "" : "s")}";
            ScopeBanner.Visibility = Visibility.Visible;
            return;
        }

        if (_filters.LabelIds.Count > 0 && _projectContext is not null)
        {
            var name = $"{_filters.LabelIds.Count} labels";
            ScopeBannerText.Text = visibleCount == 0
                ? $"Label · {name}"
                : $"Label · {name} · {visibleCount} task{(visibleCount == 1 ? "" : "s")}";
            ScopeBanner.Visibility = Visibility.Visible;
            return;
        }

        ScopeBanner.Visibility = Visibility.Collapsed;
    }

    private void OnClearScopeClick(object sender, RoutedEventArgs e)
    {
        Shell?.Session.ClearBoardScope();
        _ = Shell?.ReloadSidebarPinsAsync();
        if (_board is not null)
        {
            RenderBoardView(_board);
        }
    }

    private void ShowBoardStatus(string message, bool error)
    {
        BoardStatusText.Text = message;
        BoardStatusPill.Visibility = message.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        BoardStatusText.Foreground = error
            ? new SolidColorBrush(Microsoft.UI.Colors.IndianRed)
            : (TryBrush("OpenBoardMutedBrush") ?? new SolidColorBrush(Microsoft.UI.Colors.Gray));
    }

    /// <summary>Self-test: a status message floats over the board's own row and must not move the lanes.</summary>
    internal void CheckStatusLayout()
    {
        UpdateLayout();
        var before = BoardScroll.ActualHeight;
        ShowBoardStatus("Status layout check", error: false);
        UpdateLayout();
        var after = BoardScroll.ActualHeight;
        var row = Grid.GetRow(BoardStatusPill);
        ShowBoardStatus(string.Empty, error: false);
        if (Math.Abs(before - after) > 0.5)
            throw new InvalidOperationException($"A status message moved the board ({before:0} px to {after:0} px tall).");
        if (row != 1)
            throw new InvalidOperationException("The board status message is not in the board's row, so it can overlap the filter banner.");
    }

    private void BeginStoreMutation() => Shell?.Session.PushDeferRefresh();

    private void EndStoreMutation() => Shell?.Session.PopDeferRefresh();

}
