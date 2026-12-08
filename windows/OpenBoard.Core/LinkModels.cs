using System.Text.Json.Serialization;

namespace OpenBoard.Core;

/// <summary>Blocks and relates join two items; evidence points to a URL or file path.</summary>
public enum LinkKind
{
    Blocks,
    Relates,
    Evidence,
}

public static class LinkKindNames
{
    /// <summary>The name the core uses: "blocks", "relates", "evidence".</summary>
    public static string ToWireName(this LinkKind kind) => kind switch
    {
        LinkKind.Blocks => "blocks",
        LinkKind.Relates => "relates",
        _ => "evidence",
    };
}

/// <summary>
/// A link seen from one task. <see cref="Direction"/> is "out" when that task is the link's source (it blocks,
/// relates to, or has the evidence) and "in" when it is the target (blocked by). <see cref="TaskId"/>,
/// <see cref="ProjectId"/>, <see cref="DisplayId"/> and <see cref="Title"/> name the other item and are empty for
/// evidence, whose <see cref="TargetRef"/> is the URL or path.
/// </summary>
public sealed class LinkSummary
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    /// <summary>"blocks", "relates" or "evidence".</summary>
    [JsonPropertyName("kind")]
    public string Kind { get; set; } = "relates";

    /// <summary>"out" or "in".</summary>
    [JsonPropertyName("direction")]
    public string Direction { get; set; } = "out";

    [JsonPropertyName("task_id")]
    public string TaskId { get; set; } = string.Empty;

    [JsonPropertyName("project_id")]
    public string ProjectId { get; set; } = string.Empty;

    /// <summary>For example "WEB-14".</summary>
    [JsonPropertyName("display_id")]
    public string DisplayId { get; set; } = string.Empty;

    [JsonPropertyName("title")]
    public string Title { get; set; } = string.Empty;

    [JsonPropertyName("done")]
    public bool Done { get; set; }

    [JsonPropertyName("archived")]
    public bool Archived { get; set; }

    [JsonPropertyName("target_ref")]
    public string TargetRef { get; set; } = string.Empty;
}
