using OpenBoard.Core;

namespace OpenBoard.Shell;

/// <summary>Parent and child work items, worked out from the board's tasks (none of them archived), as upstream counts them.</summary>
public static class Subtasks
{
    /// <summary>The direct subtasks in board order: lane by lane, then each lane's order.</summary>
    public static List<TaskSummary> Of(BoardSnapshot board, string parentId)
    {
        var lanes = board.Lanes.ToDictionary(lane => lane.Id, lane => lane.SortOrder);
        return board.Tasks.Where(task => task.ParentId == parentId)
            .OrderBy(task => lanes.GetValueOrDefault(task.LaneId)).ThenBy(task => task.SortOrder).ToList();
    }

    // ponytail: scans the board once per card; index by parent if a very large board draws slowly.
    public static (int Done, int Total) Progress(BoardSnapshot board, string parentId)
    {
        var done = 0;
        var total = 0;
        foreach (var task in board.Tasks)
        {
            if (task.ParentId != parentId) continue;
            total++;
            // Done is the lane's status: an imported done task can have no completion time.
            if (board.Lanes.Any(lane => lane.Id == task.LaneId && lane.Status == "done")) done++;
        }

        return (done, total);
    }

    public static string ProgressText((int Done, int Total) progress) =>
        $"{progress.Done} of {progress.Total} subtask{(progress.Total == 1 ? "" : "s")} done";

    /// <summary>The tasks that can be <paramref name="id"/>'s parent: not itself and not below it. The core checks again.</summary>
    public static List<TaskSummary> ParentCandidates(IReadOnlyList<TaskSummary> tasks, string id)
    {
        var parents = tasks.ToDictionary(task => task.Id, task => task.ParentId);
        bool Below(string task)
        {
            var seen = new HashSet<string>();
            for (string? at = task; at is not null && seen.Add(at); at = parents.GetValueOrDefault(at))
            {
                if (at == id) return true;
            }

            return false;
        }

        return tasks.Where(task => !Below(task.Id)).OrderBy(task => task.Number).ToList();
    }
}
