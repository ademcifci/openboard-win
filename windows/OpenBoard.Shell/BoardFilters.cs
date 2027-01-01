using OpenBoard.Core;

namespace OpenBoard.Shell;

public sealed record NewItemFields(string Kind, string Priority, string? ModuleId, List<string> LabelIds);

public sealed record BoardFilterState(string[] Kinds, string[] Priorities, string[] LabelIds, string? ModuleId, bool HideDone, bool DueSoon);

/// <summary>Board filters: OR inside a category, AND across categories (as on the Mac).</summary>
public sealed class BoardFilters
{
    public HashSet<string> Kinds { get; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> Priorities { get; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> LabelIds { get; } = [];
    public string? ModuleId { get; set; }
    public bool HideDone { get; set; }
    public bool DueSoon { get; set; }

    public bool IsActive =>
        Kinds.Count > 0 || Priorities.Count > 0 || LabelIds.Count > 0
        || ModuleId is not null || HideDone || DueSoon;

    /// <summary>What to remember for a project; null when no filter is on.</summary>
    public BoardFilterState? Save() => IsActive
        ? new BoardFilterState([.. Kinds], [.. Priorities], [.. LabelIds], ModuleId, HideDone, DueSoon)
        : null;

    public void Load(BoardFilterState? state)
    {
        Clear();
        if (state is null) return;
        foreach (var kind in state.Kinds ?? []) Kinds.Add(kind);
        foreach (var priority in state.Priorities ?? []) Priorities.Add(priority);
        foreach (var id in state.LabelIds ?? []) LabelIds.Add(id);
        ModuleId = state.ModuleId;
        HideDone = state.HideDone;
        DueSoon = state.DueSoon;
    }

    public bool ScopeIsActive => ModuleId is not null || LabelIds.Count > 0;

    /// <summary>What a new work item starts with, so the filters do not hide it: what a new item has anyway when
    /// that passes, else the first that does, in the menus' order (highest priority first). Takes the module and labels.</summary>
    public NewItemFields NewItem() => new(
        Pick(Kinds, "task", "bug", "feature", "improvement"),
        Pick(Priorities, "none", "urgent", "high", "medium", "low"),
        ModuleId,
        [.. LabelIds]);

    // menu[0] is the plain default.
    private static string Pick(HashSet<string> filter, params string[] menu) =>
        filter.Count == 0 ? menu[0] : menu.FirstOrDefault(filter.Contains) ?? menu[0];

    public void Clear()
    {
        Kinds.Clear();
        Priorities.Clear();
        HideDone = false;
        DueSoon = false;
        ClearScope();
    }

    public void ClearScope()
    {
        ModuleId = null;
        LabelIds.Clear();
    }

    /// <summary>Drop label and module filters whose ids no longer exist; true if anything was removed.</summary>
    public bool Prune(ISet<string> labelIds, ISet<string> moduleIds)
    {
        var removed = LabelIds.RemoveWhere(id => !labelIds.Contains(id)) > 0;
        if (ModuleId is not null && !moduleIds.Contains(ModuleId))
        {
            ModuleId = null;
            removed = true;
        }

        return removed;
    }

    public static void Toggle(HashSet<string> set, string value)
    {
        if (!set.Add(value))
        {
            set.Remove(value);
        }
    }

    public bool Matches(TaskSummary task, ISet<string> doneLaneIds, DateOnly today)
    {
        if (Kinds.Count > 0 && !Kinds.Contains(task.Kind)) return false;
        if (Priorities.Count > 0 && !Priorities.Contains(task.Priority)) return false;
        if (HideDone && doneLaneIds.Contains(task.LaneId)) return false;
        if (DueSoon && !IsDueWithinWeek(task, today)) return false;
        if (ModuleId is not null && task.ModuleId != ModuleId) return false;
        if (LabelIds.Count > 0 && !task.LabelIds.Any(LabelIds.Contains)) return false;
        return true;
    }

    private static bool IsDueWithinWeek(TaskSummary task, DateOnly today) =>
        DateOnly.TryParse(task.DueDate, out var due) && due >= today && due <= today.AddDays(7);
}
