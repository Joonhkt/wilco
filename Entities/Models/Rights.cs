namespace Entities.Models;

/// <summary>To whom a right is given.</summary>
public enum PrincipalType
{
    User,
    Group
}

/// <summary>Scope of a right.</summary>
public enum ScopeType
{
    /// <summary>Everything the profile covers.</summary>
    All,

    /// <summary>A datacenter (its VMs, its customers).</summary>
    Datacenter,

    /// <summary>A customer (its Proxmox pool).</summary>
    Client,

    /// <summary>A specific VM (datacenter/vmid).</summary>
    Vm,

    /// <summary>The lab (test environments of the profile).</summary>
    Labo,

    /// <summary>A Proxmox pool of a datacenter ("&lt;datacenterId&gt;/&lt;pool&gt;"): its VMs.</summary>
    Pool,

    /// <summary>
    ///     An object group (<see cref="ObjectGroupDto" />, group identifier): the only assignment scope along with "all",
    ///     expanded into rights on each of its objects (<see cref="Services.ObjectGroupRules" />). Never in a computed right.
    /// </summary>
    Group,

    /// <summary>A node ("&lt;datacenterId&gt;/&lt;node&gt;"): object group member only, never an assignment.</summary>
    Node,

    /// <summary>A Proxmox storage ("&lt;datacenterId&gt;/&lt;storage&gt;", "&lt;datacenterId&gt;/*": all): group member only.</summary>
    Storage,

    /// <summary>
    ///     A network ("&lt;datacenterId&gt;/&lt;zone&gt;[/&lt;vnet&gt;]", bridge: zone "localnetwork", "/&lt;bridge&gt;[/&lt;vlan&gt;]"): a
    ///     zone covers its VNets; group member only.
    /// </summary>
    Network,

    /// <summary>An ISO ("&lt;datacenterId&gt;/&lt;volid&gt;"): group member only.</summary>
    Iso,

    /// <summary>A template to clone ("&lt;datacenterId&gt;/&lt;vmid&gt;"): group member only.</summary>
    Template,

    /// <summary>A PBS server (its identifier): its datastores; group member only.</summary>
    PbsServer,

    /// <summary>A PBS datastore ("&lt;pbs&gt;/&lt;datastore&gt;[/&lt;namespace&gt;]"): group member only.</summary>
    Datastore,

    /// <summary>A wilco firewall profile (its identifier): group member only.</summary>
    FirewallProfile,

    /// <summary>A lab environment (its identifier): group member only.</summary>
    LaboEnvironment
}

/// <summary>Local account managed in the Rights page (the password never leaves the API).</summary>
public sealed record UserDto
{
    public required string Id { get; init; }
    public required string Login { get; init; }
    public required string DisplayName { get; init; }
    public string? Email { get; init; }
    public bool Enabled { get; init; } = true;
    public bool HasPassword { get; init; }

    /// <summary>Temporary password not changed yet: the person has no rights until they have replaced it.</summary>
    public bool MustChangePassword { get; init; }

    /// <summary>Last password change by the person themselves (null: never).</summary>
    public DateTimeOffset? PasswordChangedAt { get; init; }

    /// <summary>Identifier reserved for an account of the configuration, which takes precedence over this account at sign-in: it cannot sign in.</summary>
    public bool LoginReserved { get; init; }

    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset? LastLoginAt { get; init; }
    public IReadOnlyList<string> GroupIds { get; init; } = [];
}

/// <summary>Creation or edit of an account: never a password (the API generates a temporary password at creation).</summary>
public sealed record UserUpsertRequest
{
    public string Login { get; init; } = "";
    public string DisplayName { get; init; } = "";
    public string? Email { get; init; }
    public bool Enabled { get; init; } = true;
}

/// <summary>Group of people; an Entra ID group can be attached to it (same rights for its members).</summary>
public sealed record GroupDto
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public string Description { get; init; } = "";
    public string? EntraGroupId { get; init; }
    public IReadOnlyList<string> MemberIds { get; init; } = [];

    /// <summary>Where the linked group comes from ("Entra ID", "Active Directory"…); empty for a local group.</summary>
    public string SourceLabel { get; init; } = "";

    /// <summary>People who came through this group (OpenID or directory), in addition to the local members.</summary>
    public int PeopleCount { get; init; }
}

public sealed record GroupUpsertRequest
{
    public string Name { get; init; } = "";
    public string Description { get; init; } = "";
    public string? EntraGroupId { get; init; }
}

public sealed record GroupMembersRequest
{
    public IReadOnlyList<string> UserIds { get; init; } = [];

    /// <summary>
    ///     Members shown when the list was edited: only the differences are applied to the current members (nobody who came or left meanwhile is
    ///     touched). Null: the list replaces the members.
    /// </summary>
    public IReadOnlyList<string>? SeenUserIds { get; init; }
}

/// <summary>A profile given to a person or a group, on a scope.</summary>
public sealed record AssignmentDto
{
    public long Id { get; init; }
    public PrincipalType PrincipalType { get; init; }
    public required string PrincipalId { get; init; }
    public required string Profile { get; init; }
    public ScopeType ScopeType { get; init; }
    public string? ScopeId { get; init; }

    /// <summary>Label of the scope at the time of the assignment (name of the datacenter, of the customer…).</summary>
    public string? ScopeLabel { get; init; }

    public DateTimeOffset CreatedAt { get; init; }
    public string CreatedBy { get; init; } = "";
}

public sealed record AssignmentRequest
{
    public PrincipalType PrincipalType { get; init; }
    public string PrincipalId { get; init; } = "";
    public string Profile { get; init; } = "";
    public ScopeType ScopeType { get; init; } = ScopeType.All;
    public string? ScopeId { get; init; }
    public string? ScopeLabel { get; init; }
}

/// <summary>A feature ("capability") on a scope (result of the rights computation).</summary>
public sealed record AccessGrant(string Capability, ScopeType ScopeType, string? ScopeId, string? ScopeLabel);

/// <summary>What a person sees and can do: spaces, derived authorization roles, capabilities per scope.</summary>
public sealed record EffectiveAccessDto
{
    public required string PrincipalId { get; init; }
    public string DisplayName { get; init; } = "";
    public IReadOnlyList<string> Profiles { get; init; } = [];

    /// <summary>
    ///     Those of <see cref="Profiles" /> given on "all" or on the lab (not on a single datacenter, customer, VM or pool): the only ones that
    ///     count for the quota, the reserved templates and the lab VLAN. Empty or absent (null): fallback to <see cref="Profiles" />.
    /// </summary>
    public IReadOnlyList<string>? LaboProfiles { get; init; }

    /// <summary>Espaces visibles : Infrastructure, Labo, Clients.</summary>
    public IReadOnlyList<string> Spaces { get; init; } = [];

    /// <summary>Roles carried by the interface for its own page authorizations.</summary>
    public IReadOnlyList<string> Roles { get; init; } = [];

    public IReadOnlyList<AccessGrant> Grants { get; init; } = [];

    /// <summary>Response computed for an admin who "views as" this person (read-only).</summary>
    public bool ViewAs { get; init; }

    /// <summary>False for a disabled or deleted local account: the interface closes its session.</summary>
    public bool Active { get; init; } = true;

    /// <summary>Blocked role (on them or on one of their groups): no rights, whatever their other roles.</summary>
    public bool Blocked { get; init; }

    /// <summary>
    ///     Local account with a temporary password: no rights until it is changed (only "My account" responds), and the interface
    ///     opens nothing but the password change page.
    /// </summary>
    public bool MustChangePassword { get; init; }

    /// <summary>Groups of the person (local groups they are a member of and groups linked to their Entra ID groups); for a group: itself.</summary>
    public IReadOnlyList<string> GroupIds { get; init; } = [];

    /// <summary>
    ///     Features their roles give them, whatever the scope, even on an object group without an object of this type (no right
    ///     in <see cref="Grants" />): a refused page then says "missing object" and not "right to request".
    /// </summary>
    public IReadOnlyList<string> HeldFunctions { get; init; } = [];

    /// <summary>Display name of each of their roles (identifiers from <see cref="Profiles" />), custom roles included.</summary>
    public IReadOnlyDictionary<string, string> RoleNames { get; init; } = new Dictionary<string, string>();

    /// <summary>
    ///     Local account: date of the last password change (Unix milliseconds, 0: never). The interface keeps it in the session
    ///     cookie; a different value when read again closes the session (S9: new password = other sessions cut off).
    /// </summary>
    public long PasswordStamp { get; init; }

    /// <summary>
    ///     Last sign-out of the person (Unix milliseconds, null: none): the sessions opened before are closed, even after a restart of the
    ///     interface. Given only by "my rights" (api/me/access).
    /// </summary>
    public long? LoggedOutAt { get; init; }

    /// <summary>Local account without a verified mail address: a banner invites the person to verify it in My account.</summary>
    public bool MailToVerify { get; init; }

    /// <summary>Emergency account (break-glass): Infra admin on everything, never Blocked.</summary>
    public bool BreakGlass { get; init; }
}

/// <summary>Outcome of a local sign-in attempt.</summary>
public enum LocalLoginOutcome
{
    Succeeded,
    Failed,
    Blocked
}

/// <summary>Local sign-in attempt as seen by the sign-in page, recorded in the journal (without the password).</summary>
public sealed record LocalLoginEvent
{
    public string Login { get; init; } = "";
    public string? Ip { get; init; }
    public LocalLoginOutcome Outcome { get; init; }
}

/// <summary>Sign-out of a person as seen by the interface: their sessions opened before this instant are closed.</summary>
public sealed record SignOutEvent
{
    /// <summary>Sign-in identifier of the session ("sub" of its tokens).</summary>
    public string Subject { get; init; } = "";

    /// <summary>Instant of the sign-out (Unix milliseconds, clock of the interface, like the sign-in time of the cookie).</summary>
    public long AtMilliseconds { get; init; }
}

/// <summary>Verification of a local account by the interface, at sign-in time.</summary>
public sealed record LocalLoginRequest
{
    public string Login { get; init; } = "";
    public string Password { get; init; } = "";

    /// <summary>Never a password in a log.</summary>
    public override string ToString() => $"{nameof(LocalLoginRequest)} {{ Login = {Login} }}";
}

public sealed record LocalLoginResult
{
    public required string UserId { get; init; }
    public required string Login { get; init; }
    public required string DisplayName { get; init; }

    /// <summary>Emergency account (break-glass): its sign-in is reported to the admins.</summary>
    public bool BreakGlass { get; init; }
}

/// <summary>
///     Request to remove an admin role: pending, confirmed or refused by another admin, or expired; cancelled by the
///     requester, or refused automatically when its target is deleted (<see cref="AdminRevocationDto.TargetGone" />).
/// </summary>
public enum AdminRevocationStatus
{
    Pending,
    Confirmed,
    Refused,
    Expired,

    /// <summary>Cancelled by the person who requested it: nothing changes.</summary>
    Cancelled
}

/// <summary>
///     Action that takes admin away from someone, held until another admin decides: role removed, account deleted or disabled, members
///     of a group changed, group deleted or unlinked, group linked to another directory group, role edited, role given (Blocked). Same request
///     for the password of an admin reset without mail settings or without a verified address (<see cref="PasswordReset" />).
/// </summary>
public enum AdminGesture
{
    RoleRevoke,
    UserDelete,
    UserDisable,
    GroupMembers,
    GroupDelete,
    GroupUnlink,
    GroupLink,
    RoleUpdate,
    RoleGrant,
    PasswordReset,

    /// <summary>Reactivated account that regains admin.</summary>
    UserEnable,

    /// <summary>Account that would be created as admin: target = its sign-in identifier.</summary>
    UserCreate,

    /// <summary>
    ///     Access request: a person coming through OpenID or the directory lands in a linked group that would make them admin (sign-in,
    ///     Entra groups read again); the group is only given to them once another admin agrees. Target = the person, requester = themselves.
    /// </summary>
    GroupArrival
}

/// <summary>
///     Removal of an admin role (one that gives "Permissions and accounts" on everything) requested by an admin: it only happens once
///     another admin confirms it (Rights page, or personal link received by mail), before <see cref="ExpiresAt" />.
/// </summary>
public sealed record AdminRevocationDto
{
    public string Id { get; init; } = "";
    public long AssignmentId { get; init; }
    public AdminGesture Gesture { get; init; }

    /// <summary>The action in plain words ("Delete the account of Admin 1"); the role removal keeps its own text (role, person).</summary>
    public string Summary { get; init; } = "";

    /// <summary>Who loses admin if the action is confirmed.</summary>
    public string LoserNames { get; init; } = "";

    /// <summary>Who receives admin if the action is confirmed; empty for an action that gives it to nobody.</summary>
    public string GainerNames { get; init; } = "";

    public PrincipalType PrincipalType { get; init; }
    public string PrincipalId { get; init; } = "";
    public string PrincipalName { get; init; } = "";
    public string Profile { get; init; } = "";
    public string RoleName { get; init; } = "";

    /// <summary>Access request (<see cref="AdminGesture.GroupArrival" />): the group it comes from; empty otherwise.</summary>
    public string GroupName { get; init; } = "";

    public string RequestedById { get; init; } = "";
    public string RequestedByName { get; init; } = "";
    public DateTimeOffset RequestedAt { get; init; }
    public DateTimeOffset ExpiresAt { get; init; }
    public AdminRevocationStatus Status { get; init; }
    public string? DecidedByName { get; init; }
    public DateTimeOffset? DecidedAt { get; init; }

    /// <summary>Requested by the caller: they can neither confirm nor refuse it, only cancel it.</summary>
    public bool Mine { get; init; }

    /// <summary>Refused automatically: the targeted account or group was deleted.</summary>
    public bool TargetGone { get; init; }

    /// <summary>
    ///     Temporary password of an admin whose password was reset (<see cref="AdminGesture.PasswordReset" />): returned only once, to the admin who
    ///     confirms, when it could not be sent by mail; never to the one who requested it, never read again.
    /// </summary>
    public string? TemporaryPassword { get; init; }

    /// <summary>Never a password in a log.</summary>
    public override string ToString() => $"{nameof(AdminRevocationDto)} {{ Id = {Id}, Gesture = {Gesture}, Status = {Status} }}";
}

/// <summary>Outcome of a role removal: done right away, or request waiting for another admin (admin role).</summary>
public sealed record RevokeResultDto
{
    public bool Pending { get; init; }
    public AdminRevocationDto? Request { get; init; }
}

/// <summary>Personal link received by mail (single-use token, bound to the request and to the admin who confirms).</summary>
public sealed record AdminRevocationLinkRequest
{
    public string Token { get; init; } = "";

    /// <summary>Accept an access request through the link: the copied code and its identifier (<see cref="ArmRequest" />); empty otherwise.</summary>
    public string? ChallengeId { get; init; }

    public string? Code { get; init; }

    /// <summary>Never the token.</summary>
    public override string ToString() => $"{nameof(AdminRevocationLinkRequest)} {{ Token = *** }}";
}
