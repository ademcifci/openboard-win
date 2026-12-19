using OpenBoard.Core;
using Xunit;

namespace OpenBoard.Shell.Tests;

public sealed class StoreLinksTests
{
    [Fact]
    public void Links_add_load_and_remove_over_the_real_core()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ob-links-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var store = Path.Combine(dir, "t.sqlite");
        try
        {
            var project = StoreClient.CreateProject(store, "Website").Single();
            var lane = StoreClient.LoadBoard(store, project.Id).Lanes[1];
            StoreClient.CreateTask(store, lane.Id, "Second", false);
            var tasks = StoreClient.CreateTask(store, lane.Id, "First", false).Tasks;
            var first = tasks.Single(t => t.Title == "First");
            var second = tasks.Single(t => t.Title == "Second");

            var board = StoreClient.AddLink(store, project.Id, first.Id, LinkKind.Blocks, second.Id);

            Assert.Equal(1, board.Blocked[second.Id]);
            Assert.False(board.Blocked.ContainsKey(first.Id));
            var blocker = Assert.Single(StoreClient.LoadLinks(store, first.Id));
            Assert.Equal(("blocks", "out", second.Id, "Second"), (blocker.Kind, blocker.Direction, blocker.TaskId, blocker.Title));
            Assert.Equal(project.Id, blocker.ProjectId);
            var blocked = Assert.Single(StoreClient.LoadLinks(store, second.Id));
            Assert.Equal(("in", first.Id), (blocked.Direction, blocked.TaskId));
            Assert.Equal("WEB-2", blocked.DisplayId);

            StoreClient.AddLink(store, project.Id, first.Id, LinkKind.Evidence, "https://example.com/spec");
            var evidence = StoreClient.LoadLinks(store, first.Id).Single(l => l.Kind == "evidence");
            Assert.Equal(("https://example.com/spec", string.Empty), (evidence.TargetRef, evidence.TaskId));

            var refused = Assert.Throws<InvalidOperationException>(
                () => StoreClient.AddLink(store, project.Id, second.Id, LinkKind.Blocks, first.Id));
            Assert.Contains("cycle", refused.Message);
            Assert.Throws<InvalidOperationException>(
                () => StoreClient.AddLink(store, project.Id, first.Id, LinkKind.Relates, first.Id));

            board = StoreClient.RemoveLink(store, project.Id, first.Id, LinkKind.Blocks, second.Id);
            Assert.Empty(board.Blocked);
            StoreClient.RemoveLink(store, project.Id, first.Id, LinkKind.Evidence, "https://example.com/spec");
            Assert.Empty(StoreClient.LoadLinks(store, first.Id));
            Assert.Throws<InvalidOperationException>(
                () => StoreClient.RemoveLink(store, project.Id, first.Id, LinkKind.Blocks, second.Id));
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public void Outside_links_of_a_task_without_any_are_empty_over_the_real_core()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ob-outside-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var store = Path.Combine(dir, "t.sqlite");
        try
        {
            var project = StoreClient.CreateProject(store, "Website").Single();
            var lane = StoreClient.LoadBoard(store, project.Id).Lanes[0];
            var task = StoreClient.CreateTask(store, lane.Id, "Mirror", false).Tasks.Single();
            Assert.Empty(StoreClient.LoadOutsideLinks(store, task.Id)); // links with items are covered by the core's FFI test
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }
}
