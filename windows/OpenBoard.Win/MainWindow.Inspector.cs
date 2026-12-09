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
    private string? _inspectorReturnTaskId;

    internal static bool IsInside(DependencyObject? element, DependencyObject host)
    {
        for (; element is not null; element = VisualTreeHelper.GetParent(element))
            if (ReferenceEquals(element, host)) return true;
        return false;
    }

    internal bool IsInTaskPanel(DependencyObject? element) => IsInside(element, TaskPanelHost);

    internal BoardPage? ActiveBoardPage => TryGetBoardPage(out var page) ? page : null;

    private void OnSessionChanged()
    {
        UpdateMenuAvailability();
        var open = Session.SelectedTask is not null && Session.Project is not null;
        if (open)
        {
            _inspectorReturnTaskId = Session.SelectedTask?.Id;
        }

        var focusInPanel = !open && IsInside(FocusManager.GetFocusedElement(RootGrid.XamlRoot) as DependencyObject, TaskPanelHost);
        TaskPanelHost.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        TaskPanelHost.RequestedTheme = ObTheme.PageChromeTheme(ShellNav.ActiveProject, RootGrid.ActualTheme);
        TaskPanelFrame.RequestedTheme = TaskPanelHost.RequestedTheme;
        if (open)
        {
            UpdateTaskPanelWidth();
        }
        else
        {
            TaskPanelColumn.Width = new GridLength(0);
            TaskPanelColumn.MinWidth = 0;
            InspectorScrim.Visibility = Visibility.Collapsed;
            RestoreDockedInspectorLayout();
            SetContentHostColumnSpan(dockedInspector: false);
            var returnId = _inspectorReturnTaskId;
            _inspectorReturnTaskId = null;
            if (!string.IsNullOrEmpty(returnId) && TryGetBoardPage(out var boardPage))
            {
                if (focusInPanel) boardPage.FocusTaskForReturn(returnId);
                else boardPage.BringTaskIntoView(returnId);
            }
        }

        ApplyTaskPanelChrome();
        if (!open)
        {
            return;
        }

        if (TaskPanelFrame.Content is TaskPanelPage panel)
        {
            panel.ReloadFromSession();
            return;
        }

        TaskPanelFrame.Navigate(typeof(TaskPanelPage));
    }

    private void OnInspectorScrimTapped(object sender, TappedRoutedEventArgs e) =>
        Session.SelectTask(null);

    private void OnInspectorResizeStarted(object sender, DragStartedEventArgs e) =>
        _inspectorPreferredWidth = Math.Clamp(TaskPanelHost.ActualWidth, 280, 720);

    private void OnInspectorResize(object sender, DragDeltaEventArgs e)
    {
        _inspectorPreferredWidth = Math.Clamp(_inspectorPreferredWidth - e.HorizontalChange, 280, 720);
        UpdateTaskPanelWidth();
    }

    private void OnInspectorResizeCompleted(object sender, DragCompletedEventArgs e) =>
        AppPreferences.InspectorWidth = _inspectorPreferredWidth;

    private void OnInspectorResizeKeyDown(object sender, KeyRoutedEventArgs e)
    {
        var change = e.Key == VirtualKey.Left ? 10 : e.Key == VirtualKey.Right ? -10 : 0;
        if (change == 0) return;
        _inspectorPreferredWidth = Math.Clamp(TaskPanelHost.ActualWidth, 280, 720);
        _inspectorPreferredWidth = Math.Clamp(_inspectorPreferredWidth + change, 280, 720);
        AppPreferences.InspectorWidth = _inspectorPreferredWidth;
        UpdateTaskPanelWidth();
        e.Handled = true;
    }

    private void RestoreDockedInspectorLayout()
    {
        TaskPanelHost.ClearValue(FrameworkElement.WidthProperty);
        TaskPanelHost.HorizontalAlignment = HorizontalAlignment.Stretch;
        Grid.SetColumn(TaskPanelHost, 2);
        Grid.SetColumnSpan(TaskPanelHost, 1);
        TaskPanelHost.Margin = new Thickness(0, 6, 12, 12);
    }

    private void UpdateTaskPanelWidth()
    {
        if (Session.SelectedTask is null || Session.Project is null)
        {
            return;
        }

        var total = RootGrid.ActualWidth;
        if (total < 100)
        {
            return;
        }

        var sidebar = _sidebarVisible ? SidebarColumn.ActualWidth : 0.0;
        var content = Math.Max(360, total - sidebar);
        var overlay = content < 720;
        var maximum = Math.Max(280, Math.Min(720, content - (overlay ? 24 : 420)));
        var panel = Math.Clamp(_inspectorPreferredWidth, 280, maximum);
        if (overlay)
        {
            TaskPanelColumn.Width = new GridLength(0);
            TaskPanelColumn.MinWidth = 0;
            SetContentHostColumnSpan(dockedInspector: false);
            InspectorScrim.Visibility = Visibility.Visible;
            TaskPanelHost.XYFocusKeyboardNavigation = Microsoft.UI.Xaml.Input.XYFocusKeyboardNavigationMode.Enabled;
            TaskPanelHost.TabFocusNavigation = Microsoft.UI.Xaml.Input.KeyboardNavigationMode.Cycle;
            Grid.SetColumn(TaskPanelHost, 1);
            Grid.SetColumnSpan(TaskPanelHost, 1);
            TaskPanelHost.HorizontalAlignment = HorizontalAlignment.Right;
            TaskPanelHost.Width = panel;
            TaskPanelHost.Margin = new Thickness(0, 6, 16, 12);
            TaskPanelCard.Margin = new Thickness(0, 0, 0, 0);
            return;
        }

        InspectorScrim.Visibility = Visibility.Collapsed;
        TaskPanelHost.XYFocusKeyboardNavigation = Microsoft.UI.Xaml.Input.XYFocusKeyboardNavigationMode.Disabled;
        TaskPanelHost.TabFocusNavigation = Microsoft.UI.Xaml.Input.KeyboardNavigationMode.Local;
        RestoreDockedInspectorLayout();
        TaskPanelColumn.Width = new GridLength(panel);
        TaskPanelColumn.MinWidth = 260;
        SetContentHostColumnSpan(dockedInspector: true);
    }

    private void SetContentHostColumnSpan(bool dockedInspector) =>
        Grid.SetColumnSpan(ContentHost, dockedInspector ? 1 : 2);
}
