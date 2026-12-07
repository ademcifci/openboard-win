using OpenBoard.Core;
using OpenBoard.Shell;
using Xunit;

namespace OpenBoard.Shell.Tests;

public sealed class AppSessionSyncTests
{
    [Fact]
    public void SyncProjectContext_keeps_label_filters_for_same_project()
    {
        var session = new AppSession();
        var project = new ProjectSummary { Id = "p1", Name = "P", Key = "P" };
        session.SetProject(new ProjectNavigationArgs { Project = project, StorePath = "x" });
        session.SetBoard(new BoardSnapshot { DataVersion = 1 });
        session.SetBoardScope(null, "label-1");

        session.SyncProjectContext(new ProjectNavigationArgs
        {
            Project = project,
            StorePath = "x",
            Tab = ProjectPageTab.Board,
        });

        Assert.Contains("label-1", session.LabelFilterIds);
        Assert.NotNull(session.Board);
    }

    [Fact]
    public void SyncProjectContext_keeps_module_filter_for_same_project()
    {
        var session = new AppSession();
        var project = new ProjectSummary { Id = "p1", Name = "P", Key = "P" };
        session.SetProject(new ProjectNavigationArgs { Project = project, StorePath = "x" });
        session.SetBoard(new BoardSnapshot { DataVersion = 1 });
        session.SetBoardScope("module-1", null);

        session.SyncProjectContext(new ProjectNavigationArgs
        {
            Project = project,
            StorePath = "x",
            Tab = ProjectPageTab.Overview,
        });

        Assert.Equal("module-1", session.ModuleFilterId);
        Assert.NotNull(session.Board);
    }
}