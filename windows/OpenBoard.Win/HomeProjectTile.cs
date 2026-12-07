using Microsoft.UI.Xaml;

namespace OpenBoard_Win;

public sealed class HomeProjectTile
{
    public HomeProjectTile(string id, string key, string name, string summary, int donePercent, string? icon)
    {
        Id = id;
        Key = key;
        Name = name;
        Summary = summary;
        DonePercent = donePercent;
        RawIcon = icon ?? string.Empty;
        var glyph = ProjectGlyph.TryGlyph(icon);
        Glyph = glyph ?? string.Empty;
        EmojiText = glyph is null && !string.IsNullOrEmpty(icon) ? icon : string.Empty;
    }

    public string Id { get; }
    public string Key { get; }
    public string Name { get; }
    public string Summary { get; }
    public int DonePercent { get; }
    public string RawIcon { get; }
    /// <summary>Segoe Fluent glyph, or empty for custom emoji.</summary>
    public string Glyph { get; }
    /// <summary>Custom emoji text, or empty when a glyph is available.</summary>
    public string EmojiText { get; }
    public bool HasGlyph => !string.IsNullOrEmpty(Glyph);
    public Visibility GlyphVisibility => HasGlyph ? Visibility.Visible : Visibility.Collapsed;
    public Visibility EmojiVisibility => !string.IsNullOrEmpty(EmojiText) ? Visibility.Visible : Visibility.Collapsed;
}
