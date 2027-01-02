using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using OpenBoard.Core;
using OpenBoard.Shell;
using OpenBoard_Win.Design;
using Windows.UI;
using Windows.Foundation;

namespace OpenBoard_Win;

public sealed partial class BoardPage
{
    private readonly Dictionary<string, StackPanel> _laneStacks = new();
    private TaskSummary? _dragTask;
    private Border? _dragGhost;
    private Point _dragGrabOffset;
    private Point _dragStartHostPoint;

    internal const string SelectionBarTag = "SelectionBar";

    /// <summary>3px accent bar inside the card's left edge (WinUI ListViewItem indicator: 3 wide, radius 1.5, 4px inset), ~55% of the card height.</summary>
    private static Border CreateSelectionBar(Border card, double pad)
    {
        var bar = new Border
        {
            Tag = SelectionBarTag, Width = 3, Height = 16, CornerRadius = new CornerRadius(1.5),
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(4 - pad, 0, 0, 0), IsHitTestVisible = false, Visibility = Visibility.Collapsed,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAccessibilityView(bar, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
        card.SizeChanged += (_, e) => bar.Height = Math.Max(16, Math.Round(e.NewSize.Height * 0.55));
        return bar;
    }

    // Cards under the pointer; a rebuild-safe flag so a restyle (selection, focus) keeps the hover fill.
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Border, object> HoveredCards = new();

    private void StyleTaskCard(Border card, bool selected)
    {
        // Hover is a fill change only (shared token): the stroke, selection bar and focus ring are untouched.
        var fill = ObTheme.Brush(HoveredCards.TryGetValue(card, out _) ? ObTheme.CardFillHover(BoardChromeTheme) : ObTheme.CardFill(BoardChromeTheme));
        var ring = selected && card.Parent is not BoardFocusItem { KeyboardFocused: true }; // keyboard focus ring replaces the selected stroke
        var stroke = ring
            ? (TryBrush("AccentFillColorDefaultBrush") ?? ObTheme.Brush(Color.FromArgb(255, 44, 71, 196)))
            : ObTheme.Brush(ObTheme.CardStroke(BoardChromeTheme));
        card.Background = fill;
        card.BorderBrush = stroke;
        card.BorderThickness = new Thickness(ring ? 2 : 1);
        // Selection bar: stays visible while focused, so selection never depends on the stroke or colour alone.
        if (card.Child is Grid g && g.Children.OfType<Border>().FirstOrDefault(b => b.Tag as string == SelectionBarTag) is { } bar)
        {
            bar.Visibility = selected ? Visibility.Visible : Visibility.Collapsed;
            bar.Background = TryBrush("AccentFillColorDefaultBrush") ?? ObTheme.Brush(Color.FromArgb(255, 44, 71, 196));
        }
        DependencyObject up = card; // the card sits under the item's ContentPresenter, so walk up
        while (up is not null and not BoardFocusItem) up = VisualTreeHelper.GetParent(up);
        if (up is BoardFocusItem owner) owner.IsSelectedItem = selected;
        card.Translation = selected
            ? new System.Numerics.Vector3(0, -1, 6)
            : new System.Numerics.Vector3(0, 0, 2);
    }

    private void EnsureDragGhost(TaskSummary task, Border source)
    {
        _dragGhost ??= new Border
        {
            Width = source.ActualWidth,
            Padding = new Thickness(14, 12, 14, 12),
            Background = TryBrush("CardBackgroundFillColorDefaultBrush")
                ?? new SolidColorBrush(Microsoft.UI.Colors.White),
            BorderBrush = TryBrush("AccentFillColorDefaultBrush")
                ?? new SolidColorBrush(Microsoft.UI.Colors.DodgerBlue),
            BorderThickness = new Thickness(2),
            Opacity = 0.96,
            CornerRadius = new CornerRadius((int)BoardMetrics.CardCorner),
            Child = new TextBlock
            {
                Text = task.Title,
                TextWrapping = TextWrapping.WrapWholeWords,
                MaxWidth = 260,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            },
        };
        CardChrome.ApplyCardDepth(_dragGhost, lifted: true);
        if (!DragCanvas.Children.Contains(_dragGhost))
        {
            DragCanvas.Children.Add(_dragGhost);
        }
    }

    private const string CardTitleTag = "card-title";
    private bool _pressedOnTitle;

    private void OnTaskCardPressed(object sender, PointerRoutedEventArgs e)
    {
        if (sender is not Border { Tag: TaskSummary task } border)
        {
            return;
        }

        // Right and middle clicks do nothing; only the primary button (or a touch or pen contact) selects or drags.
        if (!e.GetCurrentPoint(border).Properties.IsLeftButtonPressed)
        {
            return;
        }

        _pressedOnTitle = e.OriginalSource is FrameworkElement { Tag: CardTitleTag };
        _dragTask = task;
        _dragSourceRow = CardRows.TryGetValue(border, out var sourceRow) ? sourceRow : null;
        if (Shell is not null)
        {
            Shell.Session.DragActive = true;
        }
        var inHost = e.GetCurrentPoint(BoardPointerHost).Position;
        _dragStartHostPoint = inHost;
        var inCard = e.GetCurrentPoint(border).Position;
        _dragGrabOffset = new Point(inCard.X, inCard.Y);
        border.CapturePointer(e.Pointer);
        EnsureDragGhost(task, border);
        PositionDragGhost(inHost);
        border.Opacity = 0;
        e.Handled = true;
    }

    private void OnTaskCardMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_dragTask is null || sender is not Border)
        {
            return;
        }

        var point = e.GetCurrentPoint(BoardPointerHost).Position;
        PositionDragGhost(point);
        MaybeAutoScrollBoard(point);
        e.Handled = true;
    }

    private async void OnTaskCardReleased(object sender, PointerRoutedEventArgs e)
    {
        if (_dragTask is null || _args is null || sender is not Border border)
        {
            return;
        }

        border.ReleasePointerCapture(e.Pointer);
        var point = e.GetCurrentPoint(BoardPointerHost).Position;
        var drop = ResolveDropTarget(point);
        var task = _dragTask;
        var taskId = task.Id;
        var movedFar = Math.Abs(point.X - _dragStartHostPoint.X) + Math.Abs(point.Y - _dragStartHostPoint.Y) > 8;

        if (drop is not null && movedFar)
        {
            border.Visibility = Visibility.Collapsed;
            await GlideGhostAsync(drop.Value.Landing);
            ClearDragVisuals();
            try
            {
                BeginStoreMutation();
                var change = BoardSwimlanes.Change(_dragSourceRow, drop.Value.Row);
                var snapshot = await Task.Run(() => drop.Value.Row is null
                    ? StoreClient.MoveTask(_args.StorePath, taskId, drop.Value.LaneId, drop.Value.Index)
                    : StoreClient.MoveTaskToSwimlane(_args.StorePath, taskId, drop.Value.LaneId, drop.Value.Index, change?.Kind, change?.FromId, change?.ToId));
                await UiThread.InvokeAsync(DispatcherQueue, () =>
                {
                    ApplyBoard(snapshot, reselect: true);
                    ShowBoardStatus("Moved.", error: false);
                });
            }
            catch (Exception error)
            {
                border.Visibility = Visibility.Visible;
                border.Opacity = 1;
                ShowBoardStatus(error.Message, error: true);
            }
            finally
            {
                EndStoreMutation();
            }
        }
        else
        {
            border.Visibility = Visibility.Visible;
            border.Opacity = 1;
            ClearDragVisuals();
            if (!movedFar)
            {
                var rename = _pressedOnTitle && _selectedTask?.Id == task.Id;
                if (_navItems.FirstOrDefault(kv => (kv.Value.Item as BoardFocusItem)?.TaskId == taskId) is { Value.Item: { } clicked } hit)
                {
                    SetRoving(hit.Key);
                    clicked.Focus(FocusState.Pointer);
                }

                SelectTask(task);
                if (AppPreferences.OpenTaskInDialog)
                {
                    if (App.MainWindowInstance is MainWindow shell)
                    {
                        await shell.ShowTaskEditorAsync();
                    }
                }
                else if (rename)
                {
                    Shell?.FocusSelectedTaskTitle();
                }
            }
            else
            {
                ShowBoardStatus("Drop cancelled.", error: false);
            }
        }

        if (Shell is not null)
        {
            Shell.Session.DragActive = false;
        }

        e.Handled = true;
    }

    private void MaybeAutoScrollBoard(Point hostPoint)
    {
        const double edge = 44;
        const double step = 28;
        var inScroll = BoardPointerHost.TransformToVisual(BoardScroll).TransformPoint(hostPoint);
        var vertical = BoardScroll.VerticalOffset;
        var horizontal = BoardScroll.HorizontalOffset;
        if (inScroll.Y < edge)
        {
            BoardScroll.ChangeView(null, Math.Max(0, vertical - step), null, true);
        }
        else if (inScroll.Y > BoardScroll.ViewportHeight - edge)
        {
            BoardScroll.ChangeView(null, vertical + step, null, true);
        }

        if (inScroll.X < edge)
        {
            BoardScroll.ChangeView(Math.Max(0, horizontal - step), null, null, true);
        }
        else if (inScroll.X > BoardScroll.ViewportWidth - edge)
        {
            BoardScroll.ChangeView(horizontal + step, null, null, true);
        }
    }

    private void PositionDragGhost(Point hostPoint)
    {
        if (_dragGhost is null)
        {
            return;
        }

        var topLeftInHost = new Point(hostPoint.X - _dragGrabOffset.X, hostPoint.Y - _dragGrabOffset.Y);
        var onCanvas = BoardPointerHost.TransformToVisual(DragCanvas).TransformPoint(topLeftInHost);
        Canvas.SetLeft(_dragGhost, onCanvas.X);
        Canvas.SetTop(_dragGhost, onCanvas.Y);
    }

    private void ClearDragVisuals()
    {
        _dragTask = null;
        if (Shell is not null)
        {
            Shell.Session.DragActive = false;
        }

        if (_dragGhost is not null)
        {
            DragCanvas.Children.Remove(_dragGhost);
            _dragGhost = null;
        }
    }

    private (string LaneId, uint Index, Point Landing, SwimlaneRow? Row)? ResolveDropTarget(Point point)
    {
        foreach (var (key, stack) in _laneStacks)
        {
            if (!HitTestLane(stack, point, out var index, out var landing, BoardPointerHost))
            {
                continue;
            }

            if (_cellInfo.TryGetValue(key, out var cell))
            {
                // A swimlane cell shows only some of its lane's cards: turn the slot among them into a place in the lane.
                var laneOrder = _board is null ? [] : VisibleTasks(_board).Where(t => t.LaneId == cell.LaneId).OrderBy(t => t.SortOrder).Select(t => t.Id).ToList();
                var cellOrder = stack.Children.Select(CardBorder).OfType<Border>().Select(b => ((TaskSummary)b.Tag).Id).ToList();
                return (cell.LaneId, BoardSwimlanes.LaneIndex(laneOrder, cellOrder, index), landing, cell.Row);
            }

            return (key, index, landing, null);
        }

        return null;
    }

    /// <summary>Self-test: where a drop at the centre of a list group's header, last row or Done rail resolves to ("lane:index"), through the mouse's own hit-test.</summary>
    internal string ListDropForTest(string laneId, string part)
    {
        ListHost.UpdateLayout();
        var stack = _laneStacks[laneId];
        FrameworkElement target = part switch
        {
            "header" => (FrameworkElement)stack.Children[0],
            "row" => (FrameworkElement)stack.Children[^1],
            _ => stack,
        };
        var centre = target.TransformToVisual(BoardPointerHost).TransformPoint(new Point(target.ActualWidth / 2, target.ActualHeight / 2));
        return ResolveDropTarget(centre) is { } drop ? $"{drop.LaneId}:{drop.Index}" : "none";
    }

    private async Task GlideGhostAsync(Point landing)
    {
        if (_dragGhost is null)
        {
            return;
        }

        var target = BoardPointerHost.TransformToVisual(DragCanvas).TransformPoint(landing);
        var startX = Canvas.GetLeft(_dragGhost);
        var startY = Canvas.GetTop(_dragGhost);
        const int steps = 10;
        for (var step = 1; step <= steps; step++)
        {
            var progress = step / (double)steps;
            Canvas.SetLeft(_dragGhost, startX + (target.X - startX) * progress);
            Canvas.SetTop(_dragGhost, startY + (target.Y - startY) * progress);
            await Task.Delay(17);
        }
    }

    private static bool HitTestLane(
        StackPanel laneColumn,
        Point hostPoint,
        out uint index,
        out Point landing,
        FrameworkElement host)
    {
        index = 0;
        landing = new Point();
        var laneTopLeft = laneColumn.TransformToVisual(host).TransformPoint(new Point(0, 0));
        var width = laneColumn.ActualWidth > 1 ? laneColumn.ActualWidth : 320;
        var laneRect = new Rect(laneTopLeft.X, laneTopLeft.Y, width, laneColumn.ActualHeight);
        if (!laneRect.Contains(hostPoint))
        {
            return false;
        }

        uint slot = 0;
        double landingY = laneTopLeft.Y + 12;
        foreach (var child in laneColumn.Children)
        {
            if (CardBorder(child) is not { } card)
            {
                continue;
            }

            var cardTop = card.TransformToVisual(host).TransformPoint(new Point(0, 0));
            var midY = cardTop.Y + card.ActualHeight / 2;
            if (hostPoint.Y < midY)
            {
                index = slot;
                landing = new Point(cardTop.X, cardTop.Y);
                return true;
            }

            slot++;
            landingY = cardTop.Y + card.ActualHeight + 8;
        }

        index = slot;
        landing = new Point(laneTopLeft.X + 12, landingY);
        return true;
    }

    private StackPanel BuildCardContent(TaskSummary task)
    {
        var titleBrush = TryBrush("OpenBoardPageTextBrush")
            ?? new SolidColorBrush(Microsoft.UI.Colors.Black);
        var mutedBrush = TryBrush("OpenBoardMutedBrush")
            ?? new SolidColorBrush(Microsoft.UI.Colors.Gray);
        var laneStatus = _board?.Lanes.FirstOrDefault(l => l.Id == task.LaneId)?.Status ?? string.Empty;
        var done = laneStatus.Equals("done", StringComparison.OrdinalIgnoreCase);
        var panel = new StackPanel { Spacing = Display.Compact ? 5 : 8 };

        if (Display.ShowTaskId)
        {
            var idRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            idRow.Children.Add(TaskChrome.KindIcon(task.Kind));
            idRow.Children.Add(new TextBlock
            {
                Text = task.Label(_args!.Project.Key),
                FontSize = 12,
                Foreground = mutedBrush,
                VerticalAlignment = VerticalAlignment.Center,
            });
            panel.Children.Add(idRow);
        }
        else
        {
            panel.Children.Add(TaskChrome.KindIcon(task.Kind));
        }

        panel.Children.Add(new TextBlock
        {
            Tag = CardTitleTag,
            Text = task.Title,
            FontSize = 14,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            TextWrapping = TextWrapping.WrapWholeWords,
            Foreground = done ? mutedBrush : titleBrush,
            Opacity = done ? 0.85 : 1,
        });

        var chips = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        if (BlockedBy(task) is > 0 and var blockers)
        {
            chips.Children.Add(TaskChrome.CreateBlockedChip(blockers)); // first, so it is the last chip to be clipped
        }

        if (task.HeldByAgent)
        {
            chips.Children.Add(TaskChrome.CreateAgentChip(task));
        }

        if (SubtaskProgress(task) is { Total: > 0 } progress)
        {
            chips.Children.Add(TaskChrome.CreateSubtasksChip(progress));
        }

        var priority = Display.ShowPriority ? TaskChrome.PriorityLabel(task.Priority) : string.Empty;
        if (priority.Length > 0)
        {
            chips.Children.Add(TaskChrome.CreatePriorityChip(task.Priority, done));
        }

        if (Display.ShowDueDate && !string.IsNullOrEmpty(task.DueDate))
        {
            chips.Children.Add(TaskChrome.CreateDueChip(task.DueDate, done));
        }

        if (Display.ShowModule)
        {
            var moduleName = ModuleNameForTask(task);
            if (!string.IsNullOrEmpty(moduleName))
            {
                chips.Children.Add(TaskChrome.CreateTextChip(moduleName));
            }
        }

        var labelNames = Display.ShowLabels ? LabelNamesForTask(task) : [];
        foreach (var name in labelNames.Take(2))
        {
            chips.Children.Add(TaskChrome.CreateLabelChip(name));
        }

        if (labelNames.Count > 2)
        {
            chips.Children.Add(TaskChrome.CreateTextChip($"{labelNames.Count} labels"));
        }

        if (chips.Children.Count > 0)
        {
            panel.Children.Add(chips);
        }

        return panel;
    }

    private int BlockedBy(TaskSummary task) => _board?.Blocked.GetValueOrDefault(task.Id) ?? 0;

    private (int Done, int Total) SubtaskProgress(TaskSummary task) =>
        _board is null ? default : Subtasks.Progress(_board.Tasks, task.Id);

    private string? ModuleNameForTask(TaskSummary task)
    {
        if (_projectContext is null || string.IsNullOrEmpty(task.ModuleId))
        {
            return null;
        }

        return _projectContext.Modules.FirstOrDefault(module => module.Id == task.ModuleId)?.Name;
    }

    private List<string> LabelNamesForTask(TaskSummary task)
    {
        if (_projectContext is null || task.LabelIds.Count == 0)
        {
            return [];
        }

        return task.LabelIds
            .Select(id => _projectContext.Labels.FirstOrDefault(label => label.Id == id)?.Name)
            .Where(name => !string.IsNullOrEmpty(name))
            .Cast<string>()
            .Take(3)
            .ToList();
    }

    /// <summary>The card Border of a lane child: a bare list-row Border, or a board card's BoardFocusItem content.</summary>
    internal static Border? CardBorder(UIElement c) => c switch
    {
        Border { Tag: TaskSummary } b => b,
        BoardFocusItem { Content: Border { Tag: TaskSummary } b } => b,
        _ => null,
    };

    private BoardFocusItem CreateTaskCard(TaskSummary task)
    {
        var pad = Display.Compact ? 10 : 14;
        var border = new Border
        {
            Tag = task,
            Padding = new Thickness(pad, pad - 2, pad, pad - 2),
            Margin = new Thickness(0),
            CornerRadius = new CornerRadius((int)BoardMetrics.CardCorner),
        };
        var menuButton = CreateTaskMenuButton(task);
        menuButton.HorizontalAlignment = HorizontalAlignment.Right;
        menuButton.VerticalAlignment = VerticalAlignment.Top;
        menuButton.Margin = new Thickness(0, -6, -8, 0);
        menuButton.IsTabStop = false;
        border.Child = new Grid { Children = { BuildCardContent(task), menuButton, CreateSelectionBar(border, pad) } };
        StyleTaskCard(border, task.Id == _highlightedTaskId);
        WireTaskCardInteractions(border, task);
        var item = new BoardFocusItem { Content = border, LaneId = task.LaneId, TaskId = task.Id, Inner = menuButton, CornerRadius = new CornerRadius((int)BoardMetrics.CardCorner) };
        item.Restyle = () => StyleTaskCard(border, task.Id == _highlightedTaskId);
        item.IsSelectedItem = task.Id == _highlightedTaskId; // not in the visual tree yet, so StyleTaskCard cannot reach the item
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(item, BoardNav.CardName(
            task.Label(_args!.Project.Key), task.Title, TaskChrome.PriorityLabel(task.Priority), task.DueDate,
            LabelNamesForTask(task), BlockedBy(task), SubtaskProgress(task)));
        return item;
    }
}