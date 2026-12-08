using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using OpenBoard_Win.Design;
using Windows.UI;

namespace OpenBoard_Win;

public sealed class SidebarProjectRow
{
    public SidebarProjectRow(
        string id,
        string key,
        string name,
        string icon,
        Brush dotBrush,
        bool isActive,
        bool darkSidebar)
    {
        Id = id;
        Key = key;
        Name = name;
        RawIcon = icon;
        var glyph = ProjectGlyph.TryGlyph(icon);
        Glyph = glyph ?? string.Empty;
        EmojiText = glyph is null && !string.IsNullOrEmpty(icon) ? icon : string.Empty;
        DotBrush = dotBrush;
        IsActive = isActive;
        RowBackground = new SolidColorBrush(isActive
            ? ObTheme.SidebarTintFill(darkSidebar, selected: true)
            : ObTheme.SidebarTintFill(darkSidebar, selected: false));
        RowBorder = new SolidColorBrush(isActive
            ? ObTheme.SidebarTintStroke(darkSidebar)
            : Color.FromArgb(darkSidebar ? (byte)40 : (byte)60, 255, 255, 255));
        NameOpacity = isActive ? 1.0 : 0.88;
    }

    public override string ToString() => $"{Key} {Name}"; // ListViewItem peers name rows from ToString

    public string Id { get; }
    public string Key { get; }
    public string Name { get; }
    public string RawIcon { get; }
    /// <summary>Fluent glyph code, or empty if the icon is a custom emoji.</summary>
    public string Glyph { get; }
    /// <summary>Custom emoji text, or empty if a glyph is available.</summary>
    public string EmojiText { get; }
    public Brush DotBrush { get; }
    public bool IsActive { get; }
    public Brush RowBackground { get; }
    public Brush RowBorder { get; }
    public double NameOpacity { get; }
    public bool HasIcon => !string.IsNullOrEmpty(Glyph) || !string.IsNullOrEmpty(EmojiText);
    public Visibility GlyphVisibility => !string.IsNullOrEmpty(Glyph) ? Visibility.Visible : Visibility.Collapsed;
    public Visibility EmojiVisibility => !string.IsNullOrEmpty(EmojiText) ? Visibility.Visible : Visibility.Collapsed;
    public Visibility DotVisibility => HasIcon ? Visibility.Collapsed : Visibility.Visible;
}
