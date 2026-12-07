using OpenBoard.Core;
using OpenBoard.Shell;
using Xunit;

namespace OpenBoard.Shell.Tests;

public sealed class ShellNavigationTests
{
  private static ProjectSummary Project(string id = "p1") =>
        new() { Id = id, Name = "Test", Key = "T" };

    [Fact]
    public void TryShowHome_blocks_when_inspector_dirty()
    {
        var session = new AppSession();
        session.SetInspectorDirty(true);
        var nav = new ShellNavigation(session, new ShellProjects());

        var result = nav.TryShowHome(inspectorDirty: true);

        Assert.False(result.Allowed);
        Assert.Equal(NavigationBlockReason.InspectorDirty, result.BlockReason);
    }

    [Fact]
    public void TryOpenProject_no_op_when_same_project_tab_and_on_project_page()
    {
        var session = new AppSession();
        var projects = new ShellProjects();
        projects.SetStorePath("C:\\x\\store.sqlite");
        var nav = new ShellNavigation(session, projects);
        var project = Project();
        nav.ApplyOpenProject(project, ProjectPageTab.Board);

        var result = nav.TryOpenProject(
            project,
            ProjectPageTab.Board,
            selectedTaskId: null,
            inspectorDirty: false,
            ShellFrameKind.ProjectPage);

        Assert.True(result.Allowed);
        Assert.True(result.NoFurtherWork);
    }

    [Fact]
    public void TryOpenProject_allows_same_project_when_inspector_dirty()
    {
        var session = new AppSession();
        var projects = new ShellProjects();
        projects.SetStorePath("C:\\x\\store.sqlite");
        var nav = new ShellNavigation(session, projects);
        var first = Project("a");
        nav.ApplyOpenProject(first, ProjectPageTab.Board);
        session.SetInspectorDirty(true);

        var result = nav.TryOpenProject(
            first,
            ProjectPageTab.Overview,
            selectedTaskId: null,
            inspectorDirty: true,
            ShellFrameKind.ProjectPage);

        Assert.True(result.Allowed);
    }

    [Fact]
    public void TryOpenProject_blocks_when_inspector_dirty_and_switching_project()
    {
        var session = new AppSession();
        var projects = new ShellProjects();
        projects.SetStorePath("C:\\x\\store.sqlite");
        var nav = new ShellNavigation(session, projects);
        var first = Project("a");
        var second = Project("b");
        nav.ApplyOpenProject(first, ProjectPageTab.Board);
        session.SetInspectorDirty(true);

        var result = nav.TryOpenProject(
            second,
            ProjectPageTab.Board,
            selectedTaskId: null,
            inspectorDirty: true,
            ShellFrameKind.Home);

        Assert.False(result.Allowed);
        Assert.Equal(NavigationBlockReason.InspectorDirty, result.BlockReason);
    }

    [Fact]
    public void CycleProject_wraps_and_returns_first_from_home()
    {
        var session = new AppSession();
        var store = new ShellProjects(_ => [Project("a"), Project("b")]);
        store.SetStorePath("C:\\s.sqlite");
        store.Reload();
        var nav = new ShellNavigation(session, store);

        Assert.Equal("a", nav.CycleProject(1)?.Id);
        nav.ApplyOpenProject(Project("a"), ProjectPageTab.Board);
        Assert.Equal("b", nav.CycleProject(1)?.Id);
        nav.ApplyOpenProject(Project("b"), ProjectPageTab.Board);
        Assert.Equal("a", nav.CycleProject(1)?.Id);
    }
}