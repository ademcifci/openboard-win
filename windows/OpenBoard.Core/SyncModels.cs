using System.Text.Json.Serialization;

namespace OpenBoard.Core;

public sealed class SyncPeer
{
    [JsonPropertyName("device")]
    public string Device { get; set; } = string.Empty;

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("paired_at")]
    public long PairedAt { get; set; }

    [JsonPropertyName("online")]
    public bool Online { get; set; }

    /// <summary>Unix seconds of the last successful sync since the service started; null when none yet.</summary>
    [JsonPropertyName("last_sync")]
    public long? LastSync { get; set; }

    [JsonPropertyName("last_error")]
    public string? LastError { get; set; }
}

public sealed class SyncStatus
{
    [JsonPropertyName("enabled")]
    public bool Enabled { get; set; }

    [JsonPropertyName("running")]
    public bool Running { get; set; }

    [JsonPropertyName("device")]
    public string? Device { get; set; }

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    /// <summary>The store's own relay; null for the default (n0's).</summary>
    [JsonPropertyName("relay")]
    public string? Relay { get; set; }

    [JsonPropertyName("local_only")]
    public bool LocalOnly { get; set; }

    [JsonPropertyName("peers")]
    public List<SyncPeer> Peers { get; set; } = [];
}

public sealed class SyncPairCode
{
    [JsonPropertyName("code")]
    public string Code { get; set; } = string.Empty;

    /// <summary>Unix seconds.</summary>
    [JsonPropertyName("expires")]
    public long Expires { get; set; }
}

public sealed class SyncPaired
{
    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;
}

public sealed class SyncResult
{
    [JsonPropertyName("device")]
    public string Device { get; set; } = string.Empty;

    [JsonPropertyName("synced")]
    public bool Synced { get; set; }

    [JsonPropertyName("error")]
    public string? Error { get; set; }
}
