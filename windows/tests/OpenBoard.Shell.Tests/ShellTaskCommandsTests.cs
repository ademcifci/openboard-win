using OpenBoard.Core;
using OpenBoard.Shell;
using Xunit;

namespace OpenBoard.Shell.Tests;

public sealed class ShellTaskCommandsTests
{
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
}