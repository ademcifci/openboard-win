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
    public void SetBoard_points_the_selection_at_the_new_copy()
    {
        var session = new AppSession();
        var before = Board(1, "child");
        before.Tasks[0].ParentId = "deleted-parent";
        session.SetBoard(before);
        session.SelectTask(before.Tasks[0]);

        var after = Board(2, "child");
        session.SetBoard(after);

        Assert.Same(after.Tasks[0], session.SelectedTask);
        Assert.Null(session.SelectedTask!.ParentId);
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
    public void Sidebar_scope_and_toolbar_filters_do_not_clear_each_other()
    {
        var session = new AppSession();
        session.ChangeFilters(f => { f.Kinds.Add("bug"); f.Priorities.Add("high"); f.HideDone = true; });
        session.SetBoardScope("mod-1", null);
        session.ToggleLabelScope("lbl-1");
        session.SetBoardListView(true);

        Assert.Null(session.ModuleFilterId);
        Assert.Contains("lbl-1", session.LabelFilterIds);
        Assert.Contains("bug", session.Filters.Kinds);
        Assert.Contains("high", session.Filters.Priorities);
        Assert.True(session.Filters.HideDone);

        session.ChangeFilters(f => f.Kinds.Clear());
        Assert.Contains("high", session.Filters.Priorities);
        Assert.Contains("lbl-1", session.LabelFilterIds);
    }

    [Fact]
    public void Filter_changes_raise_BoardDisplayChanged()
    {
        var session = new AppSession();
        var raised = 0;
        session.BoardDisplayChanged += () => raised++;

        session.ChangeFilters(f => f.DueSoon = true);
        session.SetBoardListView(true);
        session.SetBoardListView(true);
        session.ClearFilters();
        session.ClearFilters();

        Assert.Equal(3, raised);
    }

    [Fact]
    public void SetProject_resets_scope_and_data_version()
    {
        var session = new AppSession();
        session.SetProject(SampleProject());
        session.SetBoard(Board(5, "t1"));
        session.SetBoardScope("mod", "lbl");
        session.ChangeFilters(f => { f.Kinds.Add("bug"); f.DueSoon = true; });
        session.SelectTask(session.Board!.Tasks[0]);

        session.SetProject(null);
        Assert.False(session.Filters.IsActive);

        Assert.Null(session.Project);
        Assert.Null(session.Board);
        Assert.Null(session.SelectedTask);
        Assert.Equal(-1, session.DataVersion);
        Assert.Null(session.ModuleFilterId);
        Assert.Empty(session.LabelFilterIds);
    }

    [Fact]
    public void Filters_are_restored_per_project()
    {
        var store = new Dictionary<string, BoardFilterState?>();
        var session = new AppSession { LoadFilters = id => store.GetValueOrDefault(id), SaveFilters = (id, s) => store[id] = s };
        session.SetProject(SampleProject("a"));
        session.ChangeFilters(f => f.Priorities.Add("high"));
        session.SetProject(SampleProject("b"));
        Assert.False(session.Filters.IsActive);
        session.ChangeFilters(f => f.HideDone = true);
        session.SetProject(SampleProject("a"));
        Assert.Contains("high", session.Filters.Priorities);
        Assert.False(session.Filters.HideDone);
        session.SetProject(null);
        Assert.False(session.Filters.IsActive);
        Assert.Equal(2, store.Count);
    }

    [Fact]
    public void Clearing_filters_removes_the_saved_entry()
    {
        var store = new Dictionary<string, BoardFilterState?>();
        var session = new AppSession { LoadFilters = id => store.GetValueOrDefault(id), SaveFilters = (id, s) => store[id] = s };
        session.SetProject(SampleProject("a"));
        session.ChangeFilters(f => f.DueSoon = true);
        Assert.NotNull(store["a"]);
        session.ClearFilters();
        Assert.Null(store["a"]);
    }
}
