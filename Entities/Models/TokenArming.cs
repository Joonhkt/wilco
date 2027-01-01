namespace Entities.Models;

/// <summary>State of an arming request made by an API token.</summary>
public enum TokenArmingState
{
    /// <summary>Waiting for an answer, until it expires.</summary>
    Pending,

    /// <summary>Granted: the token is armed for its own actions only, until the end of the grant.</summary>
    Granted,

    Refused,

    /// <summary>No answer by the expiry time, or grant ended.</summary>
    Expired
}

/// <summary>What an arming request targets: a datacenter (and its VMs), a PBS server or a customer.</summary>
public enum TokenArmingTarget
{
    Datacenter,
    Pbs,
    Client
}

/// <summary>Arming request sent by an agent (API token) for a production datacenter.</summary>
public sealed record TokenArmingRequestCreate
{
    /// <summary>Requested actions (<see cref="Entities.Services.TokenArmingRules.Gestures" />: "start", "migrate"…).</summary>
    public IReadOnlyList<string> Gestures { get; init; } = [];

    /// <summary>Numbers of the targeted VMs or containers.</summary>
    public IReadOnlyList<int> VmIds { get; init; } = [];

    /// <summary>
    ///     Names of the VMs to create or receive, for an action on the datacenter (MCP tools only: create, receive through a move); empty
    ///     otherwise.
    /// </summary>
    public IReadOnlyList<string> Names { get; init; } = [];

    /// <summary>
    ///     What the approval covers, alone and once: exact command (MCP tools run_guest_command and run_docker_command), or whole call of any other
    ///     MCP tool. Shown whole to the person who answers, with its fingerprint. None for a request made through the API.
    /// </summary>
    public string? Content { get; init; }

    /// <summary>Target node of a migration, imposed when granted; none: any node.</summary>
    public string? TargetNode { get; init; }

    /// <summary>Requested duration in minutes; reduced to the maximum duration from the Parameters, which is used if absent.</summary>
    public int? Minutes { get; init; }
}

/// <summary>VM targeted by a request, with its name read at request time.</summary>
public sealed record TokenArmingObjectDto(int VmId, string Name);

/// <summary>Arming request of a token: what the request page shows, and what the agent reads again to learn the answer.</summary>
public sealed record TokenArmingRequestDto
{
    public long Id { get; init; }
    public string DatacenterId { get; init; } = "";
    public string DatacenterName { get; init; } = "";
    public DatacenterProtection Protection { get; init; }

    /// <summary>Targeted datacenter, PBS server or customer; the page then shows the name of the PBS or customer (<see cref="TargetName" />).</summary>
    public TokenArmingTarget TargetKind { get; init; }

    /// <summary>Code of the targeted customer (null for a datacenter or a PBS).</summary>
    public string? TargetId { get; init; }

    /// <summary>Name of the targeted PBS server or customer; null for a datacenter.</summary>
    public string? TargetName { get; init; }
    public string TokenName { get; init; } = "";
    public string OwnerLogin { get; init; } = "";
    public string? OwnerName { get; init; }

    /// <summary>
    ///     Rights of the token for the requested actions, on all its VMs (labels of the Rights page: "VM migration"); empty: none;
    ///     null: unknown (inventory unreadable).
    /// </summary>
    public IReadOnlyList<string>? Rights { get; init; }
    public IReadOnlyList<string> Gestures { get; init; } = [];
    public IReadOnlyList<TokenArmingObjectDto> Objects { get; init; } = [];
    public string? TargetNode { get; init; }

    /// <summary>What the agent wants to do, in one sentence ("Migrate app-a1, db-a1 to pve-a3"); an MCP tool: the whole command or call and its fingerprint.</summary>
    public string Summary { get; init; } = "";

    /// <summary>Duration of the arming if granted.</summary>
    public int Minutes { get; init; }

    public string? IpAddress { get; init; }
    public TokenArmingState State { get; init; }
    public DateTimeOffset CreatedAt { get; init; }

    /// <summary>Expiry of a pending request.</summary>
    public DateTimeOffset ExpiresAt { get; init; }

    public DateTimeOffset? DecidedAt { get; init; }
    public string? DecidedBy { get; init; }

    /// <summary>End of the granted arming.</summary>
    public DateTimeOffset? GrantedUntil { get; init; }

    public string? OperationNumber { get; init; }

    /// <summary>
    ///     Can the reader grant or refuse (not a token, their arming covers each VM of the request, or the whole datacenter
    ///     for an action without a VM)? Only they, and the token that made it, can read the request.
    /// </summary>
    public bool CanDecide { get; init; }

    /// <summary>Number of the requesting key: the "Give a mandate" window of the request page.</summary>
    public long TokenId { get; init; }

    /// <summary>
    ///     "Give a mandate": the reader can decide on this request for a datacenter (their arming
    ///     covers it), in a session; the API checks again that their arming covers the chosen group.
    /// </summary>
    public bool CanGiveMandate { get; init; }

    /// <summary>Answer to "Allow" on a production armed by passkey, without a signature: nothing is granted yet, a passkey of the person signs this request.</summary>
    public PasskeyChallengeDto? Challenge { get; init; }
}
