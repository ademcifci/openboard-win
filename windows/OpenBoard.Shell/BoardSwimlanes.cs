using OpenBoard.Core;

namespace OpenBoard.Shell;

/// <summary>One swimlane row of a grouped board. <see cref="ValueId"/> is the module or label id (null for "No Module" and
/// "No Label"); <see cref="Priority"/> is the priority name in priority mode.</summary>
public sealed record SwimlaneRow(string Key, string Title, string Mode, string? ValueId, string? Priority, string? Color);

/// <summary>What dropping a card into another row changes. <see cref="Kind"/> is "module", "priority" or "label".</summary>
public sealed record SwimlaneChange(string Kind, string? FromId, string? ToId);

/// <summary>Pure rules for the swimlane board, after upstream's: None, Module, Priority or Label; every row is shown, empty or not.</summary>
public static class BoardSwimlanes
{
    public const string None = "none", Module = "module", Priority = "priority", Label = "label";
    private static readonly string[] PriorityOrder = ["urgent", "high", "medium", "low", "none"];

    public static bool IsGrouped(string? mode) => mode is Module or Priority or Label;

    public static IReadOnlyList<SwimlaneRow> Rows(string mode, IEnumerable<LabelSummary> labels, IEnumerable<ModuleSummary> modules)
    {
        if (mode == Priority)
        {
            return [.. PriorityOrder.Select(p => new SwimlaneRow($"priority:{p}", p == "none" ? "No priority" : char.ToUpperInvariant(p[0]) + p[1..], mode, null, p, null))];
        }

        if (mode == Label)
        {
            return [.. labels.Select(l => new SwimlaneRow($"label:{l.Id}", l.Name, mode, l.Id, null, l.Color)), new("label:none", "No label", mode, null, null, null)];
        }

        if (mode == Module)
        {
            return [.. modules.Select(m => new SwimlaneRow($"module:{m.Id}", m.Name, mode, m.Id, null, null)), new("module:none", "No module", mode, null, null, null)];
        }

        return [];
    }

    /// <summary>Whether the task belongs in the row. In label mode a task with several labels is in several rows.</summary>
    public static bool Matches(TaskSummary task, SwimlaneRow row) => row.Mode switch
    {
        Priority => task.Priority == row.Priority,
        Label => row.ValueId is null ? task.LabelIds.Count == 0 : task.LabelIds.Contains(row.ValueId),
        _ => (string.IsNullOrEmpty(task.ModuleId) ? null : task.ModuleId) == row.ValueId,
    };

    /// <summary>What moving a card from one row to another changes; null when it stays in its row (or there are no rows).</summary>
    public static SwimlaneChange? Change(SwimlaneRow? from, SwimlaneRow? to)
    {
        if (to is null || from?.Key == to.Key)
        {
            return null;
        }

        return to.Mode switch
        {
            Priority => new(Priority, null, to.Priority),
            Label => new(Label, from?.ValueId, to.ValueId),
            _ => new(Module, null, to.ValueId),
        };
    }

    /// <summary>The core's task order index for a drop into a cell: <paramref name="slot"/> counts the cell's cards, the result counts the lane's.</summary>
    public static uint LaneIndex(IReadOnlyList<string> laneOrder, IReadOnlyList<string> cellOrder, uint slot)
    {
        if (slot < cellOrder.Count)
        {
            return (uint)Math.Max(0, laneOrder.ToList().IndexOf(cellOrder[(int)slot]));
        }

        return cellOrder.Count == 0 ? (uint)laneOrder.Count : (uint)(laneOrder.ToList().IndexOf(cellOrder[^1]) + 1);
    }
}
