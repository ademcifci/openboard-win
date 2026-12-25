using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using OpenBoard.Core;

namespace OpenBoard_Win;

/// <summary>One project menu: the menu bar's Project menu, shown for any project from a sidebar row, dot or Home tile.</summary>
public sealed partial class MainWindow
{
    /// <summary>The Project menu bar items copied for <paramref name="project"/>; the menu bar stays the single source.</summary>
    internal MenuFlyout ProjectMenuFor(ProjectSummary project)
    {
        var flyout = new MenuFlyout();
        foreach (var source in ProjectMenuBarItem.Items)
        {
            if (source is not MenuFlyoutItem { Tag: string tag } item)
            {
                flyout.Items.Add(new MenuFlyoutSeparator());
                continue;
            }

            var copy = new MenuFlyoutItem { Text = item.Text, Tag = tag, KeyboardAcceleratorTextOverride = item.KeyboardAcceleratorTextOverride };
            copy.Click += (_, _) => RunProjectMenuCommand(project, tag);
            flyout.Items.Add(copy);
        }

        return flyout;
    }

    /// <summary>The existing menu handler for a Project menu tag; null when the tag is unknown.</summary>
    internal Action? ProjectMenuCommand(string tag)
    {
        var args = new RoutedEventArgs();
        return tag switch
        {
            "change-icon" => () => OnMenuChangeIconClick(this, args),
            "rename-project" => () => OnMenuRenameProjectClick(this, args),
            "project-settings" => () => OnMenuProjectSettingsClick(this, args),
            "theme" => () => OnMenuEditThemeClick(this, args),
            "new-module" => () => OnMenuNewModuleClick(this, args),
            "export-project" => () => OnMenuExportProjectClick(this, args),
            "archived-tasks" => () => OnMenuArchivedTasksClick(this, args),
            "manage-projects" => () => OnMenuManageProjectsClick(this, args),
            "archive-project" => () => OnMenuArchiveProjectClick(this, args),
            "delete-project" => () => OnMenuDeleteProjectClick(this, args),
            _ => null,
        };
    }

    /// <summary>Opens the project first (the handlers act on the active project), then runs the command.</summary>
    private void RunProjectMenuCommand(ProjectSummary project, string tag)
    {
        if (ShellNav.ActiveProject?.Id != project.Id) OpenProject(project);
        if (ShellNav.ActiveProject?.Id != project.Id) return; // unsaved work blocked the switch
        // Enqueued so the project page exists when the handler looks for it (New module).
        DispatcherQueue.TryEnqueue(() => ProjectMenuCommand(tag)?.Invoke());
    }

    internal void ShowProjectMenu(FrameworkElement target, ProjectSummary project, ContextRequestedEventArgs e)
    {
        e.Handled = true;
        var flyout = ProjectMenuFor(project);
        if (e.TryGetPosition(target, out var point)) flyout.ShowAt(target, point);
        else flyout.ShowAt(target);
    }

    internal void ShowProjectMenuById(FrameworkElement target, string projectId, ContextRequestedEventArgs e)
    {
        if (_projects.FirstOrDefault(p => p.Id == projectId) is { } project) ShowProjectMenu(target, project, e);
    }

    private void OnSidebarProjectsContextRequested(UIElement sender, ContextRequestedEventArgs e)
    {
        var node = e.OriginalSource as DependencyObject;
        while (node is not null and not ListViewItem) node = VisualTreeHelper.GetParent(node);
        if (node is ListViewItem { Content: SidebarProjectRow row } item) ShowProjectMenuById(item, row.Id, e);
    }

    // The dots can be dragged, announce their place ("2 of 5"), and keep keyboard focus on the same project when rebuilt.
    private async Task<string> CheckProjectDotsReorderAsync()
    {
        var dots = SpaceDotsHost.Children.OfType<Button>().ToList();
        if (dots.Count != _projects.Count || dots.Count == 0)
            throw new InvalidOperationException($"Project dots: {dots.Count} dots for {_projects.Count} projects.");
        for (var i = 0; i < dots.Count; i++)
        {
            if (!dots[i].CanDrag || !dots[i].AllowDrop)
                throw new InvalidOperationException($"Project dot {i + 1} cannot be dragged or dropped on.");
            if (Microsoft.UI.Xaml.Automation.AutomationProperties.GetPositionInSet(dots[i]) != i + 1)
                throw new InvalidOperationException($"Project dot {i + 1} does not say its place.");
        }

        var id = ((ProjectSummary)dots[0].Tag).Id;
        dots[0].Focus(FocusState.Keyboard);
        // Twice in a row, as a save landing during a move does: the second rebuild must still find the focused dot.
        RebuildSpaceDots();
        RebuildSpaceDots();
        ProjectSummary? Kept() => SpaceDotsHost.Children.OfType<Button>().FirstOrDefault(b => b.FocusState != FocusState.Unfocused)?.Tag as ProjectSummary;
        await UntilAsync(() => Kept()?.Id == id, 200);
        if (Kept()?.Id != id)
            throw new InvalidOperationException($"Rebuilding the project dots lost keyboard focus (focused: {FocusManager.GetFocusedElement(RootGrid.XamlRoot)?.GetType().Name}).");
        if (!SidebarProjects.CanReorderItems || SidebarProjects.ItemsSource is not System.Collections.ObjectModel.ObservableCollection<SidebarProjectRow>)
            throw new InvalidOperationException("The sidebar project list cannot be reordered.");
        return $"Project dots: {dots.Count} draggable, numbered, focus kept on rebuild; the sidebar list reorders.";
    }

    private string CheckProjectMenu()
    {
        var project = ShellNav.ActiveProject ?? throw new InvalidOperationException("No active project.");
        var expected = ProjectMenuBarItem.Items.OfType<MenuFlyoutItem>().Select(i => i.Text).ToList();
        var menu = ProjectMenuFor(project).Items.OfType<MenuFlyoutItem>().ToList();
        if (!menu.Select(i => i.Text).SequenceEqual(expected))
            throw new InvalidOperationException("The project menu texts differ from the menu bar's.");
        foreach (var item in menu)
            if (ProjectMenuCommand((string)item.Tag) is null)
                throw new InvalidOperationException($"Project menu item {item.Text} has no command.");
        return $"Project menu: {menu.Count} items match the menu bar, all handled.";
    }
}
