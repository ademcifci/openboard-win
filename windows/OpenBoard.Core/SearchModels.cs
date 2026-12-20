using System.Text.Json.Serialization;

namespace OpenBoard.Core;

public sealed class SearchSnapshot
{
    [JsonPropertyName("projects")]
    public List<ProjectSummary> Projects { get; set; } = [];

    [JsonPropertyName("tasks")]
    public List<TaskSummary> Tasks { get; set; } = [];

    [JsonPropertyName("modules")]
    public List<ModuleSummary> Modules { get; set; } = [];
}

public sealed class ModuleSummary
{
    [JsonPropertyName("project_id")]
    public string ProjectId { get; set; } = string.Empty;
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("description")]
    public string Description { get; set; } = string.Empty;

    [JsonPropertyName("archived")]
    public bool Archived { get; set; }
}

public sealed class ImportSummary
{
    [JsonPropertyName("projects")]
    public uint Projects { get; set; }

    [JsonPropertyName("tasks")]
    public uint Tasks { get; set; }
}
