using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using OpenBoard.Core;
using Windows.UI;

namespace OpenBoard_Win.Design;

public static class ObChrome
{
    public static bool ResolveDarkSidebar(ProjectSummary? project, ElementTheme windowTheme) =>
        project?.ThemeMode?.ToLowerInvariant() switch
        {
            "dark" => true,
            "light" => false,
            _ => ObTheme.IsDark(ObTheme.ResolveWindowTheme(windowTheme)),
        };

    public static void ApplyWindowShell(
        ElementTheme theme,
        ProjectSummary? project,
        UIElement sidebarRoot,
        Panel? pageFrameHost,
        Border pageCard,
        Rectangle? sidebarGradientFill,
        Rectangle? sidebarGrain = null,
        Grid? windowRoot = null,
        bool refreshPageTextBrushes = true)
    {
        var resolved = ObTheme.ResolveWindowTheme(theme);
        var pageTheme = ObTheme.PageChromeTheme(project, theme);
        var darkSidebar = ResolveDarkSidebar(project, theme);
        if (sidebarRoot is FrameworkElement sidebar)
        {
            sidebar.RequestedTheme = darkSidebar ? ElementTheme.Dark : ElementTheme.Light;
        }
        var tint = new Windows.UI.ViewManagement.AccessibilitySettings().HighContrast ? "off" : AppPreferences.ThemeTint;
        if (sidebarGradientFill is not null)
        {
            sidebarGradientFill.Fill = SidebarBackground(project, theme, tinted: tint != "off");
        }

        var shell = ObTheme.Brush(ObTheme.ShellBase(pageTheme));
        var frame = shell; // title bar and page-frame gutter; pageCard stays plain ShellBase
        if (tint == "window" && project is not null)
        {
            var colors = ProjectTheme.ResolveGradientColors(project);
            if (colors.Count > 0)
                frame = ObTheme.Brush(WindowWash(ObTheme.ShellBase(pageTheme), colors[0], project.ThemeIntensity));
        }
        if (windowRoot is not null)
        {
            windowRoot.Background = frame;
        }

        pageCard.Background = shell;
        pageCard.BorderBrush = ObTheme.Brush(ObTheme.CardStroke(pageTheme));
        pageCard.BorderThickness = new Thickness(1);

        if (pageFrameHost is not null)
        {
            pageFrameHost.Background = frame;
        }

        if (refreshPageTextBrushes)
        {
            ApplyPageResources(pageTheme, darkSidebar);
        }

        SetBrush("SidebarPrimaryBrush", ObTheme.SidebarTextPrimary(darkSidebar));
        SetBrush("SidebarSecondaryBrush", ObTheme.SidebarTextSecondary(darkSidebar));
        SetBrush("SidebarSelectionBrush", ObTheme.SidebarTintFill(darkSidebar, selected: true));
        SetBrush("SidebarStrokeBrush", ObTheme.SidebarTintStroke(darkSidebar));

        if (sidebarGrain is not null)
        {
            sidebarGrain.Opacity = Math.Clamp((project?.ThemeGrain ?? 20) / 100.0, 0, 1) * 0.07;
        }
    }

    public static void ApplyTaskPanelChrome(Border panel, ProjectSummary? project, ElementTheme windowTheme)
    {
        var pageTheme = ObTheme.PageChromeTheme(project, windowTheme);
        panel.Background = ObTheme.Brush(ObTheme.ShellBase(pageTheme));
        panel.BorderBrush = ObTheme.Brush(ObTheme.CardStroke(pageTheme));
        panel.BorderThickness = new Thickness(1);
        panel.CornerRadius = new CornerRadius(12);
    }

    public static void ApplyPageResources(ElementTheme theme, bool darkSidebar = false)
    {
        var dark = ObTheme.IsDark(theme);
        SetBrush("OpenBoardPageTextBrush", ObTheme.PageText(theme));
        SetBrush("OpenBoardMutedBrush", ObTheme.MutedText(theme));
        SetBrush("OpenBoardDividerBrush", ObTheme.Divider(theme));
        SetBrush("OpenBoardComposerBrush", ObTheme.FieldFill(theme));
        SetBrush(
            "OpenBoardInspectorBrush",
            dark ? Color.FromArgb(28, 255, 255, 255) : Color.FromArgb(38, 255, 255, 255));
        SetBrush("OpenBoardCardSurfaceBrush", ObTheme.CardFill(theme));
        SetBrush("OpenBoardCardBorderBrush", ObTheme.CardStroke(theme));
        SetBrush("OpenBoardErrorBrush", dark
            ? Color.FromArgb(255, 255, 180, 171)
            : Color.FromArgb(255, 170, 35, 25));
    }

    private static void SetBrush(string key, Color color)
    {
        if (Application.Current.Resources.TryGetValue(key, out var value)
            && value is SolidColorBrush brush)
        {
            brush.Color = color;
            return;
        }

        Application.Current.Resources[key] = ObTheme.Brush(color);
    }

    public static Color WindowWash(Color shell, Color tint, double intensity)
    {
        var c = OpenBoard.Shell.Contrast.Blend(
            (uint)(0xFF000000 | (uint)shell.R << 16 | (uint)shell.G << 8 | shell.B),
            (uint)(0xFF000000 | (uint)tint.R << 16 | (uint)tint.G << 8 | tint.B),
            Math.Clamp(intensity / 100.0, 0, 1) * OpenBoard.Shell.Contrast.WindowTintFactor);
        return Color.FromArgb(255, (byte)(c >> 16), (byte)(c >> 8), (byte)c);
    }

    public static LinearGradientBrush SidebarBackground(ProjectSummary? project, ElementTheme windowTheme, bool tinted = true)
    {
        var darkSidebar = ResolveDarkSidebar(project, windowTheme);
        var anchor = ObTheme.ShellBase(darkSidebar ? ElementTheme.Dark : ElementTheme.Light);

        if (project is null || !tinted)
        {
            return SubtleShellGradient(anchor, darkSidebar);
        }

        var colors = ProjectTheme.ResolveGradientColors(project);
        var intensity = project.ThemeIntensity;
        var mix = Math.Clamp(intensity / 100.0, 0, 1);
        var stops = new GradientStopCollection();
        for (var i = 0; i < colors.Count; i++)
        {
            var c = colors[i];
            var wash = Blend(anchor, c, mix * 0.20);
            stops.Add(new GradientStop
            {
                Color = Color.FromArgb(255, wash.R, wash.G, wash.B),
                Offset = colors.Count == 1 ? 0 : i / (double)(colors.Count - 1),
            });
        }
        if (stops.Count == 1)
        {
            stops.Add(new GradientStop { Color = stops[0].Color, Offset = 1 });
        }

        return new LinearGradientBrush
        {
            StartPoint = new Windows.Foundation.Point(0, 0),
            EndPoint = new Windows.Foundation.Point(1, 1.15),
            GradientStops = stops,
        };
    }

    private static LinearGradientBrush SubtleShellGradient(Color anchor, bool dark)
    {
        var lift = Blend(anchor, Color.FromArgb(255, 255, 255, 255), dark ? 0.06 : 0.04);
        var dip = Blend(anchor, Color.FromArgb(255, 0, 0, 0), dark ? 0.05 : 0.03);
        return new LinearGradientBrush
        {
            StartPoint = new Windows.Foundation.Point(0, 0),
            EndPoint = new Windows.Foundation.Point(1, 1.1),
            GradientStops =
            {
                new GradientStop { Color = lift, Offset = 0 },
                new GradientStop { Color = anchor, Offset = 0.55 },
                new GradientStop { Color = dip, Offset = 1 },
            },
        };
    }

    private static Color Blend(Color a, Color b, double t) =>
        Color.FromArgb(
            255,
            (byte)(a.R + (b.R - a.R) * t),
            (byte)(a.G + (b.G - a.G) * t),
            (byte)(a.B + (b.B - a.B) * t));
}
