using OpenBoard.Core;

namespace OpenBoard.Shell;

public static class ShellTaskCommands
{
    /// <summary>Moves the task one lane left or right; null (and nothing changes) at the first or last lane.</summary>
    public static BoardSnapshot? NudgeLane(
        string storePath,
        string projectId,
        BoardSnapshot board,
        TaskSummary task,
        int delta)
    {
        var lanes = board.Lanes.OrderBy(lane => lane.SortOrder).ToList();
        var index = lanes.FindIndex(lane => lane.Id == task.LaneId);
        if (index < 0)
        {
            throw new InvalidOperationException("Task lane not found.");
        }

        var target = index + delta;
        if (target < 0 || target >= lanes.Count)
        {
            return null;
        }

        return StoreClient.MoveTask(storePath, task.Id, lanes[target].Id, 0);
    }

    public static BoardSnapshot MarkDone(string storePath, string projectId, string taskId) =>
        StoreClient.MarkDone(storePath, projectId, taskId);

    public static BoardSnapshot Archive(string storePath, string projectId, string taskId) =>
        StoreClient.ArchiveTask(storePath, projectId, taskId);

    public static BoardSnapshot Delete(string storePath, string projectId, string taskId) =>
        StoreClient.DeleteTask(storePath, projectId, taskId);
}