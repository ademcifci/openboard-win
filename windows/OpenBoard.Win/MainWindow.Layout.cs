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
    /// <summary>Close button: Closed never fires while the app lives in the tray, so save the placement now.</summary>
    internal void HideToTray()
    {
        if (!NavigationSelfTestEnabled && _normalWindowPlacement is { } placement)
            AppPreferences.SavedWindowPlacement = placement;
        AppWindow.Hide();
    }

    /// <summary>The app can stay in the tray for days, so the once-a-day backup also runs when the window comes back.</summary>
    internal void OnShownFromTray()
    {
        var path = _storePath;
        if (string.IsNullOrEmpty(path)) return;
        _ = Task.Run(() => { try { Backups.CreateIfDue(path); } catch { /* the startup path reports backup failures */ } });
    }

    /// <summary>The presenter takes physical pixels; 800x600 effective pixels is that times the DPI scale.</summary>
    private void ApplyMinimumSize()
    {
        if (AppWindow.Presenter is not Microsoft.UI.Windowing.OverlappedPresenter presenter) return;
        var minimum = WindowHandle.MinimumSize(this);
        if (presenter.PreferredMinimumWidth != minimum.Width) presenter.PreferredMinimumWidth = minimum.Width;
        if (presenter.PreferredMinimumHeight != minimum.Height) presenter.PreferredMinimumHeight = minimum.Height;
    }

    private bool _maximizedBeforeFullScreen;
    private AppPreferences.WindowPlacement? _placementBeforeFullScreen;

    internal void ToggleFullScreen()
    {
        if (AppWindow.Presenter.Kind == Microsoft.UI.Windowing.AppWindowPresenterKind.FullScreen)
        {
            // Read before SetPresenter: it raises AppWindow.Changed with an in-between position, and
            // TrackWindowPlacement would record that over the placement this has to go back to.
            var before = _placementBeforeFullScreen;
            AppWindow.SetPresenter(Microsoft.UI.Windowing.AppWindowPresenterKind.Overlapped);
            if (before is not null) _normalWindowPlacement = before;
            if (_maximizedBeforeFullScreen)
                (AppWindow.Presenter as Microsoft.UI.Windowing.OverlappedPresenter)?.Maximize();
            else if (before is { } p)
                AppWindow.MoveAndResize(new Windows.Graphics.RectInt32(p.X, p.Y, p.Width, p.Height));
        }
        else
        {
            _maximizedBeforeFullScreen = AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter
                { State: Microsoft.UI.Windowing.OverlappedPresenterState.Maximized };
            _placementBeforeFullScreen = _maximizedBeforeFullScreen
                ? _normalWindowPlacement
                : new(AppWindow.Position.X, AppWindow.Position.Y, AppWindow.Size.Width, AppWindow.Size.Height, false);
            AppWindow.SetPresenter(Microsoft.UI.Windowing.AppWindowPresenterKind.FullScreen);
        }
        MenuFullScreenItem.Text = AppWindow.Presenter.Kind == Microsoft.UI.Windowing.AppWindowPresenterKind.FullScreen
            ? "Exit full screen" : "Full screen";
    }

    private void TrackWindowPlacement()
    {
        if (AppWindow.Presenter is not Microsoft.UI.Windowing.OverlappedPresenter presenter) return;
        if (presenter.State == Microsoft.UI.Windowing.OverlappedPresenterState.Maximized)
        {
            if (_normalWindowPlacement is { } previous) _normalWindowPlacement = previous with { Maximized = true };
        }
        else if (presenter.State == Microsoft.UI.Windowing.OverlappedPresenterState.Restored)
        {
            var position = AppWindow.Position;
            var size = AppWindow.Size;
            if (size.Width >= 480 && size.Height >= 360)
                _normalWindowPlacement = new(position.X, position.Y, size.Width, size.Height, false);
        }
    }

    private void UpdateResponsiveSidebar()
    {
        if (RootGrid.ActualWidth <= 0) return;
        var compact = RootGrid.ActualWidth < 700;
        if (compact == _compactLayout) return;
        _compactLayout = compact;
        if (compact && _sidebarVisible)
        {
            ToggleSidebar(automatic: true);
            _sidebarAutoCollapsed = true;
        }
        else if (!compact && _sidebarAutoCollapsed)
        {
            if (!_sidebarVisible) ToggleSidebar(automatic: true);
            _sidebarAutoCollapsed = false;
        }
    }

    private void ToggleSidebar(bool automatic = false)
    {
        if (!automatic) _sidebarAutoCollapsed = false;
        _sidebarVisible = !_sidebarVisible;
        MenuToggleSidebarItem.Text = _sidebarVisible ? "Hide sidebar" : "Show sidebar";
        ShowSidebarButton.Visibility = _sidebarVisible ? Visibility.Collapsed : Visibility.Visible;
        if (_sidebarVisible)
        {
            SidebarColumn.Width = new GridLength(AppPreferences.SidebarWidth);
            SidebarColumn.MinWidth = 0;
            SidebarHost.Visibility = Visibility.Visible;
            SidebarEdge.Visibility = Visibility.Visible;
            SidebarResizeHandle.Visibility = Visibility.Visible;
        }
        else
        {
            SidebarColumn.Width = new GridLength(0);
            SidebarColumn.MinWidth = 0;
            SidebarHost.Visibility = Visibility.Collapsed;
            SidebarEdge.Visibility = Visibility.Collapsed;
            SidebarResizeHandle.Visibility = Visibility.Collapsed;
        }

        UpdateTaskPanelWidth();
    }

    private void OnSidebarResize(object sender, DragDeltaEventArgs e)
    {
        SidebarColumn.Width = new GridLength(Math.Clamp(SidebarColumn.Width.Value + e.HorizontalChange, 210, 320));
        UpdateTaskPanelWidth();
    }

    private void OnSidebarResizeCompleted(object sender, DragCompletedEventArgs e) =>
        AppPreferences.SidebarWidth = SidebarColumn.Width.Value;

    private void OnSidebarResizeKeyDown(object sender, KeyRoutedEventArgs e)
    {
        var change = e.Key == VirtualKey.Left ? -10 : e.Key == VirtualKey.Right ? 10 : 0;
        if (change == 0) return;
        SidebarColumn.Width = new GridLength(Math.Clamp(SidebarColumn.Width.Value + change, 210, 320));
        AppPreferences.SidebarWidth = SidebarColumn.Width.Value;
        UpdateTaskPanelWidth();
        e.Handled = true;
    }

    private void SetSpacesChromeVisible(bool home)
    {
        SpacesHeaderRow.Visibility = home ? Visibility.Visible : Visibility.Collapsed;
        SidebarProjects.Visibility = home ? Visibility.Visible : Visibility.Collapsed;
        if (home)
        {
            SpacesComposerRow.Visibility = _spaceComposerOpen ? Visibility.Visible : Visibility.Collapsed;
            NewSpaceRevealButton.Visibility = _spaceComposerOpen ? Visibility.Collapsed : Visibility.Visible;
        }
        else
        {
            SpacesComposerRow.Visibility = Visibility.Collapsed;
            NewSpaceRevealButton.Visibility = Visibility.Collapsed;
            _spaceComposerOpen = false;
        }
        ProjectNavHost.Visibility = home ? Visibility.Collapsed : Visibility.Visible;
        SpaceDotsHost.Visibility = home ? Visibility.Collapsed : Visibility.Visible;

        // On Home the project list below takes the spare height and the nav stays short. Inside a project that
        // list is hidden, so the nav takes the height (scrolling only if it truly overflows) instead of
        // clipping at 260 px above an empty area.
        SidebarNavRow.Height = home ? GridLength.Auto : new GridLength(1, GridUnitType.Star);
        SidebarProjectsRow.Height = home ? new GridLength(1, GridUnitType.Star) : GridLength.Auto;
        SidebarNavScroll.MaxHeight = home ? 260 : double.PositiveInfinity;
    }

    private void ApplyTaskPanelChrome() =>
        ObChrome.ApplyTaskPanelChrome(TaskPanelCard, ShellNav.ActiveProject, RootGrid.ActualTheme);

}
