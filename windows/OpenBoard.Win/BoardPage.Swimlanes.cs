using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using OpenBoard.Core;
using OpenBoard.Shell;
using OpenBoard_Win.Design;

namespace OpenBoard_Win;

/// <summary>
/// The swimlane board (Settings turns it on, Display picks the grouping): the lane headers across the top, then one
/// row per module, priority or label, each holding one cell per lane. Rows are always shown, empty or not, as upstream
/// does. Keyboard: a lane stays one roving column, its cards listed row by row (see FOCUS.md).
/// </summary>
public sealed partial class BoardPage
{
    private readonly HashSet<string> _collapsedRows = []; // like upstream, collapse is not remembered across sessions
    private readonly Dictionary<string, (string LaneId, SwimlaneRow Row)> _cellInfo = [];
    private static readonly ConditionalWeakTable<Border, SwimlaneRow> CardRows = new();
    private SwimlaneRow? _dragSourceRow;
    private string? _pendingRowFocus;

    private string ActiveSwimlanes => AppPreferences.SwimlanesEnabled ? Display.Swimlanes : BoardSwimlanes.None;

    private static string CellKey(string laneId, string rowKey) => laneId + "\u001f" + rowKey;

    private void RenderSwimlanes(BoardSnapshot board, List<LaneSummary> lanes, NavFocus saved)
    {
        var laneWidth = _laneWidth;
        var rows = BoardSwimlanes.Rows(ActiveSwimlanes, _projectContext?.Labels ?? [], _projectContext?.Modules ?? []);
        var visible = VisibleTasks(board).ToList();
        var byLane = lanes.ToDictionary(lane => lane.Id, lane => visible.Where(task => task.LaneId == lane.Id).OrderBy(task => task.SortOrder).ToList());
        bool IsRail(LaneSummary lane) => Display.DoneLane == DoneLaneState.Collapsed && IsDoneLane(lane);
        IEnumerable<(SwimlaneRow Row, List<TaskSummary> Tasks)> Cells(LaneSummary lane) =>
            rows.Where(row => !_collapsedRows.Contains(row.Key)).Select(row => (row, byLane[lane.Id].Where(task => BoardSwimlanes.Matches(task, row)).ToList()));
        var navCount = lanes.ToDictionary(lane => lane.Id, lane => IsRail(lane) ? 0 : Cells(lane).Sum(cell => cell.Tasks.Count));

        var lanePaint = ObTheme.Brush(ObTheme.LaneColor(_pageTheme));
        var root = new StackPanel { Spacing = 10 };
        var headerRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = BoardMetrics.LaneSpacing };
        var navIds = new Dictionary<string, List<string>>();
        for (var laneIndex = 0; laneIndex < lanes.Count; laneIndex++)
        {
            var lane = lanes[laneIndex];
            var ids = IsRail(lane) ? [] : Cells(lane).SelectMany(cell => cell.Tasks.Select(task => task.Id)).ToList();
            navIds[lane.Id] = ids;
            if (IsRail(lane))
            {
                var rail = CreateDoneRail(lane, byLane[lane.Id].Count, vertical: true);
                AutomationProperties.SetPositionInSet(rail, laneIndex + 1);
                AutomationProperties.SetSizeOfSet(rail, lanes.Count);
                _navItems[new(laneIndex, 0)] = (rail, null);
                _navItems[new(laneIndex, 1)] = (rail, null);
                _navLanes.Add((lane.Id, []));
                headerRow.Children.Add(new Border { Width = 48, MinHeight = 96, Background = lanePaint, CornerRadius = new CornerRadius((int)BoardMetrics.LaneCorner), Child = rail });
                continue;
            }

            var header = BuildLaneHeader(lane, laneIndex, lanes.Count, ids, laneWidth, shownCount: byLane[lane.Id].Count);
            headerRow.Children.Add(new Border
            {
                Width = laneWidth,
                Padding = new Thickness(10, 10, 10, 2),
                Background = lanePaint,
                CornerRadius = new CornerRadius((int)BoardMetrics.LaneCorner),
                Child = header,
            });
        }

        root.Children.Add(headerRow);

        var navRow = lanes.ToDictionary(lane => lane.Id, _ => 1);
        foreach (var row in rows)
        {
            var collapsed = _collapsedRows.Contains(row.Key);
            var count = visible.Count(task => BoardSwimlanes.Matches(task, row));
            var section = new StackPanel { Spacing = 6 };
            section.Children.Add(BuildSwimlaneRowHeader(row, count, collapsed));
            if (!collapsed)
            {
                var cells = new StackPanel { Orientation = Orientation.Horizontal, Spacing = BoardMetrics.LaneSpacing };
                for (var laneIndex = 0; laneIndex < lanes.Count; laneIndex++)
                {
                    var lane = lanes[laneIndex];
                    var cellTasks = byLane[lane.Id].Where(task => BoardSwimlanes.Matches(task, row)).ToList();
                    var stack = new StackPanel { Spacing = 8, MinHeight = 48, VerticalAlignment = VerticalAlignment.Stretch };
                    var key = CellKey(lane.Id, row.Key);
                    _laneStacks[key] = stack;
                    _cellInfo[key] = (lane.Id, row);
                    if (IsRail(lane))
                    {
                        // A drop target only: the card lands in Done and takes this row's value.
                        var railCell = new Grid();
                        railCell.Children.Add(stack);
                        railCell.Children.Add(new TextBlock { Text = cellTasks.Count > 0 ? cellTasks.Count.ToString() : "·", FontSize = 12, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false, Foreground = TryBrush("OpenBoardMutedBrush") });
                        cells.Children.Add(new Border { Width = 48, MinHeight = 64, Background = lanePaint, CornerRadius = new CornerRadius((int)BoardMetrics.LaneCorner), Child = railCell });
                        continue;
                    }

                    if (cellTasks.Count == 0)
                    {
                        // Not a card (see CardBorder), so drag hit-testing skips it.
                        stack.Children.Add(new TextBlock { Text = "Empty", FontSize = 12, Margin = new Thickness(4, 8, 4, 0), Foreground = TryBrush("OpenBoardMutedBrush") });
                    }

                    foreach (var task in cellTasks)
                    {
                        var card = CreateTaskCard(task);
                        var id = task.Id;
                        card.InvokeAction = () => _ = OpenTaskFromKeyboardAsync(id);
                        if (card.Content is Border border) CardRows.AddOrUpdate(border, row);
                        var at = navRow[lane.Id]++;
                        _navItems[new(laneIndex, at)] = (card, card.Inner);
                        AutomationProperties.SetPositionInSet(card, at);
                        AutomationProperties.SetSizeOfSet(card, navCount[lane.Id]);
                        stack.Children.Add(card);
                    }

                    cells.Children.Add(new Border { Width = laneWidth, Padding = new Thickness(10), Background = lanePaint, CornerRadius = new CornerRadius((int)BoardMetrics.LaneCorner), Child = stack });
                }

                section.Children.Add(cells);
            }

            root.Children.Add(section);
        }

        // One "Add work item" per lane under the last row: it is the lane's last stop for the keyboard, as in the plain board.
        var footer = new StackPanel { Orientation = Orientation.Horizontal, Spacing = BoardMetrics.LaneSpacing };
        for (var laneIndex = 0; laneIndex < lanes.Count; laneIndex++)
        {
            var lane = lanes[laneIndex];
            if (IsRail(lane))
            {
                footer.Children.Add(new Border { Width = 48 });
                continue;
            }

            var composer = LaneChrome.BuildComposer(lane.Id, async (id, box) => await CreateTaskInLaneAsync(id, box?.Text ?? string.Empty, laneComposer: box));
            var addButton = (Button)composer.Children[0];
            addButton.IsTabStop = false;
            _navItems[new(laneIndex, navIds[lane.Id].Count + 1)] = (addButton, null);
            composer.Width = laneWidth;
            footer.Children.Add(composer);
        }

        root.Children.Add(footer);
        LanesHost.Children.Add(root);
        AppendAddLaneColumn();
        if (_pendingRowFocus is null)
        {
            RestoreNavFocus(saved);
        }
    }

    private Button BuildSwimlaneRowHeader(SwimlaneRow row, int count, bool collapsed)
    {
        var muted = TryBrush("OpenBoardMutedBrush");
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        content.Children.Add(new FontIcon { FontFamily = ProjectGlyph.FontFamilyResource, Glyph = collapsed ? "\ue76b" : "\ue70d", FontSize = 12, Foreground = muted });
        content.Children.Add(new TextBlock { Text = row.Title, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, FontSize = 13, VerticalAlignment = VerticalAlignment.Center, Foreground = TryBrush("OpenBoardPageTextBrush") });
        content.Children.Add(new TextBlock { Text = count.ToString(), FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Foreground = muted });
        var button = new Button
        {
            Content = content,
            HorizontalAlignment = HorizontalAlignment.Left,
            Style = (Style)Application.Current.Resources["ObSubtleButtonStyle"],
        };
        AutomationProperties.SetName(button, $"{row.Title}, {count} work item{(count == 1 ? "" : "s")}, {(collapsed ? "collapsed" : "expanded")}");
        AutomationProperties.SetHeadingLevel(button, Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level2);
        ToolTipService.SetToolTip(button, collapsed ? "Expand this row" : "Collapse this row");
        button.Click += (_, _) =>
        {
            if (!_collapsedRows.Add(row.Key)) _collapsedRows.Remove(row.Key);
            _pendingRowFocus = row.Key;
            if (_board is not null) RenderBoardView(_board);
        };
        if (_pendingRowFocus == row.Key)
        {
            _pendingRowFocus = null;
            button.Loaded += (_, _) => button.Focus(FocusState.Programmatic); // the click rebuilt the board: focus the header again
        }

        return button;
    }

    /// <summary>Self-test: drops the task on the middle of the target row's cell in its lane, through the same drop resolution as the mouse.</summary>
    internal async Task DropOnRowForTestAsync(string taskId, string laneId, string rowKey)
    {
        await Task.Delay(300);
        LanesHost.UpdateLayout();
        var key = CellKey(laneId, rowKey);
        var stack = _laneStacks[key];
        var centre = stack.TransformToVisual(BoardPointerHost).TransformPoint(new Windows.Foundation.Point(stack.ActualWidth / 2, Math.Max(2, stack.ActualHeight - 2)));
        var drop = ResolveDropTarget(centre) ?? throw new InvalidOperationException($"No drop target at the cell: point {centre}, cell {stack.ActualWidth}x{stack.ActualHeight} at {stack.TransformToVisual(BoardPointerHost).TransformPoint(new Windows.Foundation.Point(0, 0))}, host {BoardPointerHost.ActualWidth}x{BoardPointerHost.ActualHeight}.");
        if (drop.Row?.Key != rowKey || drop.LaneId != laneId) throw new InvalidOperationException($"The drop landed on {drop.Row?.Key} in {drop.LaneId}.");
        var source = CardRows.TryGetValue(CardBorderOf(taskId) ?? throw new InvalidOperationException("The card is not on the board."), out var row) ? row : null;
        var change = BoardSwimlanes.Change(source, drop.Row);
        var snapshot = await Task.Run(() => StoreClient.MoveTaskToSwimlane(_args!.StorePath, taskId, drop.LaneId, drop.Index, change?.Kind, change?.FromId, change?.ToId));
        ApplyBoard(snapshot, reselect: true);
    }

    private Border? CardBorderOf(string taskId) => _laneStacks.Values.SelectMany(stack => stack.Children).Select(CardBorder).OfType<Border>().FirstOrDefault(b => ((TaskSummary)b.Tag).Id == taskId);
}
