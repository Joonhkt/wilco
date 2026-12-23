namespace Entities.Models;

/// <summary>Host whose access is checked by "Check rights": Proxmox node, Docker host, PBS server.</summary>
public enum HostRightsKind
{
    Node,
    Docker,
    Pbs
}

/// <summary>Family of a row in a host's "Check rights" (display order).</summary>
public enum HostRightFamily
{
    /// <summary>Datacenter token on /nodes/&lt;nœud&gt;.</summary>
    Token,

    /// <summary>Maintenance SSH key installed on the node.</summary>
    MaintenanceKey,

    /// <summary>SSH connection to the Docker host and account in the docker group.</summary>
    Access,

    /// <summary>Docker functions of the application.</summary>
    Docker,

    /// <summary>Rights of a PBS token (PBS diagnosis).</summary>
    Datastores
}

/// <summary>Function checked on a host (label and effect given by the screen); <see cref="Pbs" />: label already translated by the API.</summary>
public enum HostRightFunction
{
    NodeStatus,
    NodeDisks,
    NodeNetwork,
    NodeLogs,
    NodeUpdates,
    NodeShell,
    NodeReboot,
    NodeMaintenance,
    KeyCreated,
    KeyHostPinned,
    KeyAccepted,
    KeyRestricted,
    KeyScript,
    DockerReach,
    DockerGroup,
    DockerList,
    DockerLogs,
    DockerExec,
    DockerActions,
    DockerCompose,
    DockerStacksDir,
    DockerUpdates,
    DockerRegistry,
    Pbs
}

/// <summary>A function of a host: its state, what it is missing (privilege, group, option; never a secret) and the commands that fix it.</summary>
public sealed record HostRightCheckDto
{
    public required HostRightFunction Function { get; init; }
    public required HostRightFamily Family { get; init; }
    public required TokenRightState State { get; init; }

    /// <summary>Label already translated (rows of a PBS); null: that of <see cref="Function" />.</summary>
    public string? Label { get; init; }

    /// <summary>What is missing, in technical terms (Sys.Audit, docker group, restrict,pty…).</summary>
    public IReadOnlyList<string> Missing { get; init; } = [];

    /// <summary>Path or place where it is missing (/nodes/pve1, /datastore/main, /opt/stacks), if there is one.</summary>
    public string? Path { get; init; }

    /// <summary>Commands that fix it, to copy (root on the host or shell of a node).</summary>
    public IReadOnlyList<string> Fix { get; init; } = [];
}

/// <summary>"Check rights" of a host: who connects (token or account), what the application can do there, function by function.</summary>
public sealed record HostRightsDto
{
    public required HostRightsKind Kind { get; init; }

    /// <summary>Token (user@realm!name) or SSH account (user@address:port): never a secret.</summary>
    public required string Subject { get; init; }

    public DateTimeOffset CheckedAt { get; init; }
    public IReadOnlyList<HostRightCheckDto> Checks { get; init; } = [];

    /// <summary>Check command to run on the host, if there is one.</summary>
    public string? CheckCommand { get; init; }

    /// <summary>All the commands that fix things, without duplicates, in row order.</summary>
    public IReadOnlyList<string> FixCommands => Checks.SelectMany(c => c.Fix).Distinct(StringComparer.Ordinal).ToList();

    public int GrantedCount => Checks.Count(c => c.State == TokenRightState.Granted);

    /// <summary>Share of the functions that can be done, from 0 to 100%.</summary>
    public int Percent => Checks.Count == 0 ? 0 : (int)Math.Round(100.0 * GrantedCount / Checks.Count, MidpointRounding.AwayFromZero);
}

/// <summary>What the application knows about its maintenance key on a node (nothing is read on the host without a stored fingerprint).</summary>
public sealed record NodeKeyProbe
{
    public bool HasKey { get; init; }

    /// <summary>Host key fingerprint stored at the first connection.</summary>
    public bool Pinned { get; init; }

    /// <summary>Result of "check" through the key; null: not tried (no key, or host not joined yet).</summary>
    public bool? Accepted { get; init; }

    /// <summary>Version announced by the script (null: the response did not come from the script, or no attempt).</summary>
    public int? ScriptVersion { get; init; }

    /// <summary>Existing install command (script, "restrict,pty,command=" line), without a secret.</summary>
    public string? InstallCommand { get; init; }
}

/// <summary>Response of the rights probe of a Docker host ("key=value" lines, read-only).</summary>
public sealed record DockerRightsProbe
{
    /// <summary>The SSH session opened and the probe answered.</summary>
    public bool Reached { get; init; }

    /// <summary>"docker info" answers without sudo (docker group or open socket).</summary>
    public bool Socket { get; init; }

    public bool Compose { get; init; }
    public bool Buildx { get; init; }

    /// <summary>Stacks folder: "rw", "ro" or "none".</summary>
    public string StacksDir { get; init; } = "none";

    /// <summary>Registry credentials present in ~/.docker/config.json (only their presence is read).</summary>
    public bool Registry { get; init; }
}
