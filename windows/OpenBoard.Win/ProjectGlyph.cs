using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace OpenBoard_Win;

/// <summary>
/// Maps project icon values (SF Symbol names from the Mac app, preset names, or raw emoji)
/// to Fluent UI System Icons glyphs.  When the stored value is a user-typed emoji that
/// has no glyph mapping, <see cref="TryGlyph"/> returns null and callers fall back to a TextBlock.
/// </summary>
public static class ProjectGlyph
{
    /// <summary>Font family for Fluent UI System Icons (Regular and Filled), bundled in Assets.</summary>
    public const string FontFamily =
        "ms-appx:///Assets/FluentSystemIcons-Resizable.ttf#FluentSystemIcons-Resizable";

    private static FontFamily? _fontFamily;
    public static FontFamily FontFamilyResource => _fontFamily ??= new FontFamily(FontFamily);

    /// <summary>Fluent UI System Icons glyph codes keyed by SF Symbol name, preset name, or emoji.</summary>
    private static readonly Dictionary<string, string> GlyphMap = new(StringComparer.Ordinal)
    {
        // SF Symbol names from the Mac reference app
        ["star.fill"]            = "", // star
        ["bookmark.fill"]        = "", // bookmark
        ["heart.fill"]           = "", // heart
        ["flag.fill"]            = "", // flag
        ["bolt.fill"]            = "", // flash
        ["bell.fill"]            = "", // alert
        ["lightbulb.fill"]       = "", // lightbulb
        ["folder.fill"]          = "", // folder
        ["calendar"]             = "", // calendar_ltr
        ["envelope.fill"]        = "", // mail
        ["doc.fill"]             = "", // document
        ["book.fill"]            = "", // book
        ["house.fill"]           = "", // home
        ["briefcase.fill"]       = "", // briefcase
        ["camera.fill"]          = "", // camera
        ["gamecontroller.fill"]  = "", // games
        ["chart.bar.fill"]       = "", // data_bar_vertical
        ["flame.fill"]           = "", // fire
        ["tag.fill"]             = "", // tag
        ["key.fill"]             = "", // key
        ["lock.fill"]            = "", // lock_closed
        ["target"]               = "", // target

        // Emoji presets from the icon picker
        ["📁"] = "", // folder
        ["🚀"] = "", // rocket
        ["🎯"] = "", // target
        ["💡"] = "", // lightbulb
        ["🛠"] = "", // wrench
        ["📱"] = "", // phone
        ["🌐"] = "", // globe
        ["✨"] = "", // star
        ["📊"] = "", // data_bar_vertical
        ["🧪"] = "", // beaker
        ["📝"] = "", // pen
        ["🎨"] = "", // color
        ["🏠"] = "", // home
        ["⭐"] = "", // star
        ["🔥"] = "", // fire
        ["📦"] = "", // box
        ["🧭"] = "", // compass_northwest
        ["💼"] = "", // briefcase
        ["🎮"] = "", // games
        ["📌"] = "", // pin
        ["🚩"] = "", // flag
        ["🔖"] = "", // bookmark
        ["❤️"] = "", // heart
        ["⚡"] = "", // flash
        ["🔔"] = "", // alert
        ["📅"] = "", // calendar_ltr
        ["✉️"] = "", // mail
        ["📄"] = "", // document
        ["📚"] = "", // book
        ["📷"] = "", // camera
        ["🏷️"] = "", // tag
        ["🔑"] = "", // key
        ["🔒"] = "", // lock_closed
    };

    /// <summary>Default glyph when no icon is set (folder).</summary>
    private const string DefaultGlyph = "";

    /// <summary>Returns a Fluent glyph for the icon, or null if the value is a custom emoji with no mapping.</summary>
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

    /// <summary>True when the icon value maps to a Fluent glyph (not a custom emoji).</summary>
    public static bool IsGlyph(string? icon) => TryGlyph(icon) is not null;
}
