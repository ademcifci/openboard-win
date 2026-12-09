using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using OpenBoard_Win.Design;

namespace OpenBoard_Win;

public sealed class IconPickerDialog : ContentDialog
{
    public string? PickedIcon { get; private set; }

    /// <summary>Preset icons: each tuple is (stored value, search name, Fluent glyph).</summary>
    private static readonly (string Value, string Name, string Glyph)[] Icons =
    [
        ("📁", "folder",          ""),
        ("🚀", "rocket launch",   ""),
        ("🎯", "target bullseye", ""),
        ("💡", "idea lightbulb",  ""),
        ("🛠", "tools wrench",    ""),
        ("📱", "phone mobile",    ""),
        ("🌐", "globe web",       ""),
        ("✨", "sparkles star",   ""),
        ("📊", "chart graph",     ""),
        ("🧪", "science flask",   ""),
        ("📝", "notes pen edit",  ""),
        ("🎨", "art palette",     ""),
        ("🏠", "home house",      ""),
        ("⭐", "star favorite",   ""),
        ("🔥", "fire hot",        ""),
        ("📦", "package box",     ""),
        ("🧭", "compass nav",     ""),
        ("💼", "work briefcase",  ""),
        ("🎮", "game controller", ""),
        ("📌", "pin thumbtack",   ""),
        ("🚩", "flag",            ""),
        ("🔖", "bookmark",        ""),
        ("❤️", "heart love",      ""),
        ("⚡", "bolt lightning",  ""),
        ("🔔", "bell notify",     ""),
        ("📅", "calendar date",   ""),
        ("✉️", "envelope mail",   ""),
        ("📄", "file document",   ""),
        ("📚", "book library",    ""),
        ("📷", "camera photo",    ""),
        ("🏷️", "tag label",       ""),
        ("🔑", "key access",      ""),
        ("🔒", "lock secure",     ""),
    ];

    public IconPickerDialog()
    {
        Title = "Pick an icon";
        CloseButtonText = "Cancel";
        Content = CreatePickerContent(icon => { PickedIcon = icon; Hide(); });
    }

    internal static UIElement CreatePickerContent(Action<string> pick)
    {
        var grid = new GridView { SelectionMode = ListViewSelectionMode.Single, IsItemClickEnabled = true };
        var search = new TextBox { Header = "Search icons", PlaceholderText = "Search presets" };
        DialogChrome.StyleField(search);

        void FilterIcons()
        {
            var query = search.Text.Trim();
            grid.Items.Clear();
            foreach (var icon in Icons.Where(item => item.Name.Contains(query, StringComparison.OrdinalIgnoreCase)))
            {
                var button = new Button
                {
                    Width = 44,
                    Height = 44,
                    Padding = new Thickness(0),
                    Content = new FontIcon { Glyph = icon.Glyph, FontSize = 20, FontFamily = ProjectGlyph.FontFamilyResource },
                    Tag = icon.Value,
                    Style = (Style)Application.Current.Resources["BoardToolbarButtonStyle"],
                };
                ToolTipService.SetToolTip(button, icon.Name);
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, icon.Name);
                button.Click += (_, _) => pick(icon.Value);
                grid.Items.Add(button);
            }
        }
        search.TextChanged += (_, _) => FilterIcons();
        FilterIcons();

        var custom = new TextBox { Header = "Emoji", PlaceholderText = "Enter an emoji (Win + .)" };
        DialogChrome.StyleField(custom);
        var useCustom = new Button { Content = "Use emoji" };
        useCustom.Click += (_, _) =>
        {
            var value = custom.Text.Trim();
            if (value.Length == 0) return;
            pick(value);
        };

        var clear = new Button
        {
            Content = "Clear icon",
            HorizontalAlignment = HorizontalAlignment.Left,
            Style = (Style)Application.Current.Resources["BoardToolbarButtonStyle"],
        };
        clear.Click += (_, _) =>
        {
            pick(string.Empty);
        };

        var body = new StackPanel
        {
            Spacing = 10,
            Children =
            {
                DialogChrome.Hint("Choose an icon, or use the Windows emoji picker for a custom one."),
                DialogChrome.EnsureLabeled(search),
                grid,
                DialogChrome.EnsureLabeled(custom),
                useCustom,
                clear,
            },
        };

        return DialogChrome.Scroll(DialogChrome.Panel(body), 420);
    }
}
