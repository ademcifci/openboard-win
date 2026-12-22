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
    private void CycleProject(int delta)
    {
        var next = ShellNav.CycleProject(delta);
        if (next is null)
        {
            return;
        }

        OpenProject(next, tab: ShellNav.ActiveTab);
    }

    public void OpenProjectById(string projectId, string? selectedTaskId = null)
    {
        var project = _projects.FirstOrDefault(project => project.Id == projectId);
        if (project is not null)
        {
            OpenProject(project, selectedTaskId);
        }
    }

    public void ShowHome()
    {
        if (!CanLeaveDirtyInspector())
        {
            return;
        }

        if (!ShellNav.TryShowHome(Session.InspectorHasUnsavedChanges).Allowed)
        {
            return;
        }

        TaskPanelColumn.Width = new GridLength(0);
        TaskPanelColumn.MinWidth = 0;
        TaskPanelHost.Visibility = Visibility.Collapsed;
        InspectorScrim.Visibility = Visibility.Collapsed;
        RestoreDockedInspectorLayout();
        SetContentHostColumnSpan(dockedInspector: false);
        StopStorePoll();
        HideSpaceComposer();
        Title = "OpenBoard";
        SetSpacesChromeVisible(home: true);
        ApplyProjectTheme(null);
        RefreshSidebarProjects();
        HighlightActiveProject();
        RebuildSidebarNav();
        RootFrame.Navigate(typeof(MainPage));
    }

    /// <summary>Kanban or List for the open project: shown now and remembered on this PC for that project.</summary>
    internal void SetProjectLayout(bool list)
    {
        Session.SetBoardListView(list);
        if (ShellNav.ActiveProject is { } p) AppPreferences.UpdateBoard(p.Id, d => d with { ListLayout = list });
    }

    public void OpenProject(
        ProjectSummary project,
        string? selectedTaskId = null,
        ProjectPageTab tab = ProjectPageTab.Board)
    {
        var frame = RootFrame.CurrentSourcePageType == typeof(ProjectPage)
            ? ShellFrameKind.ProjectPage
            : RootFrame.Content is MainPage
                ? ShellFrameKind.Home
                : ShellFrameKind.Other;

        var wasNew = ShellNav.ActiveProject?.Id != project.Id;
        var result = ShellNav.TryOpenProject(
            project,
            tab,
            selectedTaskId,
            Session.InspectorHasUnsavedChanges,
            frame);

        if (!result.Allowed)
        {
            if (result.BlockReason == NavigationBlockReason.InspectorDirty)
            {
                CanLeaveDirtyInspector();
            }

            return;
        }

        if (result.NoFurtherWork)
        {
            return;
        }

        AppPreferences.LastProjectId = project.Id;
        if (wasNew)
        {
            Session.SetBoardListView(AppPreferences.Board(project.Id).ListLayout ?? AppPreferences.DefaultBoardListView);
        }

        Title = $"{project.Name} — OpenBoard";
        SetSpacesChromeVisible(home: false);
        StartStorePoll();
        ApplyProjectTheme(project);
        ApplyTaskPanelChrome();
        RebuildSidebarNav();
        RefreshSidebarProjects();
        HighlightActiveProject();
        SyncNavTabs();
        NavigateProjectTab(selectedTaskId);
    }

    private void NavigateProjectTab(string? selectedTaskId = null)
    {
        if (ShellNav.ActiveProject is null)
        {
            return;
        }

        var args = ShellNav.BuildArgs(selectedTaskId);
        Session.SyncProjectContext(args);

        if (RootFrame.Content is ProjectPage projectPage)
        {
            projectPage.NavigateTab(args);
            return;
        }

        RootFrame.Navigate(typeof(ProjectPage), args);
    }

    internal void NotifyProjectChanged(ProjectSummary? project, ProjectPageTab tab)
    {
        ShellNav.NotifyProjectChanged(project, tab);
        if (project is null)
        {
            SetSpacesChromeVisible(home: true);
        }
        else
        {
            SetSpacesChromeVisible(home: false);
        }

        ApplyProjectTheme(project);
        ApplyTaskPanelChrome();
        RefreshSidebarProjects();
        HighlightActiveProject();
        RebuildSpaceDots();
        RebuildSidebarNav();
    }

    public void FocusBoardWithModule(string moduleId)
    {
        if (ShellNav.ActiveProject is null)
        {
            return;
        }

        ShellNav.SetTab(ProjectPageTab.Board);
        Session.SetBoardScope(moduleId, null);
        RebuildSidebarNav();
        NavigateProjectTab();
    }

    public void FocusBoardWithLabel(string labelId)
    {
        if (ShellNav.ActiveProject is null)
        {
            return;
        }

        ShellNav.SetTab(ProjectPageTab.Board);
        Session.ToggleLabelScope(labelId);
        RebuildSidebarNav();
        NavigateProjectTab();
    }

    private void AddTabAccelerator(VirtualKey key, ProjectPageTab tab)
    {
        var accel = new KeyboardAccelerator
        {
            Key = key,
            Modifiers = VirtualKeyModifiers.Control,
        };
        accel.Invoked += (_, _) =>
        {
            if (ShellNav.ActiveProject is null)
            {
                return;
            }

            SwitchTab(tab);
        };
        RootGrid.KeyboardAccelerators.Add(accel);
    }

    private void SwitchTab(ProjectPageTab tab)
    {
        if (ShellNav.ActiveProject is null)
        {
            return;
        }

        ShellNav.SetTab(tab);
        RebuildSidebarNav();
        NavigateProjectTab();
    }

    private void OnSidebarProjectItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not SidebarProjectRow row)
        {
            return;
        }

        OpenSidebarProject(row.Id);
    }

    private void OnSidebarProjectSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        // ItemClick opens the space; selection is for highlight only.
    }

    private void OpenSidebarProject(string projectId)
    {
        var project = _projects.FirstOrDefault(project => project.Id == projectId);
        if (project is null)
        {
            return;
        }

        OpenProject(project, tab: ProjectPageTab.Board);
    }
}