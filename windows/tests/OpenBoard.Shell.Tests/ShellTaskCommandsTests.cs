using OpenBoard.Core;
using OpenBoard.Shell;
using Xunit;

namespace OpenBoard.Shell.Tests;

public sealed class ShellTaskCommandsTests
{
    [Fact]
    public void ChangedElsewhere_sees_panel_fields_only()
    {
        TaskSummary Task() => new() { Id = "t", Title = "A", Notes = "n", LabelIds = ["x"], SortOrder = 1 };
        Assert.False(ShellTaskCommands.ChangedElsewhere(Task(), Task())); // equal lists, different instances
        var moved = Task();
        moved.SortOrder = 5; // reordering on the board is not a panel change
        Assert.False(ShellTaskCommands.ChangedElsewhere(Task(), moved));
        var renamed = Task();
        renamed.Title = "B";
        Assert.True(ShellTaskCommands.ChangedElsewhere(Task(), renamed));
        var relabeled = Task();
        relabeled.LabelIds = ["y"];
        Assert.True(ShellTaskCommands.ChangedElsewhere(Task(), relabeled));
        Assert.True(ShellTaskCommands.ChangedElsewhere(null, Task()));
    }

    [Fact]
    public void MarkDone_clears_task_from_open_board()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ob-task-cmd-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var store = Path.Combine(dir, "t.sqlite");
        try
        {
            var project = StoreClient.CreateProject(store, "P").Single();
            var lane = StoreClient.LoadBoard(store, project.Id).Lanes[0];
            var board = StoreClient.CreateTask(store, lane.Id, "Do me");
            var task = board.Tasks.Single();

            var after = ShellTaskCommands.MarkDone(store, project.Id, task.Id);

            var done = after.Tasks.Single(t => t.Id == task.Id);
            Assert.NotNull(done.CompletedAt);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public void NudgeLane_moves_one_lane_and_does_nothing_at_either_end()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ob-task-cmd-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var store = Path.Combine(dir, "t.sqlite");
        try
        {
            var project = StoreClient.CreateProject(store, "P").Single();
            var lanes = StoreClient.LoadBoard(store, project.Id).Lanes.OrderBy(l => l.SortOrder).ToList();
            Assert.True(lanes.Count >= 2);
            var board = StoreClient.CreateTask(store, lanes[0].Id, "Move me");
            var task = board.Tasks.Single();

            Assert.Null(ShellTaskCommands.NudgeLane(store, project.Id, board, task, -1));
            Assert.Equal(lanes[0].Id, StoreClient.LoadBoard(store, project.Id).Tasks.Single().LaneId);

            board = ShellTaskCommands.NudgeLane(store, project.Id, board, task, +1)!;
            task = board.Tasks.Single();
            Assert.Equal(lanes[1].Id, task.LaneId);

            var last = StoreClient.MoveTask(store, task.Id, lanes[^1].Id, 0);
            Assert.Null(ShellTaskCommands.NudgeLane(store, project.Id, last, last.Tasks.Single(), +1));
            Assert.Equal(lanes[^1].Id, StoreClient.LoadBoard(store, project.Id).Tasks.Single().LaneId);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }
}