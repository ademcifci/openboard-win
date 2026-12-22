using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using OpenBoard.Core;
using OpenBoard.Shell;
using OpenBoard_Win.Design;
using Windows.System;
using Windows.UI;

namespace OpenBoard_Win;

public sealed partial class MainWindow
{
    internal void ApplyWindowAppearance(ElementTheme elementTheme)
    {
        RootGrid.RequestedTheme = elementTheme;
        ApplyCaptionButtonColors();
        ApplyProjectTheme(ShellNav.ActiveProject);
        RefreshNavigationChrome();
    }

    // The system draws caption glyphs for the OS theme; the app theme can differ, so colour them from the app theme.
    private void ApplyCaptionButtonColors()
    {
        var dark = RootGrid.ActualTheme == ElementTheme.Dark;
        var fg = dark ? Microsoft.UI.Colors.White : Microsoft.UI.Colors.Black;
        var hover = Color.FromArgb(dark ? (byte)0x33 : (byte)0x1A, fg.R, fg.G, fg.B);
        var bar = AppWindow.TitleBar;
        bar.ButtonBackgroundColor = bar.ButtonInactiveBackgroundColor = Microsoft.UI.Colors.Transparent;
        bar.ButtonForegroundColor = bar.ButtonHoverForegroundColor = bar.ButtonPressedForegroundColor = fg;
        bar.ButtonInactiveForegroundColor = Color.FromArgb(0x99, fg.R, fg.G, fg.B);
        bar.ButtonHoverBackgroundColor = hover;
        bar.ButtonPressedBackgroundColor = Color.FromArgb((byte)(hover.A + 0x1A), fg.R, fg.G, fg.B);
    }

    private bool _refreshingNavigationChrome;

    internal void RefreshNavigationChrome()
    {
        if (_refreshingNavigationChrome)
        {
            return;
        }

        _refreshingNavigationChrome = true;
        try
        {
            RefreshNavigationChromeCore();
        }
        finally
        {
            _refreshingNavigationChrome = false;
        }
    }

    private void RefreshNavigationChromeCore()
    {
        var windowTheme = RootGrid.ActualTheme;
        RefreshTaskPanelTheme();
        if (RootFrame.Content is MainPage home)
        {
            home.SyncChromeFromShell(windowTheme);
        }
        else if (RootFrame.Content is ProjectPage project)
        {
            project.SyncChromeFromShell(windowTheme);
        }

        if (TaskPanelFrame.Content is TaskPanelPage panel)
        {
            panel.SyncChromeFromShell(windowTheme);
        }

        ShellDialogs.RefreshOpenDialog();
    }

    internal void RefreshTaskPanelTheme()
    {
        var theme = ObTheme.PageChromeTheme(ShellNav.ActiveProject, RootGrid.ActualTheme);
        TaskPanelHost.RequestedTheme = theme;
        TaskPanelFrame.RequestedTheme = theme;
        ObChrome.ApplyTaskPanelChrome(TaskPanelCard, ShellNav.ActiveProject, RootGrid.ActualTheme);
    }
    public void ApplyProjectTheme(ProjectSummary? project)
    {
        ObChrome.ApplyWindowShell(
            RootGrid.ActualTheme,
            project,
            SidebarHost,
            ContentHost,
            PageCard,
            SidebarGradient,
            SidebarGrain,
            RootGrid);
        ApplyPageFrame();
    }

    public void TogglePageFrame()
    {
        AppPreferences.ShowsPageFrame = !AppPreferences.ShowsPageFrame;
        ApplyPageFrame();
    }

    private void ApplyPageFrame()
    {
        var inset = AppPreferences.PageFrameInset;
        if (AppPreferences.ShowsPageFrame)
        {
            ContentHost.Padding = new Thickness(inset, inset * 0.8, inset * 1.1, inset * 1.1);
            PageCardShadow.Visibility = Visibility.Visible;
            PageCard.CornerRadius = (CornerRadius)Application.Current.Resources["PageCornerRadius"];
            PageCard.Translation = new System.Numerics.Vector3(0, 0, 4);
        }
        else
        {
            ContentHost.Padding = new Thickness(0);
            PageCardShadow.Visibility = Visibility.Collapsed;
            PageCard.CornerRadius = new CornerRadius(0);
            PageCard.Translation = new System.Numerics.Vector3(0, 0, 0);
        }
    }

    public void PreviewProjectTheme(ProjectSummary project) =>
        ObChrome.ApplyWindowShell(
            RootGrid.ActualTheme,
            project,
            SidebarHost,
            ContentHost,
            PageCard,
            SidebarGradient,
            SidebarGrain,
            RootGrid,
            refreshPageTextBrushes: false);

    public async Task OpenThemeEditorAsync()
    {
        if (ShellNav.ActiveProject is null || string.IsNullOrEmpty(_storePath))
        {
            return;
        }

        var dialog = new ThemeEditorDialog(_storePath, ShellNav.ActiveProject) { XamlRoot = Content.XamlRoot };
        await ShellDialogs.ShowAsync(dialog);
        var refreshed = _projects.FirstOrDefault(project => project.Id == ShellNav.ActiveProject.Id);
        if (refreshed is not null)
        {
            ShellNav.ReplaceActiveProject(refreshed);
            ApplyProjectTheme(ShellNav.ActiveProject);
            RefreshSidebarProjects();
            RebuildSpaceDots();
        }
    }
    private Microsoft.UI.Xaml.DispatcherTimer? _noticeTimer;

    internal void ShowShellNotice(string title, string message)
    {
        ShellNotice.Title = title;
        ShellNotice.Message = message;
        ShellNotice.Severity = Microsoft.UI.Xaml.Controls.InfoBarSeverity.Success;
        ShellNotice.IsOpen = true;
        _noticeTimer?.Stop();
        _noticeTimer = new Microsoft.UI.Xaml.DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(6),
        };
        _noticeTimer.Tick += (_, _) =>
        {
            ShellNotice.IsOpen = false;
            _noticeTimer?.Stop();
        };
        _noticeTimer.Start();
    }

    private void ShowShellError(string title, string message)
    {
        ShellNotice.Title = title;
        ShellNotice.Message = message;
        ShellNotice.Severity = Microsoft.UI.Xaml.Controls.InfoBarSeverity.Error;
        ShellNotice.IsOpen = true;
        _noticeTimer?.Stop();
    }

    private readonly List<Windows.Graphics.RectInt32> _noticeRegions = [];

    private void QueueNoticePlacement() =>
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, UpdateNoticePlacement);

    /// <summary>
    /// Keeps the notice in the title bar's free middle (clear of the menu and the window buttons) and, while it
    /// is open, marks its area clickable; the rest of the title bar keeps dragging the window. The area is removed
    /// again when it closes.
    /// </summary>
    private void UpdateNoticePlacement()
    {
        if (RootGrid.XamlRoot is null)
        {
            return;
        }

        var scale = RootGrid.XamlRoot.RasterizationScale;
        var menuRight = TitleLeftHeader.TransformToVisual(RootGrid)
            .TransformPoint(new Windows.Foundation.Point(TitleLeftHeader.ActualWidth, 0)).X;
        var windowButtons = AppWindow.TitleBar.RightInset / scale;
        ShellNotice.Margin = new Thickness(menuRight + 12, 0, windowButtons + 12, 0);

        var source = Microsoft.UI.Input.InputNonClientPointerSource.GetForWindowId(AppWindow.Id);
        // What the title bar published (the menu), without our own earlier area.
        var regions = source.GetRegionRects(Microsoft.UI.Input.NonClientRegionKind.Passthrough)
            .Where(rect => !_noticeRegions.Contains(rect)).ToList();
        _noticeRegions.Clear();
        if (ConnectorAttentionButton.Visibility == Visibility.Visible && ConnectorAttentionButton.ActualWidth > 0)
        {
            var b = ConnectorAttentionButton.TransformToVisual(RootGrid).TransformBounds(
                new Windows.Foundation.Rect(0, 0, ConnectorAttentionButton.ActualWidth, ConnectorAttentionButton.ActualHeight));
            var buttonRegion = new Windows.Graphics.RectInt32(
                (int)Math.Floor(b.X * scale), (int)Math.Floor(b.Y * scale),
                (int)Math.Ceiling(b.Width * scale), (int)Math.Ceiling(b.Height * scale));
            _noticeRegions.Add(buttonRegion);
            regions.Add(buttonRegion);
        }

        if (ShellNotice.IsOpen && ShellNotice.ActualWidth > 0)
        {
            var bounds = ShellNotice.TransformToVisual(RootGrid).TransformBounds(
                new Windows.Foundation.Rect(0, 0, ShellNotice.ActualWidth, ShellNotice.ActualHeight));
            var region = new Windows.Graphics.RectInt32(
                (int)Math.Floor(bounds.X * scale), (int)Math.Floor(bounds.Y * scale),
                (int)Math.Ceiling(bounds.Width * scale), (int)Math.Ceiling(bounds.Height * scale));
            _noticeRegions.Add(region);
            regions.Add(region);
        }

        source.SetRegionRects(Microsoft.UI.Input.NonClientRegionKind.Passthrough, regions.ToArray());
    }

    private bool CanLeaveDirtyInspector()
    {
        if (!Session.InspectorHasUnsavedChanges) return true;
        ShowShellError("Unsaved work item", "Save or correct the work item before leaving this project.");
        return false;
    }

    // Flush pending inspector edits so task operations (mark done, archive, etc.)
    // are not blocked by spurious dirty state from deferred UI events.
    internal async Task<bool> FlushInspectorAsync()
    {
        if (!Session.InspectorHasUnsavedChanges) return true;
        if (TaskPanelFrame.Content is TaskPanelPage panel)
            return await panel.SavePendingAsync();
        return true;
    }

    internal void ResetInspectorDirty()
    {
        if (TaskPanelFrame.Content is TaskPanelPage panel)
            panel.ResetDirty();
        else
            Session.SetInspectorDirty(false);
    }
}
