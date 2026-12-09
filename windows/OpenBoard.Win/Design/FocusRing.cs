using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using OpenBoard.Shell;
using Windows.UI;
using Windows.UI.ViewManagement;

namespace OpenBoard_Win.Design;

/// <summary>
/// Focus-ring colour guard. Single source of truth: the ObFocusRingBrush in ControlStyles.xaml's Light/Dark theme dictionaries
/// (every focus leaf key aliases it). It defaults to the user's accent; this only rewrites that brush's Color when the accent is
/// under 3:1 (WCAG 2.2 non-text contrast) on an app surface, so the leaf keys cannot drift. Run once at startup, both themes.
/// shortcut: a live accent change is picked up at the next launch, add a UISettings.ColorValuesChanged hook if that matters.
/// </summary>
public static class FocusRing
{
    private const double MinRatio = 3.0;

    public static void Apply()
    {
        var ui = new UISettings();
        Fix(ElementTheme.Light, [UIColorType.AccentDark1, UIColorType.AccentDark2, UIColorType.AccentDark3], 0xFF0B3D91, ui);
        Fix(ElementTheme.Dark, [UIColorType.AccentLight2, UIColorType.AccentLight3, UIColorType.AccentLight1], 0xFF8AB4F8, ui);
    }

    /// <summary>App surfaces a ring can sit on (shell, dialog, card, field, lane over shell, hover over shell and card), opaque.</summary>
    public static uint[] Surfaces(ElementTheme theme)
    {
        var shell = ObTheme.ShellBase(theme);
        return
        [
            Pack(shell), Pack(ObTheme.CardFill(theme)), Pack(ObTheme.FieldFill(theme)),
            Pack(Over(ObTheme.LaneColor(theme), shell)),
            Pack(Over(ObTheme.ControlHover(theme), shell)), Pack(Over(ObTheme.ControlHover(theme), ObTheme.CardFill(theme))),
        ];
    }

    public static uint Pack(Color c) => 0xFF000000u | (uint)c.R << 16 | (uint)c.G << 8 | c.B;

    public static Color Over(Color fg, Color bg)
    {
        var a = fg.A / 255.0;
        byte Mix(byte f, byte b) => (byte)Math.Round(f * a + b * (1 - a));
        return Color.FromArgb(255, Mix(fg.R, bg.R), Mix(fg.G, bg.G), Mix(fg.B, bg.B));
    }

    /// <summary>The ring brush a theme dictionary resolves to (null if absent).</summary>
    public static SolidColorBrush? RingBrush(ElementTheme theme) => Token(theme, "ObFocusRingBrush");

    public static Color RingBrushInner(ElementTheme theme) => Token(theme, "ObFocusRingInnerBrush")?.Color ?? default;

    private static SolidColorBrush? Token(ElementTheme theme, string key) =>
        FindThemeDictionary(Application.Current.Resources, theme == ElementTheme.Dark ? "Dark" : "Light") is { } d
        && d.TryGetValue(key, out var brush) ? brush as SolidColorBrush : null;

    private static void Fix(ElementTheme theme, UIColorType[] accents, uint safe, UISettings ui)
    {
        if (RingBrush(theme) is not { } brush) return;
        var candidates = accents.Select(t => Pack(ui.GetColorValue(t))).Append(safe).ToList();
        var pick = Contrast.PickFocusRing(candidates, Surfaces(theme), MinRatio);
        if (pick == candidates[0]) return; // the accent is fine: the XAML default stands
        brush.Color = Color.FromArgb(255, (byte)(pick >> 16), (byte)(pick >> 8), (byte)pick);
    }

    /// <summary>The Light/Dark/HighContrast theme dictionary (key) that holds the focus tokens.</summary>
    public static ResourceDictionary? FindThemeDictionary(ResourceDictionary root, string key)
    {
        if (root.ThemeDictionaries.TryGetValue(key, out var own) && own is ResourceDictionary d && d.ContainsKey("ObFocusRingBrush")) return d;
        foreach (var merged in root.MergedDictionaries)
            if (FindThemeDictionary(merged, key) is { } found) return found;
        return null;
    }
}
