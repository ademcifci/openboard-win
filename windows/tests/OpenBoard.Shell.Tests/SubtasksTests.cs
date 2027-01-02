using OpenBoard.Core;
using OpenBoard.Shell;
using Xunit;

namespace OpenBoard.Shell.Tests;

public class SubtasksTests
{
    private static TaskSummary Item(string id, string? parent = null, string lane = "todo", int number = 0) =>
        new() { Id = id, ParentId = parent, LaneId = lane, Number = number };

    [Fact]
    public void Progress_counts_direct_children_only()
    {
        // Done by the lane's status, with no completion time (as an import can leave it).
        var board = new BoardSnapshot
        {
            Lanes = [new LaneSummary { Id = "shipped", Status = "done" }, new LaneSummary { Id = "todo", Status = "todo" }],
            Tasks = [Item("p"), Item("a", "p", lane: "shipped"), Item("b", "p"), Item("c", "a", lane: "shipped")],
        };
        Assert.Equal((1, 2), Subtasks.Progress(board, "p"));
        Assert.Equal((0, 0), Subtasks.Progress(board, "b"));
        Assert.Equal("1 of 2 subtasks done", Subtasks.ProgressText((1, 2)));
        Assert.Equal("0 of 1 subtask done", Subtasks.ProgressText((0, 1)));
    }

    [Fact]
    public void Of_is_in_board_order()
    {
        var board = new BoardSnapshot
        {
            Lanes = [new LaneSummary { Id = "done", SortOrder = 2 }, new LaneSummary { Id = "todo", SortOrder = 1 }],
            Tasks = [Item("a", "p", lane: "done"), Item("b", "p")],
        };
        Assert.Equal(["b", "a"], Subtasks.Of(board, "p").Select(task => task.Id));
    }

    [Fact]
    public void A_task_and_its_descendants_cannot_be_its_parent()
    {
        TaskSummary[] tasks = [Item("p", number: 1), Item("child", "p", number: 2), Item("grandchild", "child", number: 3), Item("other", number: 4)];
        Assert.Equal(["other"], Subtasks.ParentCandidates(tasks, "p").Select(task => task.Id));
        Assert.Equal(["p", "other"], Subtasks.ParentCandidates(tasks, "child").Select(task => task.Id));
    }

    [Fact]
    public void A_changed_parent_counts_as_changed_elsewhere() =>
        Assert.True(ShellTaskCommands.ChangedElsewhere(Item("a"), Item("a", "p")));

    [Fact]
    public void Saving_keeps_a_parent_it_does_not_mention_and_clears_it_on_request()
    {
        var path = Path.Combine(Path.GetTempPath(), $"ob-subtasks-{Guid.NewGuid():N}.sqlite");
        var project = StoreClient.CreateProject(path, "Subtasks").First();
        var lane = StoreClient.LoadBoard(path, project.Id).Lanes.First();
        SaveTaskRequest Request(string title, string? parent = null) => new() { Title = title, ParentId = parent };
        var parent = StoreClient.CreateTaskWithFields(path, project.Id, lane.Id, Request("Parent"), false);
        var child = StoreClient.CreateTaskWithFields(path, project.Id, lane.Id, Request("Child", parent.Id), false);

        TaskSummary Save(string? to) =>
            StoreClient.SaveTask(path, project.Id, child.Id, Request("Renamed", to)).Tasks.Single(task => task.Id == child.Id);

        Assert.Equal(parent.Id, Save(null).ParentId);
        Assert.Null(Save("").ParentId);
        Assert.Equal(parent.Id, Save(parent.Id).ParentId);
    }
}
