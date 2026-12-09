using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace OpenBoard_Win.Design;

/// <summary>A DropDownButton showing "icon + current value" that opens a single-choice menu or custom flyout.</summary>
public sealed class PropertyPicker
{
    private readonly string _name;
    private readonly TextBlock _text = new() { TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 110, VerticalAlignment = VerticalAlignment.Center };
    private readonly StackPanel _content = new() { Orientation = Orientation.Horizontal, Spacing = 8 };
    private readonly List<(string Text, string Tag, Func<FrameworkElement?> Icon, RadioMenuFlyoutItem Item)> _choices = [];

    public PropertyPicker(string name, Func<FrameworkElement?> icon)
    {
        _name = name;
        Button = new DropDownButton { Content = _content, Height = 36, HorizontalContentAlignment = HorizontalAlignment.Left, FocusVisualMargin = new Thickness(-4) };
        var first = icon();
        if (first is not null)
        {
            _content.Children.Add(first);
        }

        _content.Children.Add(_text);
        SetText(name);
    }

    public DropDownButton Button { get; }

    public string? Value { get; private set; }

    public event EventHandler? Changed;

    /// <summary>Single-choice menu. The icon of the selected choice replaces the button icon.</summary>
    public static PropertyPicker Choice(
        string name, IEnumerable<(string Text, string Tag, Func<FrameworkElement?> Icon)> choices, string? selected)
    {
        var picker = new PropertyPicker(name, () => null);
        var menu = new MenuFlyout();
        foreach (var (text, tag, icon) in choices)
        {
            var item = new RadioMenuFlyoutItem { Text = text, GroupName = name, Tag = tag };
            item.Click += (_, _) => picker.Select(tag);
            menu.Items.Add(item);
            picker._choices.Add((text, tag, icon, item));
        }

        picker.Button.Flyout = menu;
        picker.Select(selected, notify: false);
        return picker;
    }

    public static PropertyPicker Custom(string name, FrameworkElement icon, FlyoutBase flyout)
    {
        var picker = new PropertyPicker(name, () => icon) { };
        picker.Button.Flyout = flyout;
        return picker;
    }

    public void Select(string? tag, bool notify = true)
    {
        var choice = _choices.FirstOrDefault(item => item.Tag == (tag ?? string.Empty));
        if (choice.Item is null)
        {
            choice = _choices.FirstOrDefault();
        }

        if (choice.Item is null)
        {
            return;
        }

        Value = choice.Tag;
        choice.Item.IsChecked = true;
        _content.Children.Clear();
        if (choice.Icon() is { } icon)
        {
            _content.Children.Add(icon);
        }

        _content.Children.Add(_text);
        SetText(choice.Text);
        if (notify)
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Replace the shown value (used by Custom pickers such as Labels and Due).</summary>
    public void SetText(string value)
    {
        _text.Text = value;
        AutomationProperties.SetName(Button, $"{_name}: {value}");
        ToolTipService.SetToolTip(Button, $"{_name}: {value}");
    }
}
