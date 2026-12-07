using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace OpenBoard_Win;

/// <summary>
/// Maps project icon values (SF Symbol names from the Mac app, preset names, or raw emoji)
/// to Segoe Fluent Icons glyphs.  When the stored value is a user-typed emoji that has no
/// glyph mapping, <see cref="TryGlyph"/> returns null and callers fall back to a TextBlock.
/// </summary>
public static class ProjectGlyph
{
    /// <summary>Segoe Fluent Icon glyph codes keyed by SF Symbol name, preset name, or emoji.</summary>
    private static readonly Dictionary<string, string> GlyphMap = new(StringComparer.Ordinal)
    {
        // SF Symbol names from the Mac reference app
        ["star.fill"]            = "",
        ["bookmark.fill"]        = "",
        ["heart.fill"]           = "",
        ["flag.fill"]            = "",
        ["bolt.fill"]            = "",
        ["bell.fill"]            = "",
        ["lightbulb.fill"]       = "",
        ["folder.fill"]          = "",
        ["calendar"]             = "",
        ["envelope.fill"]        = "",
        ["doc.fill"]             = "",
        ["book.fill"]            = "",
        ["house.fill"]           = "",
        ["briefcase.fill"]       = "",
        ["camera.fill"]          = "",
        ["gamecontroller.fill"]  = "",
        ["chart.bar.fill"]       = "",
        ["flame.fill"]           = "",
        ["tag.fill"]             = "",
        ["key.fill"]             = "",
        ["lock.fill"]            = "",
        ["target"]               = "",

        // Emoji presets from the icon picker → same glyph
        ["📁"] = "",
        ["🚀"] = "",   // bolt/launch
        ["🎯"] = "",
        ["💡"] = "",
        ["🛠"] = "",   // wrench
        ["📱"] = "",
        ["🌐"] = "",
        ["✨"] = "",   // star
        ["📊"] = "",
        ["🧪"] = "",   // beaker-ish
        ["📝"] = "",   // edit
        ["🎨"] = "",   // color
        ["🏠"] = "",
        ["⭐"] = "",
        ["🔥"] = "",
        ["📦"] = "",   // package/box
        ["🧭"] = "",   // globe
        ["💼"] = "",
        ["🎮"] = "",
        ["📌"] = "",   // pin
        ["🚩"] = "",   // flag
        ["🔖"] = "",
        ["❤️"] = "",
        ["⚡"] = "",
        ["🔔"] = "",
        ["📅"] = "",
        ["✉️"] = "",
        ["📄"] = "",
        ["📚"] = "",
        ["📷"] = "",
        ["🏷️"] = "",
        ["🔑"] = "",
        ["🔒"] = "",
    };

    /// <summary>Default glyph when no icon is set (folder).</summary>
    private const string DefaultGlyph = "";

    /// <summary>Returns a Segoe Fluent glyph for the icon, or null if the value is a custom emoji with no mapping.</summary>
    public static string? TryGlyph(string? icon)
    {
        if (string.IsNullOrEmpty(icon)) return DefaultGlyph;
        if (GlyphMap.TryGetValue(icon, out var glyph)) return glyph;
        return null; // unknown emoji — caller renders as text
    }

    /// <summary>Returns a FontIcon when a glyph is available, otherwise a TextBlock showing the emoji.</summary>
    public static FrameworkElement Icon(string? icon, double size = 16)
    {
        if (TryGlyph(icon) is { } glyph)
        {
            return new FontIcon { Glyph = glyph, FontSize = size };
        }

        // Custom emoji the user typed — show it as text
        return new TextBlock
        {
            Text = icon,
            FontSize = size,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = Microsoft.UI.Xaml.HorizontalAlignment.Center,
        };
    }

    /// <summary>Legacy: returns a display string. Prefer <see cref="Icon"/> for new code.</summary>
    public static string Text(string? icon)
    {
        if (string.IsNullOrEmpty(icon)) return "";
        if (GlyphMap.TryGetValue(icon, out var glyph)) return glyph;
        // Unknown emoji — return as-is for TextBlock rendering
        return icon;
    }

    /// <summary>True when the icon value maps to a Segoe Fluent glyph (not a custom emoji).</summary>
    public static bool IsGlyph(string? icon) => TryGlyph(icon) is not null;
}
