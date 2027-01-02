using System.Text.Json.Serialization;

namespace OpenBoard.Core;

public sealed class SaveTaskRequest
{
    [JsonPropertyName("title")]
    public string Title { get; set; } = string.Empty;

    [JsonPropertyName("notes")]
    public string Notes { get; set; } = string.Empty;

    [JsonPropertyName("priority")]
    public string Priority { get; set; } = "none";

    [JsonPropertyName("kind")]
    public string Kind { get; set; } = "task";

    [JsonPropertyName("module_id")]
    public string? ModuleId { get; set; }

    [JsonPropertyName("due_date")]
    public string? DueDate { get; set; }

    [JsonPropertyName("label_ids")]
    public List<string> LabelIds { get; set; } = [];

    /// <summary>Null keeps the parent; empty clears it.</summary>
    [JsonPropertyName("parent_id")]
    public string? ParentId { get; set; }

    [JsonPropertyName("move_to_lane_id")]
    public string? MoveToLaneId { get; set; }

    [JsonPropertyName("expected")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TaskSummary? Expected { get; set; }
}
