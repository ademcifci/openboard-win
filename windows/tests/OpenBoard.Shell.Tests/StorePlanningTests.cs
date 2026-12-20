using OpenBoard.Core;
using Xunit;

namespace OpenBoard.Shell.Tests;

public sealed class StorePlanningTests
{
    private static string TempStore(out string dir)
    {
        dir = Path.Combine(Path.GetTempPath(), "ob-planning-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, "t.sqlite");
    }

    [Fact]
    public void Delete_removes_an_archived_task()
    {
        var store = TempStore(out var dir);
        try
        {
            var project = StoreClient.CreateProject(store, "Website").Single();
            var lane = StoreClient.LoadBoard(store, project.Id).Lanes[0];
            var task = StoreClient.CreateTask(store, lane.Id, "Old", false).Tasks.Single();
            StoreClient.ArchiveTask(store, project.Id, task.Id);
            Assert.Single(StoreClient.LoadArchivedTasks(store, project.Id));

            StoreClient.DeleteTask(store, project.Id, task.Id);

            Assert.Empty(StoreClient.LoadArchivedTasks(store, project.Id));
            Assert.Empty(StoreClient.LoadBoard(store, project.Id).Tasks);
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    [Fact]
    public void SuggestProjectKey_and_CreateProject_with_key()
    {
        var store = TempStore(out var dir);
        try
        {
            Assert.Equal("GS", StoreClient.SuggestProjectKey(store, "Garden Shed"));
            Assert.Equal("GDN", StoreClient.CreateProject(store, "Garden Shed", "GDN").Single().Key);
            Assert.Throws<InvalidOperationException>(() => StoreClient.CreateProject(store, "Other", "GDN"));
            Assert.Equal("GS", StoreClient.CreateProject(store, "Garden Shed", "").Last().Key);
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    [Fact]
    public void SetModuleArchived_round_trips_and_keeps_tasks()
    {
        var store = TempStore(out var dir);
        try
        {
            var project = StoreClient.CreateProject(store, "Website").Single();
            var module = StoreClient.CreateModule(store, project.Id, "Release").Modules.Single();
            Assert.False(module.Archived);
            var lane = StoreClient.LoadBoard(store, project.Id).Lanes[0];
            var task = StoreClient.CreateTask(store, lane.Id, "Ship", false).Tasks.Single();
            StoreClient.UpdateTaskFields(store, project.Id, task.Id, moduleId: module.Id);

            Assert.True(StoreClient.SetModuleArchived(store, project.Id, module.Id, true).Modules.Single().Archived);
            Assert.Equal(module.Id, StoreClient.LoadBoard(store, project.Id).Tasks.Single().ModuleId);
            Assert.False(StoreClient.SetModuleArchived(store, project.Id, module.Id, false).Modules.Single().Archived);
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }
}
