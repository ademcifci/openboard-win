using OpenBoard.Core;

namespace OpenBoard.Shell;

public enum ShellFrameKind
{
    Home,
    ProjectPage,
    Other,
}

public enum NavigationBlockReason
{
    None,
    InspectorDirty,
}

public readonly record struct NavigationResult(
    bool Allowed,
    NavigationBlockReason BlockReason = NavigationBlockReason.None,
    bool NoFurtherWork = false);

public sealed class NavigationChangedEventArgs : EventArgs
{
    public bool IsHome { get; init; }
    public ProjectSummary? Project { get; init; }
    public ProjectPageTab Tab { get; init; }
    public bool NewProject { get; init; }
}

/// <summary>Single source for active project/tab; updates <see cref="AppSession"/>.</summary>
public sealed class ShellNavigation
{
    private readonly AppSession _session;
    private readonly ShellProjects _projects;

    public ShellNavigation(AppSession session, ShellProjects projects)
    {
        _session = session;
        _projects = projects;
    }

    public ProjectSummary? ActiveProject { get; private set; }

    public ProjectPageTab ActiveTab { get; private set; } = ProjectPageTab.Board;

    public bool IsHome => ActiveProject is null;

    public event Action<NavigationChangedEventArgs>? NavigationChanged;

    public NavigationResult TryShowHome(bool inspectorDirty)
    {
        if (inspectorDirty)
        {
            return new NavigationResult(false, NavigationBlockReason.InspectorDirty);
        }

        ApplyShowHome();
        return new NavigationResult(true);
    }

    public void ApplyShowHome()
    {
        ActiveProject = null;
        ActiveTab = ProjectPageTab.Board;
        _session.SetProject(null);
        RaiseChanged(newProject: false);
    }

    public NavigationResult TryOpenProject(
        ProjectSummary project,
        ProjectPageTab tab,
        string? selectedTaskId,
        bool inspectorDirty,
        ShellFrameKind frameKind)
    {
        if (ActiveProject?.Id != project.Id && inspectorDirty)
        {
            return new NavigationResult(false, NavigationBlockReason.InspectorDirty);
        }

        if (ActiveProject?.Id == project.Id
            && ActiveTab == tab
            && frameKind == ShellFrameKind.ProjectPage
            && string.IsNullOrEmpty(selectedTaskId))
        {
            return new NavigationResult(true, NoFurtherWork: true);
        }

        ApplyOpenProject(project, tab);
        return new NavigationResult(true);
    }

    public void ApplyOpenProject(ProjectSummary project, ProjectPageTab tab)
    {
        var newProject = ActiveProject?.Id != project.Id;
        ActiveProject = project;
        ActiveTab = tab;
        if (newProject)
        {
            _session.ClearBoardScope();
        }

        RaiseChanged(newProject);
    }

    public void ReplaceActiveProject(ProjectSummary project) => ActiveProject = project;

    public ProjectSummary? CycleProject(int delta)
    {
        var list = _projects.Projects;
        if (list.Count == 0)
        {
            return null;
        }

        if (ActiveProject is null)
        {
            return list[0];
        }

        var index = list.ToList().FindIndex(project => project.Id == ActiveProject.Id);
        if (index < 0)
        {
            return null;
        }

        var next = (index + delta + list.Count) % list.Count;
        return list[next];
    }

    public void SetTab(ProjectPageTab tab)
    {
        if (ActiveProject is null)
        {
            return;
        }

        ActiveTab = tab;
        RaiseChanged(newProject: false);
    }

    public void NotifyProjectChanged(ProjectSummary? project, ProjectPageTab tab)
    {
        ActiveProject = project;
        ActiveTab = tab;
        RaiseChanged(newProject: false);
    }

    public ProjectNavigationArgs BuildArgs(string? selectedTaskId, ProjectPageTab? tabOverride = null)
    {
        if (ActiveProject is null)
        {
            throw new InvalidOperationException("No active project.");
        }

        return new ProjectNavigationArgs
        {
            Project = ActiveProject,
            StorePath = _projects.StorePath,
            SelectedTaskId = selectedTaskId,
            Tab = tabOverride ?? ActiveTab,
        };
    }

    private void RaiseChanged(bool newProject) =>
        NavigationChanged?.Invoke(new NavigationChangedEventArgs
        {
            IsHome = IsHome,
            Project = ActiveProject,
            Tab = ActiveTab,
            NewProject = newProject,
        });
}