using System.Text.Json.Serialization;

namespace OpenBoard.Shell;

/// <summary>How a board shows its Done lane: in full, as a narrow rail you can click open, or not at all.</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum DoneLaneState { Expanded, Collapsed, Hidden }

/// <summary>How one project's board looks: columns, card fields, density and the Done window.</summary>
public sealed record BoardDisplay
{
    public const string DoneWeek = "week";
    public const string DoneMonth = "month";
    public const string DoneAll = "all";

    public bool ShowBacklog { get; init; } = true;
    public string DoneWindow { get; init; } = DoneMonth;
    public bool ShowTaskId { get; init; } = true;
    public bool ShowPriority { get; init; } = true;
    public bool ShowDueDate { get; init; } = true;
    public bool ShowLabels { get; init; } = true;
    public bool ShowModule { get; init; }
    public bool Compact { get; init; }
    public DoneLaneState DoneLane { get; init; } = DoneLaneState.Expanded;

    /// <summary>True for List, false for Kanban; null follows Settings "Default board layout".</summary>
    public bool? ListLayout { get; init; }

    /// <summary>"none", "module", "priority" or "label": how the Kanban board is split into rows. Only used while Settings turns swimlanes on.</summary>
    public string Swimlanes { get; init; } = BoardSwimlanes.None;

    /// <summary>Ctrl+Shift+D: open a collapsed lane, otherwise collapse it. Hidden is chosen from the Display menu only.</summary>
    public static DoneLaneState Toggled(DoneLaneState state) =>
        state == DoneLaneState.Collapsed ? DoneLaneState.Expanded : DoneLaneState.Collapsed;

    /// <summary>True when anything differs from the defaults, so the Display button can say so.</summary>
    public bool IsCustom => this with { ListLayout = null } != new BoardDisplay();

    /// <summary>Done tasks completed before this UTC millis are hidden; null shows all.</summary>
    public long? DoneCutoffUtcMillis(DateTimeOffset now) => DoneWindow switch
    {
        DoneWeek => now.AddDays(-7).ToUnixTimeMilliseconds(),
        DoneAll => null,
        _ => now.AddDays(-30).ToUnixTimeMilliseconds(),
    };
}
