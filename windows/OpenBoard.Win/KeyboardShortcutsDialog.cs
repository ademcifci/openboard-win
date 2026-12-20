using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using OpenBoard.Shell;
using OpenBoard_Win.Design;

namespace OpenBoard_Win;

/// <summary>Read-only list of every shortcut, one group at a time, from <see cref="ShellShortcuts"/>.</summary>
public sealed class KeyboardShortcutsDialog : ContentDialog
{
    public KeyboardShortcutsDialog()
    {
        Title = "Keyboard shortcuts";
        CloseButtonText = "Close";
        DefaultButton = ContentDialogButton.Close;

        var body = new StackPanel { Spacing = 8 };
        ListView? first = null;
        foreach (var group in ShellShortcuts.All.GroupBy(s => s.Group))
        {
            var heading = DialogChrome.Section(group.Key);
            AutomationProperties.SetHeadingLevel(heading, AutomationHeadingLevel.Level2);
            var list = new ListView { SelectionMode = ListViewSelectionMode.None, IsItemClickEnabled = false };
            AutomationProperties.SetName(list, group.Key);
            foreach (var shortcut in group)
            {
                var row = new Grid { ColumnSpacing = 16 };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var action = new TextBlock { Text = shortcut.Action, TextWrapping = TextWrapping.WrapWholeWords };
                var keys = DialogChrome.Hint(shortcut.Keys);
                Grid.SetColumn(keys, 1);
                row.Children.Add(action);
                row.Children.Add(keys);
                var item = new ListViewItem { Content = row };
                AutomationProperties.SetName(item, $"{shortcut.Action}, {shortcut.Keys}");
                list.Items.Add(item);
            }

            first ??= list;
            body.Children.Add(heading);
            body.Children.Add(list);
        }

        Content = DialogChrome.Scroll(body, 410);
        Opened += (_, _) => first?.Focus(FocusState.Programmatic);
    }
}
