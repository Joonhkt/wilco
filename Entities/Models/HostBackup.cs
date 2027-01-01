using System.Text.Json.Serialization;

namespace Entities.Models;

/// <summary>What is taken from a copy of a host's configuration (guided restore, placed alongside).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<HostRestorePart>))]
public enum HostRestorePart
{
    /// <summary>/etc/network, /etc/hosts, /etc/hostname, /etc/resolv.conf.</summary>
    Network,

    /// <summary>/etc/ssh and /root/.ssh.</summary>
    Ssh,

    /// <summary>/etc entier.</summary>
    Etc,

    /// <summary>/var/lib/pve-cluster (config.db: the cluster configuration).</summary>
    Cluster,

    /// <summary>/root entier.</summary>
    Root,

    /// <summary>Cron jobs: /etc/crontab, /etc/cron.d and /var/spool/cron.</summary>
    Cron
}

/// <summary>A cell of the host backup grid, one per night.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<HostBackupNightState>))]
public enum HostBackupNightState
{
    /// <summary>Before the first known copy: nothing to expect.</summary>
    None,

    /// <summary>A copy that day.</summary>
    Ok,

    /// <summary>No copy that day although the host already had some: missed night (failure, wilco stopped, PBS full).</summary>
    Missed
}

/// <summary>A cell of the grid (one night): its date (local time) and its state.</summary>
public sealed record HostBackupNightDto
{
    public DateOnly Date { get; init; }
    public HostBackupNightState State { get; init; }
}

/// <summary>A copy of a host's configuration in the PBS (snapshot of the group host/&lt;datacenter&gt;-&lt;nœud&gt;).</summary>
public sealed record HostBackupCopyDto
{
    public DateTimeOffset Time { get; init; }
    public long Size { get; init; }
}

/// <summary>
///     Backup of a host's configuration (card on the node page): where it goes (default PBS of the datacenter), the copies read
///     from the PBS, the grid of the last nights and what prevents backing up.
/// </summary>
public sealed record HostBackupDto
{
    public string Node { get; init; } = "";

    /// <summary>What prevents backing up (no key, node not joined, no default PBS, PBS not declared); null: ready.</summary>
    public string? Problem { get; init; }

    /// <summary>PBS server declared in wilco, its datastore and its namespace (empty: root).</summary>
    public string? PbsName { get; init; }

    public string? Datastore { get; init; }
    public string? Namespace { get; init; }

    /// <summary>Copies, most recent first.</summary>
    public IReadOnlyList<HostBackupCopyDto> Copies { get; init; } = [];

    /// <summary>Last nights, oldest first.</summary>
    public IReadOnlyList<HostBackupNightDto> Nights { get; init; } = [];

    /// <summary>Reading the copies from the PBS failed: the reason.</summary>
    public string? ReadError { get; init; }

    /// <summary>"Back up now": copy done, but the old copies were not pruned (null: prune done).</summary>
    public string? PruneError { get; init; }

    /// <summary>Nightly backup enabled (Settings), time ("03:10") and copies kept.</summary>
    public bool Nightly { get; init; }

    /// <summary>Why no copy leaves at night although it is enabled; "Back up now" goes on working.</summary>
    public string? NightHeld { get; init; }

    public string Time { get; init; } = "";
    public int Keep { get; init; }
}

/// <summary>Restore a copy: which one (snapshot time, Unix seconds) and what is taken from it; placed alongside, never on top.</summary>
public sealed record HostRestoreRequest
{
    public long BackupTime { get; init; }
    public IReadOnlyList<HostRestorePart> Parts { get; init; } = [];
}

/// <summary>Copy placed on the node: the folder, and the commands to compare.</summary>
public sealed record HostRestoreResultDto
{
    public string Folder { get; init; } = "";
    public IReadOnlyList<string> Commands { get; init; } = [];
}
