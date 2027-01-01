using System.Text.Json.Serialization;

namespace Entities.Models;

/// <summary>State of the connection to a Docker host: never tried, reached, or last attempt failed.</summary>
public enum DockerHostState
{
    Pending,
    Connected,
    Failed
}

/// <summary>What a Docker action targets: a Compose stack or a container.</summary>
public enum DockerTargetKind
{
    Stack,
    Container
}

/// <summary>Dockge actions on a stack or a container.</summary>
public enum DockerAction
{
    Start,
    Stop,
    Restart,

    /// <summary>Pull then up -d (stack or service of a stack).</summary>
    Update,

    /// <summary>Down of a stack, deletion of a container (stronger confirmation).</summary>
    Remove,

    /// <summary>Force stop (kill), under "Stop ▾".</summary>
    Kill,

    /// <summary>Force restart (restart -t 0, without waiting for a clean stop), under "Restart ▾".</summary>
    ForceRestart
}

/// <summary>State of a stack: all running, partly running, stopped, without containers (never started, or "down"), or all paused.</summary>
public enum DockerStackState
{
    Running,
    Partial,
    Stopped,
    Empty,

    /// <summary>All its containers paused (docker pause): neither stopped nor to be started (F9).</summary>
    Paused,

    /// <summary>At least one failed container ("unhealthy" health, restart loop, dead): the worst state wins.</summary>
    Failed
}

/// <summary>Docker page: wilco's public key, connected hosts, VMs where Docker was seen and that are not connected yet.</summary>
public sealed record DockerOverviewDto
{
    /// <summary>OpenSSH line of wilco's Docker public key (ed25519), to add to authorized_keys; the private key never leaves.</summary>
    public string PublicKey { get; init; } = "";

    public string KeyFingerprint { get; init; } = "";

    /// <summary>Stacks folder offered by default (setting).</summary>
    public string StacksDir { get; init; } = "";

    /// <summary>Demo: simulated Docker access, no SSH connection.</summary>
    public bool Simulated { get; init; }

    public IReadOnlyList<DockerHostDto> Hosts { get; init; } = [];
    public IReadOnlyList<DockerCandidateDto> Candidates { get; init; } = [];

    /// <summary>Datacenters of the scope, with or without Docker: one tab each, including 0.</summary>
    public IReadOnlyList<DatacenterRef> Datacenters { get; init; } = [];
}

/// <summary>Connected Docker host: the VM, its SSH address, the account, the stacks folder, the fingerprint remembered.</summary>
public sealed record DockerHostDto
{
    /// <summary>VM or LXC container: the Docker page keeps the icon and the word of the actual type.</summary>
    public GuestType GuestType { get; init; }

    public required string DatacenterId { get; init; }
    public required string DatacenterName { get; init; }
    public DatacenterProtection Protection { get; init; }
    public int VmId { get; init; }

    /// <summary>Pool of the host VM (null: none or unreadable): the actions of its lines depend on it (including per-pool rights).</summary>
    public string? Pool { get; init; }

    /// <summary>Name of the VM (its number if it is no longer read).</summary>
    public required string VmName { get; init; }

    public required string Address { get; init; }
    public int Port { get; init; } = 22;
    public required string User { get; init; }
    public required string StacksDir { get; init; }

    /// <summary>Host key fingerprint remembered at the first connection (null: not yet).</summary>
    public string? HostKey { get; init; }

    /// <summary>Nobody has compared this fingerprint yet: the host is only read. Absent once confirmed.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool HostKeyUnconfirmed { get; init; }

    public DockerHostState State { get; init; }

    /// <summary>Level set by "Connect": "Read" (fixed read script, outside the docker group) or "Read and written" (docker group).</summary>
    public DockerAccessLevel Access { get; init; }

    /// <summary>CPU of the host VM (fraction of its vCPUs, read by Proxmox), null if it is not read.</summary>
    public double? CpuUsage { get; init; }

    /// <summary>Maximum CPU of the host VM over the period for maximums (fraction), null if it is not read.</summary>
    public double? CpuPeak { get; init; }

    /// <summary>Maximum RAM of the host VM over the period for maximums (fraction), null if it is not read.</summary>
    public double? MemPeak { get; init; }

    /// <summary>RAM of the host VM (bytes), 0 if it is not read.</summary>
    public long MemUsed { get; init; }

    public long MemTotal { get; init; }

    /// <summary>vCPUs of the host VM (total CPU of a stack in % of the host), null if not read.</summary>
    public int? CpuCores { get; init; }

    /// <summary>Reason for the last connection failure.</summary>
    public string? Error { get; init; }

    /// <summary>Node of the host VM (empty if it is not read): "Start" targets it.</summary>
    public string Node { get; init; } = "";

    public DateTimeOffset? CheckedAt { get; init; }
    public string CreatedBy { get; init; } = "";
}

/// <summary>VM where the services reading saw Docker, not connected yet.</summary>
public sealed record DockerCandidateDto
{
    /// <summary>VM or LXC container: the Docker page keeps the icon and the word of the actual type.</summary>
    public GuestType GuestType { get; init; }

    public required string DatacenterId { get; init; }
    public required string DatacenterName { get; init; }
    public DatacenterProtection Protection { get; init; }
    public int VmId { get; init; }
    public required string VmName { get; init; }

    /// <summary>Address of the VM offered by default (empty: unknown).</summary>
    public string Address { get; init; } = "";

    public int Containers { get; init; }
    public string? Project { get; init; }

    /// <summary>All the stacks seen by the services reading.</summary>
    public IReadOnlyList<string> Projects { get; init; } = [];
}

/// <summary>Connection to a Docker host: address, SSH port, account in the docker group, stacks folder.</summary>
public sealed record DockerHostRequest
{
    public string Address { get; init; } = "";
    public int Port { get; init; } = 22;
    public string User { get; init; } = "";
    public string StacksDir { get; init; } = "";

    /// <summary>Fingerprint seen by "Try" (<see cref="DockerTryDto.HostKey" />): remembered when saving, then required.</summary>
    public string? HostKey { get; init; }

    /// <summary>The person compared <see cref="HostKey" /> with the machine: the actions may go. Never taken from an API key.</summary>
    public bool HostKeyConfirmed { get; init; }

    /// <summary>
    ///     Level set on the host ("Try" reads it with the read-only read script); null: the saved one. "Save" never raises it without proof
    ///     (<see cref="Services.DockerAgentRules.SavedLevel" />).
    /// </summary>
    public DockerAccessLevel? Access { get; init; }

    /// <summary>New host: the module that keeps it, see <see cref="PlaceOfferDto" />.</summary>
    public string? Module { get; init; }
}

/// <summary>"Try" a connection before saving it: Docker version, stacks, host fingerprint, or the reason for a failure.</summary>
public sealed record DockerTryDto
{
    public string? Version { get; init; }
    public int Stacks { get; init; }
    public string? HostKey { get; init; }
    public string? Error { get; init; }
    public bool Success => Error is null;
}

/// <summary>Container found by the global search: its host, its stack, its image (last reading of the host).</summary>
public sealed record DockerSearchItemDto
{
    public required string DatacenterId { get; init; }
    public required string DatacenterName { get; init; }
    public int VmId { get; init; }
    public required string VmName { get; init; }
    public required string Name { get; init; }
    public string? Stack { get; init; }
    public string Image { get; init; } = "";
    public bool IsRunning { get; init; }
}

/// <summary>Reading of a host (docker ps, docker compose ls): containers and stacks, or the reason for a failure.</summary>
public sealed record DockerHostReadDto
{
    public required string DatacenterId { get; init; }
    public int VmId { get; init; }
    public DateTimeOffset ReadAt { get; init; }
    public string? Error { get; init; }

    /// <summary>
    ///     The host VM is stopped: nothing was tried over SSH, <see cref="Error" /> says "VM stopped". This is not an outage: the page offers
    ///     "Start" instead of "host failed".
    /// </summary>
    public bool Stopped { get; init; }

    public IReadOnlyList<DockerContainerDto> Containers { get; init; } = [];
    public IReadOnlyList<DockerStackDto> Stacks { get; init; } = [];

    /// <summary>Failed reading: the last successful reading (containers greyed out, time), or null.</summary>
    public DockerHostReadDto? Last { get; init; }

    /// <summary>Stacks with an image that has an update in the registry, according to the last search; empty: none, or not searched.</summary>
    public IReadOnlyList<string> UpdatableStacks { get; init; } = [];

    /// <summary>Time of the last search for updates of this host; null: never searched since startup.</summary>
    public DateTimeOffset? UpdatesCheckedAt { get; init; }
}

/// <summary>Docker disk space of a host (<c>docker system df</c>): bytes per family.</summary>
public sealed record DockerDiskDto
{
    public long Images { get; init; }
    public long Containers { get; init; }
    public long Volumes { get; init; }
    public long BuildCache { get; init; }

    /// <summary>Failed reading: the reason; the bytes are then 0.</summary>
    public string? Error { get; init; }

    public long Total => Images + Containers + Volumes + BuildCache;
}

/// <summary>Conteneur Docker (docker ps -a).</summary>
public sealed record DockerContainerDto
{
    /// <summary>Short identifier (12 characters).</summary>
    public required string Id { get; init; }

    public required string Name { get; init; }
    public string Image { get; init; } = "";

    /// <summary>Docker state: running, exited, paused, restarting, created, dead.</summary>
    public string State { get; init; } = "";

    /// <summary>Readable Docker status ("Up 4 hours", "Exited (0) 2 days ago").</summary>
    public string Status { get; init; } = "";

    public IReadOnlyList<DockerPortDto> Ports { get; init; } = [];

    /// <summary>Compose stack (label com.docker.compose.project), otherwise null.</summary>
    public string? Stack { get; init; }

    /// <summary>Service of the stack (com.docker.compose.service).</summary>
    public string? Service { get; init; }

    /// <summary>CPU (docker stats: % of one core), null if the container is stopped or not read.</summary>
    public double? CpuPercent { get; init; }

    /// <summary>RAM used (docker stats, bytes), null if the container is stopped or not read.</summary>
    public long? MemoryBytes { get; init; }

    /// <summary>Creation of the container (docker ps, CreatedAt): installation or last update of the image on the host, null if not read.</summary>
    public DateTimeOffset? CreatedAt { get; init; }

    /// <summary>Build of the image (docker images, CreatedAt): last update by its publisher, null if unknown.</summary>
    public DateTimeOffset? ImageCreatedAt { get; init; }

    public bool IsRunning => State == "running";

    /// <summary>Container of wilco itself (<see cref="Services.DockerOutput.Containers" />): no terminal nor command inside. Never sent to the page.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsWilco { get; init; }
}

/// <summary>Port of a container: published on the host (HostPort) or internal only.</summary>
public sealed record DockerPortDto
{
    public int? HostPort { get; init; }
    public int ContainerPort { get; init; }
    public string Protocol { get; init; } = "tcp";

    /// <summary>Web interface found on the published port ("http" or "https", tried by the API); null: no web, or not tried yet.</summary>
    public string? Web { get; init; }
}

/// <summary>Compose stack: name, folder, compose file, running containers out of the total.</summary>
public sealed record DockerStackDto
{
    public required string Name { get; init; }

    /// <summary>Folder of the stack ("/opt/stacks/web"), empty if unknown.</summary>
    public string Directory { get; init; } = "";

    /// <summary>
    ///     Compose file ("compose.yaml"), only if the stack has a single one, in its folder: the one the editor reads and writes. Empty if
    ///     unknown or if there are several ("-f a.yml -f b.yml").
    /// </summary>
    public string ComposeFile { get; init; } = "";

    /// <summary>Full paths of the project's compose files (ConfigFiles from docker compose ls), passed as "-f" to each command.</summary>
    public IReadOnlyList<string> ConfigFiles { get; init; } = [];

    public int Running { get; init; }
    public int Total { get; init; }
    public DockerStackState State { get; init; }

    /// <summary>Folder and single file known: compose.yaml and .env can be read and edited.</summary>
    public bool Editable => Directory.Length > 0 && ComposeFile.Length > 0;

    /// <summary>Folder and compose files known (one or more): the stack is started and updated through its project.</summary>
    public bool Runnable => Editable || (Directory.Length > 0 && ConfigFiles.Count > 0);

    /// <summary>"compose changed": the file in place differs from the one {app} applied (changed over SSH, or saved without applying).</summary>
    public bool ComposeChanged { get; init; }
}

/// <summary>
///     "Copy to another host": the source stack (host and name), the name on the destination, its files (variables and ports reviewed),
///     started or not after the copy. The destination is in the route.
/// </summary>
public sealed record DockerStackCopyRequest
{
    public string FromDatacenterId { get; init; } = "";
    public int FromVmId { get; init; }
    public string Stack { get; init; } = "";
    public string Name { get; init; } = "";
    public string Compose { get; init; } = "";
    public string? Env { get; init; }
    public bool Start { get; init; } = true;
}

/// <summary>An image in use before the last update of a stack: the service, its image, the short digest of the image.</summary>
public sealed record DockerPreviousServiceDto
{
    public string Service { get; init; } = "";
    public string Image { get; init; } = "";
    public string Id { get; init; } = "";
}

/// <summary>Images from before the last update of a stack, kept by the API for "Roll back to the previous version"; empty: nothing to restore.</summary>
public sealed record DockerPreviousDto
{
    public DateTimeOffset? SavedAt { get; init; }
    public string SavedBy { get; init; } = "";
    public IReadOnlyList<DockerPreviousServiceDto> Services { get; init; } = [];
}

/// <summary>Applied compose.yaml of a stack, kept by the API: its text, when and by whom; empty if it was never seen.</summary>
public sealed record DockerAppliedDto
{
    public string Compose { get; init; } = "";
    public DateTimeOffset? AppliedAt { get; init; }

    /// <summary>Person who applied it; empty: read on the host the first time.</summary>
    public string AppliedBy { get; init; } = "";
}

/// <summary>
///     Action on a stack or a container; <see cref="Confirm" />: the name copied again, required to delete. <see cref="Names" />: several
///     containers of the same host (bulk action: one reading of the host, one job); to delete them, their number copied again.
///     <see cref="WithFolder" />: which deletion of a stack was confirmed.
/// </summary>
public sealed record DockerActionRequest
{
    public DockerTargetKind Kind { get; init; }
    public string Name { get; init; } = "";
    public DockerAction Action { get; init; }
    public string? Confirm { get; init; }
    public IReadOnlyList<string>? Names { get; init; }

    /// <summary>Stack to delete: true, its whole folder (stack without containers); false, its containers only. Absent: never the folder.</summary>
    public bool? WithFolder { get; init; }
}

/// <summary>compose.yaml and .env of a stack.</summary>
public sealed record DockerStackFilesDto
{
    public required string Stack { get; init; }
    public required string ComposeFile { get; init; }
    public string Compose { get; init; } = "";
    public string Env { get; init; } = "";
}

/// <summary>New compose.yaml and .env of a stack (validated by docker compose config before being saved).</summary>
public sealed record DockerStackFilesRequest
{
    public string Compose { get; init; } = "";
    public string Env { get; init; } = "";
}

/// <summary>Single-use session for live logs or the terminal (WebSocket /docker/ws/{SessionId}).</summary>
public sealed record DockerSessionDto
{
    public required string SessionId { get; init; }
    public required string Title { get; init; }

    /// <summary>Terminal (keyboard input) or logs (read-only).</summary>
    public bool Interactive { get; init; }
}

/// <summary>Live logs (stack or container) or terminal (container) requested.</summary>
public sealed record DockerSessionRequest
{
    public DockerTargetKind Kind { get; init; }
    public string Name { get; init; } = "";
}

/// <summary>New Docker stack: name (folder and compose project), compose.yaml and .env.</summary>
public sealed record NewStackRequest
{
    public string Name { get; init; } = "";
    public string Compose { get; init; } = "";
    public string? Env { get; init; }

    /// <summary>The .env may contain secrets: never in a log.</summary>
    public override string ToString() => $"{nameof(NewStackRequest)} {{ Name = {Name} }}";
}

/// <summary>compose.yaml to read from an address (git repository, "raw" link).</summary>
public sealed record ComposeUrlRequest
{
    public string Url { get; init; } = "";
}

/// <summary>compose.yaml read from an address.</summary>
public sealed record ComposeUrlDto(string Compose);

/// <summary>
///     Installing the key through the guest agent is possible on this VM (default path): the QEMU agent responds and the system is supported;
///     otherwise the reason. Docker and the account are checked at launch.
/// </summary>
public sealed record DockerAgentProbeDto
{
    public bool Ready { get; init; }
    public string? Reason { get; init; }

    /// <summary>The refusal is due to a missing or silent QEMU agent (VM running): the only case where "install qemu-guest-agent" helps; not for a stopped VM or a container.</summary>
    public bool AgentMissing { get; init; }

    /// <summary>System read by the agent ("Debian GNU/Linux 12"), when it responds.</summary>
    public string? Os { get; init; }
}

/// <summary>VM account that will receive wilco's key and the docker group (the manual command, run by the agent).</summary>
public sealed record DockerAgentKeyRequest
{
    public string User { get; init; } = "";

    /// <summary>What the installation does: read-only, read and write, or removal of writing; null: the level of the saved host (never "Read and written" by default).</summary>
    public DockerAccessStep? Step { get; init; }

    /// <summary>Stacks folder written in the read script (read-only and removal of writing); empty: the one of the saved host.</summary>
    public string StacksDir { get; init; } = "";
}

/// <summary>Level of a Docker host: "Read and written" (account in the docker group, as before) or "Read" (fixed read script only).</summary>
public enum DockerAccessLevel
{
    ReadWrite,
    Read
}

/// <summary>Installation chosen in "Connect": read-only, read and write, or removal of writing (host that writes switched to read).</summary>
public enum DockerAccessStep
{
    Read,
    ReadWrite,
    RemoveWrite
}
