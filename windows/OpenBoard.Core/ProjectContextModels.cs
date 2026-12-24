using System.Text.Json.Serialization;

namespace OpenBoard.Core;

public sealed class ProjectContext
{
    [JsonPropertyName("labels")]
    public List<LabelSummary> Labels { get; set; } = [];

    [JsonPropertyName("modules")]
    public List<ModuleSummary> Modules { get; set; } = [];
}

public sealed class LabelSummary
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("color")]
    public string Color { get; set; } = string.Empty;
}

public sealed class TaskChangeEntry
{
    [JsonPropertyName("at")]
    public long At { get; set; }

    [JsonPropertyName("field")]
    public string Field { get; set; } = string.Empty;

    [JsonPropertyName("old_value")]
    public string OldValue { get; set; } = string.Empty;

    [JsonPropertyName("new_value")]
    public string NewValue { get; set; } = string.Empty;

    [JsonPropertyName("actor")]
    public string Actor { get; set; } = string.Empty;

    /// <summary>Empty for an edit made here; "older", "refused" and so on for one that came from another device.</summary>
    [JsonPropertyName("outcome")]
    public string Outcome { get; set; } = string.Empty;

    /// <summary>The entry's number in this store, for restoring it; 0 when it has none.</summary>
    [JsonPropertyName("seq")]
    public long Seq { get; set; }

    /// <summary>Whether "Restore this value" makes sense: the entry set a value (not the task's creation).</summary>
    public bool CanRestore => Seq > 0 && Field is not ("created" or "attachments");
}