using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace OpenBoard_Win;

/// <summary>
/// Maps project icon values (SF Symbol names from the Mac app, preset names, or raw emoji)
/// to Font Awesome 6 Free Solid glyphs.  When the stored value is a user-typed emoji that
/// has no glyph mapping, <see cref="TryGlyph"/> returns null and callers fall back to a TextBlock.
/// </summary>
public static class ProjectGlyph
{
    /// <summary>Font family for Font Awesome 6 Free Solid, bundled in Assets.</summary>
    public const string FontFamily = "ms-appx:///Assets/fa-solid-900.otf#Font Awesome 6 Free Solid";

    private static FontFamily? _fontFamily;
    public static FontFamily FontFamilyResource => _fontFamily ??= new FontFamily(FontFamily);

    /// <summary>Font Awesome 6 Free Solid glyph codes keyed by SF Symbol name, preset name, or emoji.</summary>
    private static readonly Dictionary<string, string> GlyphMap = new(StringComparer.Ordinal)
    {
        // SF Symbol names from the Mac reference app
        ["star.fill"]            = "", // fa-star
        ["bookmark.fill"]        = "", // fa-bookmark
        ["heart.fill"]           = "", // fa-heart
        ["flag.fill"]            = "", // fa-flag
        ["bolt.fill"]            = "", // fa-bolt
        ["bell.fill"]            = "", // fa-bell
        ["lightbulb.fill"]       = "", // fa-lightbulb
        ["folder.fill"]          = "", // fa-folder
        ["calendar"]             = "", // fa-calendar
        ["envelope.fill"]        = "", // fa-envelope
        ["doc.fill"]             = "", // fa-file
        ["book.fill"]            = "", // fa-book
        ["house.fill"]           = "", // fa-house
        ["briefcase.fill"]       = "", // fa-briefcase
        ["camera.fill"]          = "", // fa-camera
        ["gamecontroller.fill"]  = "", // fa-gamepad
        ["chart.bar.fill"]       = "", // fa-chart-bar (fa-chart-simple)
        ["flame.fill"]           = "", // fa-fire
        ["tag.fill"]             = "", // fa-tag
        ["key.fill"]             = "", // fa-key
        ["lock.fill"]            = "", // fa-lock
        ["target"]               = "", // fa-bullseye

        // Emoji presets from the icon picker
        ["📁"] = "", // fa-folder
        ["🚀"] = "", // fa-rocket
        ["🎯"] = "", // fa-bullseye
        ["💡"] = "", // fa-lightbulb
        ["🛠"] = "", // fa-wrench
        ["📱"] = "", // fa-mobile-screen
        ["🌐"] = "", // fa-globe
        ["✨"] = "", // fa-star
        ["📊"] = "", // fa-chart-bar
        ["🧪"] = "", // fa-flask
        ["📝"] = "", // fa-pen (fa-pencil-alt)
        ["🎨"] = "", // fa-palette
        ["🏠"] = "", // fa-house
        ["⭐"] = "", // fa-star
        ["🔥"] = "", // fa-fire
        ["📦"] = "", // fa-box
        ["🧭"] = "", // fa-compass
        ["💼"] = "", // fa-briefcase
        ["🎮"] = "", // fa-gamepad
        ["📌"] = "", // fa-thumbtack
        ["🚩"] = "", // fa-flag
        ["🔖"] = "", // fa-bookmark
        ["❤️"] = "", // fa-heart
        ["⚡"] = "", // fa-bolt
        ["🔔"] = "", // fa-bell
        ["📅"] = "", // fa-calendar
        ["✉️"] = "", // fa-envelope
        ["📄"] = "", // fa-file
        ["📚"] = "", // fa-book
        ["📷"] = "", // fa-camera
        ["🏷️"] = "", // fa-tag
        ["🔑"] = "", // fa-key
        ["🔒"] = "", // fa-lock
    };

    /// <summary>Default glyph when no icon is set (folder).</summary>
    private const string DefaultGlyph = "";

    /// <summary>Returns a Font Awesome glyph for the icon, or null if the value is a custom emoji with no mapping.</summary>
    public static string? TryGlyph(string? icon)
    {
        if (string.IsNullOrEmpty(icon)) return DefaultGlyph;
        if (GlyphMap.TryGetValue(icon, out var glyph)) return glyph;
        return null;
    }

    /// <summary>Returns a FontIcon (FA) when a glyph is available, otherwise a TextBlock showing the emoji.</summary>
    public static FrameworkElement Icon(string? icon, double size = 16)
    {
        if (TryGlyph(icon) is { } glyph)
        {
            return new FontIcon
            {
                Glyph = glyph,
                FontSize = size,
                FontFamily = FontFamilyResource,
            };
        }

        return new TextBlock
        {
            Text = icon,
            FontSize = size,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
    }

    /// <summary>True when the icon value maps to a Font Awesome glyph (not a custom emoji).</summary>
    public static bool IsGlyph(string? icon) => TryGlyph(icon) is not null;
}
