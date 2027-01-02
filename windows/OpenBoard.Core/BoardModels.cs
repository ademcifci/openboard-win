using System.Text.Json.Serialization;

namespace OpenBoard.Core;

public sealed class ProjectSummary
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("key")]
    public string Key { get; set; } = string.Empty;

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("icon")]
    public string Icon { get; set; } = string.Empty;

    [JsonPropertyName("notes")]
    public string Notes { get; set; } = string.Empty;

    [JsonPropertyName("archived")]
    public bool Archived { get; set; }

    [JsonPropertyName("color")]
    public string Color { get; set; } = "indigo";

    [JsonPropertyName("theme_colors")]
    public List<string> ThemeColors { get; set; } = [];

    [JsonPropertyName("theme_intensity")]
    public long ThemeIntensity { get; set; } = 50;

    [JsonPropertyName("theme_grain")]
    public long ThemeGrain { get; set; }

    [JsonPropertyName("theme_mode")]
    public string ThemeMode { get; set; } = "auto";

    public string DisplayId => string.IsNullOrEmpty(Key) ? Name : Key;
}

public sealed class LaneSummary
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("sort_order")]
    public long SortOrder { get; set; }

    [JsonPropertyName("status")]
    public string Status { get; set; } = "todo";
}

public sealed class TaskSummary
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("project_id")]
    public string ProjectId { get; set; } = string.Empty;

    [JsonPropertyName("lane_id")]
    public string LaneId { get; set; } = string.Empty;

    [JsonPropertyName("number")]
    public long Number { get; set; }

    [JsonPropertyName("title")]
    public string Title { get; set; } = string.Empty;

    [JsonPropertyName("notes")]
    public string Notes { get; set; } = string.Empty;

    [JsonPropertyName("sort_order")]
    public long SortOrder { get; set; }

    [JsonPropertyName("priority")]
    public string Priority { get; set; } = "none";

    [JsonPropertyName("kind")]
    public string Kind { get; set; } = "task";

    [JsonPropertyName("label_ids")]
    public List<string> LabelIds { get; set; } = [];

    [JsonPropertyName("module_id")]
    public string? ModuleId { get; set; }

    [JsonPropertyName("due_date")]
    public string? DueDate { get; set; }

    /// <summary>The parent work item in the same project, or null. It may be archived, so not on the board.</summary>
    [JsonPropertyName("parent_id")]
    public string? ParentId { get; set; }

    [JsonPropertyName("completed_at")]
    public long? CompletedAt { get; set; }

    /// <summary>The full Git commit ID linked to the task, or null.</summary>
    [JsonPropertyName("commit_id")]
    public string? CommitId { get; set; }

    /// <summary>The commit's committer time (ISO 8601 with its own offset), read from Git; null without a commit.</summary>
    [JsonPropertyName("commit_date")]
    public string? CommitDate { get; set; }

    [JsonPropertyName("created_at")]
    public long CreatedAt { get; set; }

    /// <summary>The agent that holds the task or held it last (empty when none).</summary>
    [JsonPropertyName("agent")]
    public string Agent { get; set; } = string.Empty;

    /// <summary>"working" and "blocked" hold the task; "idle" and empty do not.</summary>
    [JsonPropertyName("agent_session")]
    public string AgentSession { get; set; } = string.Empty;

    public bool HeldByAgent => AgentSession is "working" or "blocked";

    public string Label(string projectKey) => $"{projectKey}-{Number}";
}

public sealed class BoardSnapshot
{
    [JsonPropertyName("lanes")]
    public List<LaneSummary> Lanes { get; set; } = [];

    [JsonPropertyName("tasks")]
    public List<TaskSummary> Tasks { get; set; } = [];

    [JsonPropertyName("data_version")]
    public long DataVersion { get; set; }

    /// <summary>Per task id: how many unfinished, unarchived items block it. Tasks nothing blocks are absent.</summary>
    [JsonPropertyName("blocked")]
    public Dictionary<string, int> Blocked { get; set; } = [];
}
/// <summary>What a linked commit changed (git show --stat) and where it is on GitHub, when the remote is GitHub.</summary>
public sealed class CommitDetails
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("repository")]
    public string Repository { get; set; } = string.Empty;

    [JsonPropertyName("text")]
    public string Text { get; set; } = string.Empty;

    [JsonPropertyName("github_url")]
    public string? GithubUrl { get; set; }
}
