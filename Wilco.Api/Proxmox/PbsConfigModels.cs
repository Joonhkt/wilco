using System.Text.Json;
using System.Text.Json.Serialization;

namespace Wilco.Api.Proxmox;

// Configuration of a PBS (Jobs and Datastores tabs): raw answers of /config/*, disks/list and disks/directory.

/// <summary>Item of GET /config/sync|prune|verify.</summary>
internal sealed record PbsJobConfigItem
{
    public string Id { get; init; } = "";
    public string? Store { get; init; }
    public string? Ns { get; init; }
    public string? Schedule { get; init; }
    public string? Comment { get; init; }
    public bool? Disable { get; init; }

    [JsonPropertyName("max-depth")]
    public int? MaxDepth { get; init; }

    public string? Remote { get; init; }

    [JsonPropertyName("remote-store")]
    public string? RemoteStore { get; init; }

    [JsonPropertyName("remote-ns")]
    public string? RemoteNs { get; init; }

    [JsonPropertyName("remove-vanished")]
    public bool? RemoveVanished { get; init; }

    /// <summary>"10 MiB" (HumanByte) or a number of bytes.</summary>
    [JsonPropertyName("rate-in")]
    public JsonElement? RateIn { get; init; }

    [JsonPropertyName("keep-last")]
    public int? KeepLast { get; init; }

    [JsonPropertyName("keep-hourly")]
    public int? KeepHourly { get; init; }

    [JsonPropertyName("keep-daily")]
    public int? KeepDaily { get; init; }

    [JsonPropertyName("keep-weekly")]
    public int? KeepWeekly { get; init; }

    [JsonPropertyName("keep-monthly")]
    public int? KeepMonthly { get; init; }

    [JsonPropertyName("keep-yearly")]
    public int? KeepYearly { get; init; }

    [JsonPropertyName("ignore-verified")]
    public bool? IgnoreVerified { get; init; }

    [JsonPropertyName("outdated-after")]
    public int? OutdatedAfter { get; init; }
}

/// <summary>Item of GET /config/remote (without password).</summary>
internal sealed record PbsRemoteItem
{
    public string Name { get; init; } = "";
    public string? Host { get; init; }
    public int? Port { get; init; }

    [JsonPropertyName("auth-id")]
    public string? AuthId { get; init; }

    public string? Fingerprint { get; init; }
    public string? Comment { get; init; }
}

/// <summary>Item of GET /config/datastore.</summary>
internal sealed record PbsDatastoreConfigItem
{
    public string Name { get; init; } = "";
    public string? Path { get; init; }

    [JsonPropertyName("gc-schedule")]
    public string? GcSchedule { get; init; }

    public string? Comment { get; init; }
}

/// <summary>Item of GET /nodes/localhost/disks/list (include-partitions=1).</summary>
internal sealed record PbsDiskItem
{
    public string Name { get; init; } = "";
    public string? Devpath { get; init; }
    public long? Size { get; init; }
    public string? Model { get; init; }
    public string? Vendor { get; init; }
    public string? Serial { get; init; }
    public string? Used { get; init; }

    [JsonPropertyName("disk-type")]
    public string? DiskType { get; init; }

    public string? Status { get; init; }
    public bool? Gpt { get; init; }

    /// <summary>Datastore that it carries: told by a module only, PBS tells the mounts instead.</summary>
    public string? Datastore { get; init; }

    public List<PbsPartitionItem>? Partitions { get; init; }
}

internal sealed record PbsPartitionItem
{
    public string Name { get; init; } = "";
    public long? Size { get; init; }
    public string? Used { get; init; }
    public string? Filesystem { get; init; }
    public bool? Mounted { get; init; }
}

/// <summary>Item of GET /nodes/localhost/disks/directory: a mount (path, device).</summary>
internal sealed record PbsDiskDirectoryItem
{
    public string? Path { get; init; }
    public string? Device { get; init; }
}

/// <summary>Item of GET /access/users (sync between two PBS).</summary>
internal sealed record PbsAccessUserItem
{
    public string Userid { get; init; } = "";
}

/// <summary>Item of GET /access/users/{userid}/token: the token identifier (full or its name alone), never a secret.</summary>
internal sealed record PbsAccessTokenItem
{
    public string Tokenid { get; init; } = "";
}

/// <summary>Answer of POST /access/users/{userid}/token/{name}: the secret, returned only once, never logged or kept.</summary>
internal sealed record PbsTokenCreated
{
    public string Tokenid { get; init; } = "";
    public string Value { get; init; } = "";

    public override string ToString() => $"PbsTokenCreated {{ Tokenid = {Tokenid} }}";
}
