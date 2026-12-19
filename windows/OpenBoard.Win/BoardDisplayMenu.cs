using Microsoft.UI.Xaml.Controls;
using OpenBoard.Shell;

namespace OpenBoard_Win;

internal static class BoardDisplayMenu
{
    public static MenuFlyout Create(string projectId)
    {
        var flyout = new MenuFlyout();

        var backlog = new ToggleMenuFlyoutItem
        {
            Text = "Backlog column",
            IsChecked = AppPreferences.Board(projectId).ShowBacklog,
        };
        backlog.Click += (_, _) => Change(projectId, display => display with { ShowBacklog = backlog.IsChecked });
        flyout.Items.Add(backlog);

        flyout.Items.Add(new MenuFlyoutSeparator());

        flyout.Items.Add(new MenuFlyoutSubItem
        {
            Text = "Done lane shows",
            Items =
            {
                DoneWindowItem(projectId, "Last 7 days", BoardDisplay.DoneWeek),
                DoneWindowItem(projectId, "Last 30 days", BoardDisplay.DoneMonth),
                DoneWindowItem(projectId, "All completed", BoardDisplay.DoneAll),
            },
        });

        flyout.Items.Add(new MenuFlyoutSubItem
        {
            Text = "Done lane",
            Items =
            {
                DoneLaneItem(projectId, "Expanded", DoneLaneState.Expanded),
                DoneLaneItem(projectId, "Collapsed to a rail", DoneLaneState.Collapsed),
                DoneLaneItem(projectId, "Hidden", DoneLaneState.Hidden),
            },
        });

        if (AppPreferences.SwimlanesEnabled)
        {
            flyout.Items.Add(new MenuFlyoutSubItem
            {
                Text = "Swimlanes",
                Items =
                {
                    SwimlaneItem(projectId, "None", BoardSwimlanes.None),
                    SwimlaneItem(projectId, "Module", BoardSwimlanes.Module),
                    SwimlaneItem(projectId, "Priority", BoardSwimlanes.Priority),
                    SwimlaneItem(projectId, "Label", BoardSwimlanes.Label),
                },
            });
        }

        flyout.Items.Add(new MenuFlyoutSeparator());

        flyout.Items.Add(CardToggle("Task ID", () => AppPreferences.Board(projectId).ShowTaskId, value =>
            Change(projectId, display => display with { ShowTaskId = value })));
        flyout.Items.Add(CardToggle("Priority", () => AppPreferences.Board(projectId).ShowPriority, value =>
            Change(projectId, display => display with { ShowPriority = value })));
        flyout.Items.Add(CardToggle("Due date", () => AppPreferences.Board(projectId).ShowDueDate, value =>
            Change(projectId, display => display with { ShowDueDate = value })));
        flyout.Items.Add(CardToggle("Labels", () => AppPreferences.Board(projectId).ShowLabels, value =>
            Change(projectId, display => display with { ShowLabels = value })));
        flyout.Items.Add(CardToggle("Module", () => AppPreferences.Board(projectId).ShowModule, value =>
            Change(projectId, display => display with { ShowModule = value })));

        var compact = new ToggleMenuFlyoutItem
        {
            Text = "Compact cards",
            IsChecked = AppPreferences.Board(projectId).Compact,
        };
        compact.Click += (_, _) => Change(projectId, display => display with { Compact = compact.IsChecked });
        flyout.Items.Add(new MenuFlyoutSeparator());
        flyout.Items.Add(compact);

        return flyout;
    }

    private static void Change(string projectId, Func<BoardDisplay, BoardDisplay> change) =>
        AppPreferences.UpdateBoard(projectId, change);

    private static MenuFlyoutItem DoneLaneItem(string projectId, string label, DoneLaneState state)
    {
        var item = new MenuFlyoutItem
        {
            Text = label,
            Icon = AppPreferences.Board(projectId).DoneLane == state
                ? new FontIcon { FontFamily = ProjectGlyph.FontFamilyResource, Glyph = "\ue460" }
                : null,
        };
        item.Click += (_, _) => Change(projectId, display => display with { DoneLane = state });
        return item;
    }

    private static MenuFlyoutItem SwimlaneItem(string projectId, string label, string value)
    {
        var item = new MenuFlyoutItem
        {
            Text = label,
            Icon = AppPreferences.Board(projectId).Swimlanes == value
                ? new FontIcon { FontFamily = ProjectGlyph.FontFamilyResource, Glyph = "\ue460" }
                : null,
        };
        item.Click += (_, _) => Change(projectId, display => display with { Swimlanes = value });
        return item;
    }

    private static MenuFlyoutItem DoneWindowItem(string projectId, string label, string value)
    {
        var item = new MenuFlyoutItem
        {
            Text = label,
            Icon = AppPreferences.Board(projectId).DoneWindow == value
                ? new FontIcon { FontFamily = ProjectGlyph.FontFamilyResource, Glyph = "\ue460" }
                : null,
        };
        item.Click += (_, _) => Change(projectId, display => display with { DoneWindow = value });
        return item;
    }

    private static ToggleMenuFlyoutItem CardToggle(
        string label,
        Func<bool> read,
        Action<bool> write)
    {
        var item = new ToggleMenuFlyoutItem { Text = label, IsChecked = read() };
        item.Click += (_, _) => write(item.IsChecked);
        return item;
    }
}