using System.Text.Json.Serialization;

namespace OpenBoard.Core;

// Mirrors upstream's ConnectorInfo (core/src/connector/app.rs) field for field, with the same names, so a Mac-side
// change reads the same here. Unknown fields are ignored; only what the Windows UI reads is declared.

public sealed class ConnectorPermission
{
    [JsonPropertyName("name")] public string Name { get; set; } = string.Empty;
    [JsonPropertyName("means")] public string Means { get; set; } = string.Empty;
    [JsonPropertyName("is_new")] public bool IsNew { get; set; }
}

public sealed class ConnectorRun
{
    [JsonPropertyName("call")] public string Call { get; set; } = string.Empty;
    [JsonPropertyName("started_at")] public long StartedAt { get; set; }
    /// <summary>Unix milliseconds.</summary>
    [JsonPropertyName("ended_at")] public long EndedAt { get; set; }
    [JsonPropertyName("exit_code")] public int? ExitCode { get; set; }
    [JsonPropertyName("status")] public string Status { get; set; } = string.Empty;
    [JsonPropertyName("error")] public string Error { get; set; } = string.Empty;
    [JsonPropertyName("setting")] public string Setting { get; set; } = string.Empty;
}

public sealed class ConnectorChoice
{
    [JsonPropertyName("action")] public string Action { get; set; } = string.Empty;
    [JsonPropertyName("label")] public string Label { get; set; } = string.Empty;
    [JsonPropertyName("destructive")] public bool Destructive { get; set; }
}

public sealed class ConnectorQuestion
{
    [JsonPropertyName("title")] public string Title { get; set; } = string.Empty;
    [JsonPropertyName("message")] public string Message { get; set; } = string.Empty;
    [JsonPropertyName("choices")] public List<ConnectorChoice> Choices { get; set; } = [];
}

public sealed class ConnectorField
{
    [JsonPropertyName("key")] public string Key { get; set; } = string.Empty;
    [JsonPropertyName("label")] public string Label { get; set; } = string.Empty;
    /// <summary>text, secret, url, number, toggle, choice, list, folder, file, duration, project, lane, label, module or mapping.</summary>
    [JsonPropertyName("kind")] public string Kind { get; set; } = string.Empty;
    [JsonPropertyName("help")] public string Help { get; set; } = string.Empty;
    [JsonPropertyName("link")] public string Link { get; set; } = string.Empty;
    [JsonPropertyName("placeholder")] public string Placeholder { get; set; } = string.Empty;
    [JsonPropertyName("default_json")] public string? DefaultJson { get; set; }
    [JsonPropertyName("required")] public bool Required { get; set; }
    [JsonPropertyName("options")] public List<string> Options { get; set; } = [];
    [JsonPropertyName("options_from")] public string OptionsFrom { get; set; } = string.Empty;
}

public sealed class ConnectorValue
{
    [JsonPropertyName("key")] public string Key { get; set; } = string.Empty;
    /// <summary>The saved value as JSON; null when unset, and always null for a secret.</summary>
    [JsonPropertyName("value_json")] public string? ValueJson { get; set; }
    [JsonPropertyName("secret_saved")] public bool SecretSaved { get; set; }
}

public sealed class ConnectorActionInfo
{
    [JsonPropertyName("id")] public string Id { get; set; } = string.Empty;
    [JsonPropertyName("label")] public string Label { get; set; } = string.Empty;
    /// <summary>"file", "folder" or empty: what the person picks before it runs.</summary>
    [JsonPropertyName("input")] public string Input { get; set; } = string.Empty;
}

public sealed class ConnectorProposal
{
    [JsonPropertyName("id")] public string Id { get; set; } = string.Empty;
    [JsonPropertyName("name")] public string Name { get; set; } = string.Empty;
    [JsonPropertyName("version")] public string Version { get; set; } = string.Empty;
    [JsonPropertyName("author")] public string Author { get; set; } = string.Empty;
    [JsonPropertyName("installed_version")] public string? InstalledVersion { get; set; }
    [JsonPropertyName("permissions")] public List<ConnectorPermission> Permissions { get; set; } = [];
}

/// <summary>What Validate and an action answer.</summary>
public sealed class ConnectorAnswer
{
    [JsonPropertyName("ok")] public bool Ok { get; set; }
    [JsonPropertyName("message")] public string Message { get; set; } = string.Empty;
    /// <summary>The key of the setting the message is about; empty for none.</summary>
    [JsonPropertyName("setting")] public string Setting { get; set; } = string.Empty;
}

public sealed class ConnectorOption
{
    [JsonPropertyName("value")] public string Value { get; set; } = string.Empty;
    [JsonPropertyName("label")] public string Label { get; set; } = string.Empty;
}

/// <summary>Answer of remove and reset: why tidying up outside OpenBoard failed, or empty.</summary>
public sealed class ConnectorUntidy
{
    [JsonPropertyName("untidy")] public string Untidy { get; set; } = string.Empty;
}

public sealed class ConnectorInfo
{
    [JsonPropertyName("id")] public string Id { get; set; } = string.Empty;
    [JsonPropertyName("name")] public string Name { get; set; } = string.Empty;
    [JsonPropertyName("version")] public string Version { get; set; } = string.Empty;
    [JsonPropertyName("author")] public string Author { get; set; } = string.Empty;
    [JsonPropertyName("homepage")] public string Homepage { get; set; } = string.Empty;
    /// <summary>schedule, on-change, always or manual.</summary>
    [JsonPropertyName("mode")] public string Mode { get; set; } = string.Empty;
    [JsonPropertyName("every")] public string Every { get; set; } = string.Empty;
    [JsonPropertyName("fastest")] public string Fastest { get; set; } = string.Empty;
    [JsonPropertyName("fastest_seconds")] public ulong FastestSeconds { get; set; }
    [JsonPropertyName("next_run")] public long? NextRun { get; set; }
    [JsonPropertyName("enabled")] public bool Enabled { get; set; }
    [JsonPropertyName("permissions")] public List<ConnectorPermission> Permissions { get; set; } = [];
    [JsonPropertyName("check")] public bool Check { get; set; }
    [JsonPropertyName("on_remove")] public bool OnRemove { get; set; }
    [JsonPropertyName("settings")] public List<ConnectorField> Settings { get; set; } = [];
    /// <summary>Settings kept per project; a connector with none does not appear in Project Settings.</summary>
    [JsonPropertyName("project_settings")] public List<ConnectorField> ProjectSettings { get; set; } = [];
    [JsonPropertyName("values")] public List<ConnectorValue> Values { get; set; } = [];
    [JsonPropertyName("actions")] public List<ConnectorActionInfo> Actions { get; set; } = [];
    [JsonPropertyName("missing")] public List<string> Missing { get; set; } = [];
    /// <summary>Ids of the projects it is turned on for.</summary>
    [JsonPropertyName("projects")] public List<string> Projects { get; set; } = [];
    [JsonPropertyName("last_run")] public ConnectorRun? LastRun { get; set; }
    [JsonPropertyName("running")] public bool Running { get; set; }
    [JsonPropertyName("live_status")] public string LiveStatus { get; set; } = string.Empty;
    [JsonPropertyName("progress")] public double? Progress { get; set; }
    [JsonPropertyName("attention")] public string Attention { get; set; } = string.Empty;
    [JsonPropertyName("question")] public ConnectorQuestion? Question { get; set; }
    [JsonPropertyName("folder")] public string Folder { get; set; } = string.Empty;

    public ConnectorValue? ValueOf(string key) => Values.FirstOrDefault(v => v.Key == key);
}

/// <summary>What a connector holds for one project.</summary>
public sealed class ConnectorProjectInfo
{
    [JsonPropertyName("enabled")] public bool Enabled { get; set; }
    [JsonPropertyName("values")] public List<ConnectorValue> Values { get; set; } = [];
}

public sealed class ConnectorStart
{
    [JsonPropertyName("running_here")] public bool RunningHere { get; set; }
}

public sealed class ConnectorGeneration
{
    [JsonPropertyName("generation")] public ulong Generation { get; set; }
}

public sealed class ConnectorLog
{
    [JsonPropertyName("log")] public string Log { get; set; } = string.Empty;
}
