using Microsoft.UI.Xaml.Controls;

namespace OpenBoard_Win;

internal static class BoardDisplayMenu
{
    public static MenuFlyout Create()
    {
        var flyout = new MenuFlyout();

        var backlog = new ToggleMenuFlyoutItem
        {
            Text = "Backlog column",
            IsChecked = AppPreferences.ShowBacklogColumn,
        };
        backlog.Click += (_, _) => AppPreferences.ShowBacklogColumn = backlog.IsChecked;
        flyout.Items.Add(backlog);

        flyout.Items.Add(new MenuFlyoutSeparator());

        flyout.Items.Add(new MenuFlyoutSubItem
        {
            Text = "Done lane shows",
            Items =
            {
                DoneWindowItem("Last 7 days", AppPreferences.DoneWindowWeek),
                DoneWindowItem("Last 30 days", AppPreferences.DoneWindowMonth),
                DoneWindowItem("All completed", AppPreferences.DoneWindowAll),
            },
        });

        flyout.Items.Add(new MenuFlyoutSeparator());

        flyout.Items.Add(CardToggle("Task ID", () => AppPreferences.ShowTaskIdOnCards, value =>
            AppPreferences.ShowTaskIdOnCards = value));
        flyout.Items.Add(CardToggle("Priority", () => AppPreferences.ShowPriorityOnCards, value =>
            AppPreferences.ShowPriorityOnCards = value));
        flyout.Items.Add(CardToggle("Due date", () => AppPreferences.ShowDueDateOnCards, value =>
            AppPreferences.ShowDueDateOnCards = value));
        flyout.Items.Add(CardToggle("Labels", () => AppPreferences.ShowLabelsOnCards, value =>
            AppPreferences.ShowLabelsOnCards = value));
        flyout.Items.Add(CardToggle("Module", () => AppPreferences.ShowModuleOnCards, value =>
            AppPreferences.ShowModuleOnCards = value));

        var compact = new ToggleMenuFlyoutItem
        {
            Text = "Compact cards",
            IsChecked = AppPreferences.CompactCardDensity,
        };
        compact.Click += (_, _) => AppPreferences.CompactCardDensity = compact.IsChecked;
        flyout.Items.Add(new MenuFlyoutSeparator());
        flyout.Items.Add(compact);

        return flyout;
    }

    private static MenuFlyoutItem DoneWindowItem(string label, string value)
    {
        var item = new MenuFlyoutItem
        {
            Text = label,
            Icon = AppPreferences.DoneWindow == value
                ? new FontIcon { FontFamily = ProjectGlyph.FontFamilyResource, Glyph = "\ue460" }
                : null,
        };
        item.Click += (_, _) => AppPreferences.DoneWindow = value;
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