using OpenBoard.Core;
using OpenBoard.Shell;
using Xunit;

namespace OpenBoard.Shell.Tests;

public sealed class AppSessionTests
{
    private static BoardSnapshot Board(long version, params string[] taskIds) =>
        new()
        {
            DataVersion = version,
            Tasks = taskIds.Select(id => new TaskSummary { Id = id, Title = id }).ToList(),
        };

  private static ProjectNavigationArgs SampleProject(string id = "p1") =>
        new()
        {
            Project = new ProjectSummary { Id = id, Name = "Test", Key = "TST" },
            StorePath = "C:\\fake\\store.sqlite",
        };

    [Fact]
    public void TryApplyExternalBoard_defers_when_inspector_dirty()
    {
        var session = new AppSession();
        session.SetBoard(Board(1, "t1"));
        session.SelectTask(session.Board!.Tasks[0]);
        session.SetInspectorDirty(true);

        var applied = session.TryApplyExternalBoard(Board(2, "t1"));

        Assert.False(applied);
        Assert.Equal(2, session.DataVersion);
        Assert.NotNull(session.Board);
        Assert.Equal("t1", session.SelectedTask?.Id);
    }

    [Fact]
    public void FlushPendingExternalBoard_replays_after_inspector_clean()
    {
        var session = new AppSession();
        session.SetBoard(Board(1, "t1"));
        session.SelectTask(session.Board!.Tasks[0]);
        session.SetInspectorDirty(true);
        session.TryApplyExternalBoard(Board(2, "t1", "t2"));

        var boardUpdated = 0;
        session.BoardUpdated += _ => boardUpdated++;

        session.SetInspectorDirty(false);

        Assert.Equal(1, boardUpdated);
        Assert.Equal(2, session.Board!.Tasks.Count);
    }

    [Fact]
    public void External_board_seen_during_a_mutation_or_drag_is_replayed_when_it_ends()
    {
        var session = new AppSession();
        session.SetBoard(Board(1, "t1"));
        var boardUpdated = 0;
        session.BoardUpdated += _ => boardUpdated++;

        session.PushDeferRefresh();
        session.TryApplyExternalBoard(Board(2, "t1", "t2"));
        session.PopDeferRefresh();
        Assert.Equal(1, boardUpdated);

        session.DragActive = true;
        session.TryApplyExternalBoard(Board(3, "t1", "t2", "t3"));
        session.DragActive = false;
        Assert.Equal(2, boardUpdated);
    }

    [Fact]
    public void SetBoard_clears_selection_when_task_missing()
    {
        var session = new AppSession();
        session.SetBoard(Board(1, "gone"));
        session.SelectTask(new TaskSummary { Id = "gone" });
        session.SetBoard(Board(2, "other"));

        Assert.Null(session.SelectedTask);
    }

    [Fact]
    public void SetBoardDisplay_clears_scope_when_filter_changes()
    {
        var session = new AppSession();
        session.SetBoardScope("mod-1", "lbl-1");
        session.SetBoardDisplay(listView: false, filter: "pinned");

        Assert.Null(session.ModuleFilterId);
        Assert.Empty(session.LabelFilterIds);
    }

    [Fact]
    public void SetProject_resets_scope_and_data_version()
    {
        var session = new AppSession();
        session.SetProject(SampleProject());
        session.SetBoard(Board(5, "t1"));
        session.SetBoardScope("mod", "lbl");
        session.SelectTask(session.Board!.Tasks[0]);

        session.SetProject(null);

        Assert.Null(session.Project);
        Assert.Null(session.Board);
        Assert.Null(session.SelectedTask);
        Assert.Equal(-1, session.DataVersion);
        Assert.Null(session.ModuleFilterId);
        Assert.Empty(session.LabelFilterIds);
    }
}