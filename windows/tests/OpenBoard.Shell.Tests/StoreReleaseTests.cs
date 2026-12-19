using System.Runtime.InteropServices;
using OpenBoard.Core;
using Xunit;

namespace OpenBoard.Shell.Tests;

public sealed class StoreReleaseTests
{
    [DllImport("openboard_core.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern nint openboard_claim_task(nint path, nint task, nint agent, nint claim, [MarshalAs(UnmanagedType.U1)] bool force);

    [Fact]
    public void Release_hands_a_held_task_back_and_the_board_shows_the_facts()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ob-release-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var store = Path.Combine(dir, "t.sqlite");
        try
        {
            var project = StoreClient.CreateProject(store, "Website").Single();
            var lane = StoreClient.LoadBoard(store, project.Id).Lanes[0];
            var task = StoreClient.CreateTask(store, lane.Id, "Held", false).Tasks.Single();
            Assert.True(task.CreatedAt > 0);
            Assert.False(task.HeldByAgent);

            var json = Marshal.PtrToStringUTF8(openboard_claim_task(
                Marshal.StringToCoTaskMemUTF8(store), Marshal.StringToCoTaskMemUTF8(task.Id),
                Marshal.StringToCoTaskMemUTF8("claude"), 0, false));
            Assert.DoesNotContain("\"error\"", json);
            var held = StoreClient.LoadBoard(store, project.Id).Tasks.Single();
            Assert.True(held.HeldByAgent);
            Assert.Equal("claude", held.Agent);

            var released = StoreClient.ReleaseTask(store, task.Id);
            Assert.False(released.HeldByAgent);
            Assert.False(StoreClient.LoadBoard(store, project.Id).Tasks.Single().HeldByAgent);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public void Restore_change_brings_back_an_earlier_priority_from_history()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ob-restore-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var store = Path.Combine(dir, "t.sqlite");
        try
        {
            var project = StoreClient.CreateProject(store, "Website").Single();
            var lane = StoreClient.LoadBoard(store, project.Id).Lanes[0];
            var task = StoreClient.CreateTask(store, lane.Id, "Ship", false).Tasks.Single();
            StoreClient.UpdateTaskFields(store, project.Id, task.Id, priority: "high");
            StoreClient.UpdateTaskFields(store, project.Id, task.Id, priority: "low");
            var high = StoreClient.LoadTaskHistory(store, task.Id).Single(e => e.Field == "priority" && e.NewValue == "High");
            Assert.True(high.CanRestore);
            Assert.False(StoreClient.LoadTaskHistory(store, task.Id).Single(e => e.Field == "created").CanRestore);

            StoreClient.RestoreChange(store, high.Seq);

            Assert.Equal("high", StoreClient.LoadBoard(store, project.Id).Tasks.Single().Priority);
            Assert.Throws<InvalidOperationException>(() => StoreClient.RestoreChange(store, 999999));
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }
}
