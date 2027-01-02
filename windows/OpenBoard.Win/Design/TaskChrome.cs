using Microsoft.UI.Xaml;
using OpenBoard.Core;
using OpenBoard.Shell;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.UI;

namespace OpenBoard_Win.Design;

public static class TaskChrome
{
    public static string KindSymbol(string kind) => kind.ToLowerInvariant() switch
    {
        "bug" => "\ue2f0",
        "feature" => "\uf15d",
        "improvement" => "\ue1a7",
        _ => "\ue6e9",
    };

    public static string PriorityLabel(string priority) => priority.ToLowerInvariant() switch
    {
        "urgent" => "Urgent",
        "high" => "High",
        "medium" => "Medium",
        "low" => "Low",
        _ => string.Empty,
    };

    public static FrameworkElement KindIcon(string kind)
    {
        var color = KindColor(kind);
        return new Border
        {
            Width = 18,
            Height = 18,
            CornerRadius = new CornerRadius(5),
            Background = BrushWithAlpha(color, 30),
            Child = new FontIcon
            {
                Glyph = KindSymbol(kind),
                FontFamily = ProjectGlyph.FontFamilyResource,
                FontSize = 10,
                Foreground = new SolidColorBrush(color),
            },
        };
    }

    /// <summary>Lane/state shape so state never relies on color alone: dashed, empty, half, or checked circle.</summary>
    public static FrameworkElement StatusIcon(string status, double size = 16)
    {
        var s = status.ToLowerInvariant();
        var key = s switch { "backlog" => "LaneAccentBacklogBrush", "doing" => "LaneAccentDoingBrush", "done" => "LaneAccentDoneBrush", _ => "LaneAccentTodoBrush" };
        var brush = TryBrush(key) ?? new SolidColorBrush(Microsoft.UI.Colors.Gray);
        var grid = new Grid { Width = size, Height = size, VerticalAlignment = VerticalAlignment.Center };
        var ring = new Ellipse
        {
            Width = size - 1,
            Height = size - 1,
            Stroke = brush,
            StrokeThickness = 1.5,
            Fill = s == "done" ? brush : null,
        };
        if (s == "backlog")
        {
            ring.StrokeDashArray = [2, 2];
        }

        grid.Children.Add(ring);
        if (s == "doing")
        {
            var c = size / 2;
            var r = c - 3.5;
            var figure = new PathFigure { StartPoint = new Windows.Foundation.Point(c, c - r), IsClosed = true };
            figure.Segments.Add(new ArcSegment
            {
                Point = new Windows.Foundation.Point(c, c + r),
                Size = new Windows.Foundation.Size(r, r),
                SweepDirection = SweepDirection.Clockwise,
            });
            var geometry = new PathGeometry();
            geometry.Figures.Add(figure);
            grid.Children.Add(new Microsoft.UI.Xaml.Shapes.Path { Data = geometry, Fill = brush });
        }
        else if (s == "done")
        {
            grid.Children.Add(new FontIcon
            {
                FontFamily = ProjectGlyph.FontFamilyResource,
                Glyph = "",
                FontSize = size * 0.6,
                Foreground = new SolidColorBrush(Microsoft.UI.Colors.White),
            });
        }

        return grid;
    }

    public static Border CreateChip(UIElement content)
    {
        return new Border
        {
            Padding = new Thickness(6, 3, 6, 3),
            MinHeight = 22,
            CornerRadius = new CornerRadius(4),
            Background = TryBrush("OpenBoardComposerBrush")
                ?? new SolidColorBrush(Color.FromArgb(255, 240, 240, 244)),
            BorderBrush = TryBrush("OpenBoardDividerBrush")
                ?? new SolidColorBrush(Color.FromArgb(255, 220, 220, 228)),
            BorderThickness = new Thickness(1),
            Child = content,
        };
    }

    public static Border CreateTextChip(string text, bool muted = true, string? glyph = null)
    {
        var brush = muted
            ? (TryBrush("OpenBoardMutedBrush") ?? new SolidColorBrush(Microsoft.UI.Colors.Gray))
            : (TryBrush("OpenBoardPageTextBrush") ?? new SolidColorBrush(Microsoft.UI.Colors.Black));
        UIElement content = new TextBlock
        {
            Text = text,
            FontSize = 12,
            FontWeight = muted
                ? Microsoft.UI.Text.FontWeights.Normal
                : Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = brush,
            VerticalAlignment = VerticalAlignment.Center,
        };
        if (glyph is not null)
        {
            // An icon next to the words, so the state is never carried by colour alone.
            content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 4,
                Children =
                {
                    new FontIcon { Glyph = glyph, FontFamily = ProjectGlyph.FontFamilyResource, FontSize = 10, Foreground = brush, VerticalAlignment = VerticalAlignment.Center },
                    content,
                },
            };
        }

        return CreateChip(content);
    }

    /// <summary>"Blocked" chip with a lock icon; only informs, never stops anything.</summary>
    public static Border CreateBlockedChip(int blockers)
    {
        var chip = CreateTextChip("Blocked", muted: false, glyph: "");
        var tip = $"Blocked by {blockers} open item{(blockers == 1 ? "" : "s")}";
        ToolTipService.SetToolTip(chip, tip);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(chip, tip);
        return chip;
    }

    /// <summary>"1/2" with a checklist icon; the tooltip and name say what it counts.</summary>
    public static Border CreateSubtasksChip((int Done, int Total) progress)
    {
        var chip = CreateTextChip($"{progress.Done}/{progress.Total}", glyph: "\uf2b0");
        var tip = Subtasks.ProgressText(progress);
        ToolTipService.SetToolTip(chip, tip);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(chip, tip);
        return chip;
    }

    /// <summary>"Agent name" chip for a task an agent holds; only informs.</summary>
    public static Border CreateAgentChip(TaskSummary task)
    {
        var chip = CreateTextChip($"Held: {task.Agent}", muted: false);
        var tip = $"Held by {task.Agent} ({task.AgentSession})";
        ToolTipService.SetToolTip(chip, tip);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(chip, tip);
        return chip;
    }

    public static Border CreateDueChip(string dueDate, bool done)
    {
        var overdue = !done
            && DateOnly.TryParse(dueDate, out var date)
            && date < DateOnly.FromDateTime(DateTime.Today);
        var foreground = overdue
            ? (TryBrush("OpenBoardErrorBrush") ?? new SolidColorBrush(Color.FromArgb(255, 196, 43, 28)))
            : (TryBrush("OpenBoardMutedBrush") ?? new SolidColorBrush(Microsoft.UI.Colors.Gray));
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        panel.Children.Add(new FontIcon
        {
            Glyph = "\ue35e",
            FontFamily = ProjectGlyph.FontFamilyResource,
            FontSize = 10,
            Foreground = foreground,
            VerticalAlignment = VerticalAlignment.Center,
        });
        panel.Children.Add(new TextBlock
        {
            Text = dueDate,
            FontSize = 12,
            Foreground = foreground,
            VerticalAlignment = VerticalAlignment.Center,
        });
        return CreateChip(panel);
    }

    public static Border CreateLabelChip(string text)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5 };
        panel.Children.Add(new Ellipse
        {
            Width = 6,
            Height = 6,
            Fill = TryBrush("OpenBoardMutedBrush") ?? new SolidColorBrush(Microsoft.UI.Colors.Gray),
            VerticalAlignment = VerticalAlignment.Center,
        });
        panel.Children.Add(new TextBlock
        {
            Text = text,
            FontSize = 12,
            Foreground = TryBrush("OpenBoardMutedBrush") ?? new SolidColorBrush(Microsoft.UI.Colors.Gray),
            MaxWidth = 120,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        });
        return CreateChip(panel);
    }

    /// <summary>Priority text with a decorative colour dot; the text carries the meaning.</summary>
    public static Border CreatePriorityChip(string priority, bool done)
    {
        var muted = TryBrush("OpenBoardMutedBrush") ?? new SolidColorBrush(Microsoft.UI.Colors.Gray);
        Brush dot = done ? muted : priority.ToLowerInvariant() switch
        {
            "urgent" => TryBrush("OpenBoardErrorBrush") ?? new SolidColorBrush(Color.FromArgb(255, 196, 43, 28)),
            "high" => new SolidColorBrush(Color.FromArgb(255, 0xE8, 0x59, 0x0C)),
            "medium" => TryBrush("LaneAccentDoingBrush") ?? muted,
            _ => TryBrush("LaneAccentTodoBrush") ?? muted,
        };
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5 };
        panel.Children.Add(new Ellipse { Width = 6, Height = 6, Fill = dot, VerticalAlignment = VerticalAlignment.Center });
        panel.Children.Add(new TextBlock
        {
            Text = PriorityLabel(priority),
            FontSize = 12,
            Foreground = muted,
            VerticalAlignment = VerticalAlignment.Center,
        });
        return CreateChip(panel);
    }

    private static Color KindColor(string kind) => kind.ToLowerInvariant() switch
    {
        "bug" => Color.FromArgb(255, 219, 68, 55),
        "feature" => Color.FromArgb(255, 92, 83, 201),
        "improvement" => Color.FromArgb(255, 34, 139, 94),
        _ => Color.FromArgb(255, 41, 126, 201),
    };

    private static SolidColorBrush BrushWithAlpha(Color color, byte alpha) =>
        new(Color.FromArgb(alpha, color.R, color.G, color.B));

    private static Brush? TryBrush(string key) =>
        Application.Current.Resources.TryGetValue(key, out var value) ? value as Brush : null;
}