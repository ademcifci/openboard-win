using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace OpenBoard_Win.Design;

public static class LaneChrome
{
    public static StackPanel BuildComposer(
        string laneId,
        Func<string, TextBox?, Task> onAdd)
    {
        var host = new StackPanel
        {
            Spacing = 6,
            Margin = new Thickness(0, 6, 0, 0),
        };
        Button? add = null;
        var box = new TextBox
        {
            PlaceholderText = "Work item title",
            Style = (Style)Application.Current.Resources["OpenBoardFieldStyle"],
            Visibility = Visibility.Collapsed,
        };
        Ime.OnKeyDown(box, async (_, e) =>
        {
            if (e.Key == Windows.System.VirtualKey.Enter)
            {
                await onAdd(laneId, box);
            }
            else if (e.Key == Windows.System.VirtualKey.Escape)
            {
                box.Text = string.Empty;
                box.Visibility = Visibility.Collapsed;
                add!.Visibility = Visibility.Visible;
                add.UpdateLayout();
                add.Focus(FocusState.Keyboard); // Esc puts focus back on the button that opened the composer
            }
        });
        add = new Button
        {
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                Children =
                {
                    new FontIcon { FontFamily = ProjectGlyph.FontFamilyResource, Glyph = "\ue00d", FontSize = 11 },
                    new TextBlock { Text = "Add work item" },
                },
            },
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(8, 6, 8, 6),
            CornerRadius = new CornerRadius(7),
            Style = (Style)Application.Current.Resources["ObSubtleButtonStyle"],
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(add, "Add work item");
        add.Click += (_, _) =>
        {
            add.Visibility = Visibility.Collapsed;
            box.Visibility = Visibility.Visible;
            box.Focus(FocusState.Programmatic);
        };
        host.Children.Add(add);
        host.Children.Add(box);
        return host;
    }
}