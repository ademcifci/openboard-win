using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Automation;
using OpenBoard.Core;
using OpenBoard.Shell;
using OpenBoard_Win.Design;

namespace OpenBoard_Win;

public sealed partial class BoardPage
{
    private BoardFocusItem CreateListRow(TaskSummary task)
    {
        var titleBrush = TryBrush("OpenBoardPageTextBrush")
            ?? new SolidColorBrush(Microsoft.UI.Colors.Black);
        var mutedBrush = TryBrush("OpenBoardMutedBrush")
            ?? new SolidColorBrush(Microsoft.UI.Colors.Gray);
        var laneStatus = _board?.Lanes.FirstOrDefault(l => l.Id == task.LaneId)?.Status ?? string.Empty;
        var done = laneStatus.Equals("done", StringComparison.OrdinalIgnoreCase);

        var grid = new Grid
        {
            ColumnSpacing = 12,
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = GridLength.Auto },
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                new ColumnDefinition { Width = GridLength.Auto },
                new ColumnDefinition { Width = GridLength.Auto },
            },
        };

        Grid.SetColumn(TaskChrome.KindIcon(task.Kind), 0);
        grid.Children.Add(TaskChrome.KindIcon(task.Kind));

        var textCol = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        if (Display.ShowTaskId)
        {
            textCol.Children.Add(new TextBlock
            {
                Text = task.Label(_args!.Project.Key),
                FontFamily = new FontFamily("Cascadia Mono"),
                FontSize = 11,
                Foreground = mutedBrush,
            });
        }

        textCol.Children.Add(new TextBlock
        {
            Tag = CardTitleTag,
            Text = task.Title,
            FontSize = 14,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            TextWrapping = TextWrapping.NoWrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Foreground = done ? mutedBrush : titleBrush,
        });
        Grid.SetColumn(textCol, 1);
        grid.Children.Add(textCol);

        var meta = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
        };
        if (BlockedBy(task) is > 0 and var blockers)
        {
            meta.Children.Add(TaskChrome.CreateBlockedChip(blockers));
        }

        if (task.HeldByAgent)
        {
            meta.Children.Add(TaskChrome.CreateAgentChip(task));
        }

        var priority = Display.ShowPriority ? TaskChrome.PriorityLabel(task.Priority) : string.Empty;
        if (priority.Length > 0)
        {
            meta.Children.Add(TaskChrome.CreatePriorityChip(task.Priority, done));
        }

        if (Display.ShowDueDate && !string.IsNullOrEmpty(task.DueDate))
        {
            meta.Children.Add(TaskChrome.CreateDueChip(task.DueDate, done));
        }

        if (Display.ShowModule)
        {
            var moduleName = ModuleNameForTask(task);
            if (!string.IsNullOrEmpty(moduleName))
            {
                meta.Children.Add(TaskChrome.CreateTextChip(moduleName));
            }
        }

        if (SubtaskProgress(task) is { Total: > 0 } progress)
        {
            meta.Children.Add(TaskChrome.CreateSubtasksChip(progress));
        }

        foreach (var name in (Display.ShowLabels ? LabelNamesForTask(task) : []).Take(2))
        {
            meta.Children.Add(TaskChrome.CreateLabelChip(name));
        }

        Grid.SetColumn(meta, 2);
        grid.Children.Add(meta);

        var menuButton = CreateTaskMenuButton(task);
        menuButton.VerticalAlignment = VerticalAlignment.Center;
        menuButton.IsTabStop = false;
        Grid.SetColumn(menuButton, 3);
        grid.Children.Add(menuButton);

        var pad = Display.Compact ? 10 : 12;
        var border = new Border
        {
            Tag = task,
            Padding = new Thickness(pad, pad - 2, pad, pad - 2),
            CornerRadius = new CornerRadius((int)BoardMetrics.CardCorner),
            Child = grid,
        };
        var selBar = CreateSelectionBar(border, pad);
        Grid.SetColumnSpan(selBar, 4);
        grid.Children.Add(selBar);
        WireTaskCardInteractions(border, task);
        StyleTaskCard(border, task.Id == _highlightedTaskId);
        ToolTipService.SetToolTip(border, $"{task.Label(_args!.Project.Key)} — {task.Title}");
        var item = new BoardFocusItem { Content = border, LaneId = task.LaneId, TaskId = task.Id, Inner = menuButton, CornerRadius = border.CornerRadius };
        item.Restyle = () => StyleTaskCard(border, task.Id == _highlightedTaskId);
        item.IsSelectedItem = task.Id == _highlightedTaskId; // not in the visual tree yet, so StyleTaskCard cannot reach the item
        AutomationProperties.SetName(item, BoardNav.CardName(
            task.Label(_args!.Project.Key), task.Title, TaskChrome.PriorityLabel(task.Priority), task.DueDate,
            LabelNamesForTask(task), BlockedBy(task), SubtaskProgress(task)));
        return item;
    }

    private void WireTaskCardInteractions(Border border, TaskSummary task)
    {
        border.PointerEntered += (_, _) => { HoveredCards.AddOrUpdate(border, border); StyleTaskCard(border, task.Id == _highlightedTaskId); };
        border.PointerExited += (_, _) => { HoveredCards.Remove(border); StyleTaskCard(border, task.Id == _highlightedTaskId); };
        border.PointerCanceled += (_, _) => { HoveredCards.Remove(border); StyleTaskCard(border, task.Id == _highlightedTaskId); };
        border.PointerPressed += OnTaskCardPressed;
        border.PointerMoved += OnTaskCardMoved;
        border.PointerReleased += OnTaskCardReleased;
        border.PointerCanceled += OnTaskCardReleased;
    }
}