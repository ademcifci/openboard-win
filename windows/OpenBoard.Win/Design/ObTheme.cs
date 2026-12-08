using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using OpenBoard.Core;
using Windows.UI;

namespace OpenBoard_Win.Design;

/// <summary>Unified Windows chrome: one shell tone per app light/dark; sidebar tints from project colors.</summary>
public static class ObTheme
{
    public static bool IsDark(ElementTheme theme) =>
        theme == ElementTheme.Dark || theme == ElementTheme.Default && IsSystemDark();

    public static SolidColorBrush Brush(Color color) => new(color);

    public static Color ShellDark => Color.FromArgb(255, 36, 35, 41);
    public static Color ShellLight => Color.FromArgb(255, 246, 245, 250);

    public static Color ShellBase(ElementTheme theme) =>
        IsDark(theme) ? ShellDark : ShellLight;

    public static Color PageColor(ElementTheme theme) => ShellBase(theme);

    public static Color FrameBackdropColor(ElementTheme theme) => ShellBase(theme);

    public static Color CardColor(ElementTheme theme) => ShellBase(theme);

    public static Color PageText(ElementTheme theme) =>
        IsDark(theme) ? Color.FromArgb(255, 242, 242, 247) : Color.FromArgb(255, 29, 29, 31);

    public static Color MutedText(ElementTheme theme) =>
        IsDark(theme) ? Color.FromArgb(218, 242, 242, 247) : Color.FromArgb(210, 54, 46, 78);

    /// <summary>Kanban/list lanes sit slightly off the shell for depth without a second chrome tone.</summary>
    public static Color LaneColor(ElementTheme theme) =>
        IsDark(theme) ? Color.FromArgb(14, 255, 255, 255) : Color.FromArgb(18, 60, 50, 90);

    /// <summary>Task cards: a clear step lighter than the lane in both modes.</summary>
    public static Color CardFill(ElementTheme theme) =>
        IsDark(theme) ? Color.FromArgb(255, 61, 60, 69) : Color.FromArgb(255, 255, 255, 255);

    public static Color CardStroke(ElementTheme theme) =>
        IsDark(theme) ? Color.FromArgb(28, 255, 255, 255) : Color.FromArgb(22, 17, 22, 51);

    public static Color Divider(ElementTheme theme) =>
        IsDark(theme) ? Color.FromArgb(48, 127, 127, 140) : Color.FromArgb(38, 127, 127, 140);

    public static Color FieldFill(ElementTheme theme) =>
        IsDark(theme) ? Color.FromArgb(255, 44, 43, 50) : Color.FromArgb(255, 255, 255, 255);

    public static Color ComposerFill(ElementTheme theme) => FieldFill(theme);

    public static Color DialogSurface(ElementTheme theme) => ShellBase(theme);

    public static Color DialogFieldFill(ElementTheme theme) => FieldFill(theme);

    public static Color SidebarTextPrimary(bool darkSidebar) =>
        darkSidebar ? Color.FromArgb(255, 241, 238, 251) : Color.FromArgb(255, 42, 35, 64);

    public static Color SidebarTextSecondary(bool darkSidebar) =>
        darkSidebar ? Color.FromArgb(220, 241, 238, 251) : Color.FromArgb(215, 42, 35, 64);

    public static Color SidebarTintFill(bool darkSidebar, bool selected) =>
        selected
            ? (darkSidebar ? Color.FromArgb(36, 255, 255, 255) : Color.FromArgb(128, 255, 255, 255))
            : (darkSidebar ? Color.FromArgb(18, 255, 255, 255) : Color.FromArgb(51, 255, 255, 255));

    public static Color SidebarTintStroke(bool darkSidebar) =>
        darkSidebar ? Color.FromArgb(64, 255, 255, 255) : Color.FromArgb(96, 255, 255, 255);

    public static Color ControlHover(ElementTheme theme) =>
        IsDark(theme) ? Color.FromArgb(36, 255, 255, 255) : Color.FromArgb(28, 0, 0, 0);

    public static Color ControlPressed(ElementTheme theme) =>
        IsDark(theme) ? Color.FromArgb(56, 255, 255, 255) : Color.FromArgb(48, 0, 0, 0);

    /// <summary>Card/list-row fill under the pointer: the shared hover fill (ObHoverFillBrush) over the card, opaque.</summary>
    public static Color CardFillHover(ElementTheme theme) => FocusRing.Over(ControlHover(theme), CardFill(theme));

    /// <summary>Dialog field/combo fill under the pointer or pressed: the shared fill over the field fill, opaque.</summary>
    public static Color FieldFillHover(ElementTheme theme) => FocusRing.Over(ControlHover(theme), FieldFill(theme));

    public static Color FieldFillPressed(ElementTheme theme) => FocusRing.Over(ControlPressed(theme), FieldFill(theme));

    /// <summary>Resting border of dialog fields: at least 3:1 against both the field fill and the dialog surface (WCAG 1.4.11).</summary>
    public static Color FieldBorder(ElementTheme theme) =>
        IsDark(theme) ? Color.FromArgb(255, 142, 141, 152) : Color.FromArgb(255, 118, 118, 128);

    private static bool IsSystemDark() => WindowAppearance.SystemIsDark();

    public static ElementTheme ResolveWindowTheme(ElementTheme windowTheme) =>
        windowTheme == ElementTheme.Default
            ? (IsSystemDark() ? ElementTheme.Dark : ElementTheme.Light)
            : windowTheme;

    public static ElementTheme PageChromeTheme(ProjectSummary? project, ElementTheme windowTheme) =>
        IsDark(ResolveWindowTheme(windowTheme)) ? ElementTheme.Dark : ElementTheme.Light;

    public static bool PageIsDark(ProjectSummary? project, ElementTheme windowTheme) =>
        IsDark(PageChromeTheme(project, windowTheme));
}
