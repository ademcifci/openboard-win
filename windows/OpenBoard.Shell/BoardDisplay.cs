namespace OpenBoard.Shell;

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

    /// <summary>True when anything differs from the defaults, so the Display button can say so.</summary>
    public bool IsCustom => this != new BoardDisplay();

    /// <summary>Done tasks completed before this UTC millis are hidden; null shows all.</summary>
    public long? DoneCutoffUtcMillis(DateTimeOffset now) => DoneWindow switch
    {
        DoneWeek => now.AddDays(-7).ToUnixTimeMilliseconds(),
        DoneAll => null,
        _ => now.AddDays(-30).ToUnixTimeMilliseconds(),
    };
}
