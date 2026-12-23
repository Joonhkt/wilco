namespace Entities.Models;

/// <summary>Family of an application feature in "Check rights" (display order).</summary>
public enum TokenRightFamily
{
    Read,
    Vms,
    Backups,
    Nodes,
    Network
}

/// <summary>Application feature checked by "Check rights" (label and effect given by the screen).</summary>
public enum TokenFunction
{
    VmInventory,
    NodeStats,
    NodeLogs,
    HealthCeph,
    Storages,
    TasksLogs,
    VmPower,
    VmMigrate,
    VmSnapshots,
    VmConsole,
    VmConfig,
    VmLifecycle,
    BackupRestore,
    NodeMaintenance,
    NodeReboot,
    NodeUpdates,
    HaMaintenance,
    Ha,
    Sdn,
    Mappings,
    Relocation
}

/// <summary>Where a privilege is required: on /, on each VM (/vms), each node, each storage, or the SDN (/sdn).</summary>
public enum TokenRightScope
{
    Root,
    Vms,
    Nodes,
    Storages,
    Sdn,
    Mapping
}

/// <summary>
///     State of a feature: possible everywhere, on some of the nodes or storages only, or nowhere; "Pending": read in
///     progress (progressive check); "Unverified": a read exceeded its time limit, nothing is said about this right.
/// </summary>
public enum TokenRightState
{
    Granted,
    Partial,
    Missing,
    Pending,
    Unverified
}

/// <summary>Effective rights of a PVE token (GET /access/permissions) compared with what the application does, feature by feature.</summary>
public sealed record PveTokenRightsDto
{
    /// <summary>Token identifier (user@realm!name), never its secret.</summary>
    public required string TokenId { get; init; }

    /// <summary>Rights read; false: check impossible (<see cref="PermissionsError" />).</summary>
    public bool PermissionsRead { get; init; }

    public string? PermissionsError { get; init; }

    /// <summary>True if the token's rights differ from those of its user (token with separated privileges).</summary>
    public bool PrivilegesSeparated { get; init; }

    public DateTimeOffset CheckedAt { get; init; }

    public IReadOnlyList<TokenFunctionCheckDto> Functions { get; init; } = [];

    /// <summary>Paths where a deeper ACL replaces the rights inherited from / and takes some away.</summary>
    public IReadOnlyList<MaskedPathDto> MaskedPaths { get; init; } = [];

    /// <summary>Each privilege of the application's role, granted or not everywhere it is used.</summary>
    public IReadOnlyList<TokenPrivilegeDto> Privileges { get; init; } = [];

    /// <summary>Application role read on / (GET /access/acl), null if unreadable.</summary>
    public string? Role { get; init; }

    /// <summary>Adds to the role the privileges missing on /; null if none is missing.</summary>
    public string? AddPrivilegesCommand { get; init; }

    /// <summary>Check of the token's effective rights (on the first masked path, otherwise /).</summary>
    public string CheckCommand { get; init; } = "";

    /// <summary>Full role: create (or rewrite) the role, give it to the user, then to the token, on /.</summary>
    public IReadOnlyList<string> RoleCommands { get; init; } = [];

    public int GrantedCount => Functions.Count(f => f.State == TokenRightState.Granted);

    /// <summary>Share of the functions that can be done, from 0 to 100%.</summary>
    public int Percent => Functions.Count == 0 ? 0 : (int)Math.Round(100.0 * GrantedCount / Functions.Count, MidpointRounding.AwayFromZero);
}

/// <summary>Check in progress: each feature goes from "Pending" to its state as soon as its paths are read; the summary comes at the end.</summary>
public sealed record TokenRightsProgressDto
{
    public required string RunId { get; init; }

    /// <summary>True when everything is read (and audited): <see cref="Result" /> is then filled in.</summary>
    public bool Done { get; init; }

    /// <summary>The expected features, in the order of the screen; "Pending" as long as their paths are not read.</summary>
    public IReadOnlyList<TokenFunctionCheckDto> Functions { get; init; } = [];

    public PveTokenRightsDto? Result { get; init; }
}

/// <summary>An application feature and what it is missing.</summary>
public sealed record TokenFunctionCheckDto
{
    public required TokenFunction Function { get; init; }
    public required TokenRightFamily Family { get; init; }
    public required TokenRightState State { get; init; }
    public IReadOnlyList<TokenMissingRightDto> Missing { get; init; } = [];
}

/// <summary>Privilege a feature is missing, and where (nodes, storages or VMs affected; empty: on the whole path).</summary>
public sealed record TokenMissingRightDto
{
    public required string Privilege { get; init; }

    /// <summary>Path shown: /, /vms, /nodes, /storage or /sdn.</summary>
    public required string Path { get; init; }

    /// <summary>Nodes, storages or paths where it is missing (those concerned for a partial lack; all for a complete lack).</summary>
    public IReadOnlyList<string> Where { get; init; } = [];

    /// <summary>Number of paths checked for this privilege.</summary>
    public int Of { get; init; }
}

/// <summary>Path whose ACL replaces the rights of /: what remains there, what it lost, and the commands that free it.</summary>
public sealed record MaskedPathDto
{
    public required string Path { get; init; }
    public IReadOnlyList<string> Remaining { get; init; } = [];
    public IReadOnlyList<string> Lost { get; init; } = [];

    /// <summary>"pveum acl delete …" on the token, on the user, or both.</summary>
    public IReadOnlyList<string> Commands { get; init; } = [];
}

/// <summary>Privilege of the application's role: granted everywhere it is used, or not; none of its paths read: not verified.</summary>
public sealed record TokenPrivilegeDto
{
    public required string Privilege { get; init; }
    public bool Granted { get; init; }

    /// <summary>No path of this privilege could be read (time limit): neither granted nor refused.</summary>
    public bool Unverified { get; init; }
}

/// <summary>Entry of GET /access/acl: path, type (user, group, token), user or token, role.</summary>
public sealed record PveAclEntry(string Path, string Type, string Ugid, string RoleId);
