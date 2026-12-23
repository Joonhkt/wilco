namespace Entities.Models;

/// <summary>State of the "Proxmox identities" block of a datacenter.</summary>
public enum IdentityBlockState
{
    /// <summary>No creation token: writes go out with the shared token of the datacenter.</summary>
    Disabled,

    /// <summary>Enabled, no run finished yet.</summary>
    FirstPass,

    /// <summary>Enabled, accounts read at the last run.</summary>
    Active,

    /// <summary>A wilco-* group is suspicious: nothing is created.</summary>
    Blocked,

    /// <summary>The last run could not read the accounts (token refused, datacenter unreachable).</summary>
    ReadFailed,

    /// <summary>"Stop only" done: no more runs, the kept accounts stay listed (their tokens are valid until they expire).</summary>
    Stopped
}

/// <summary>A Proxmox account of the "wilco" realm: never the secret of a token.</summary>
public sealed record IdentityAccountDto
{
    /// <summary>Name of the person (login), or name of the assumed account.</summary>
    public string Person { get; init; } = "";

    /// <summary>Proxmox account (<c>nom@wilco</c>).</summary>
    public string UserId { get; init; } = "";

    /// <summary>Proxmox group of the profile (<c>wilco-operateur</c>).</summary>
    public string? Group { get; init; }

    /// <summary>"all" (the whole datacenter), "datacenter" (this datacenter), null for an assumed account.</summary>
    public string? Scope { get; init; }

    /// <summary>Expiry of the person's token, null if they do not have one yet.</summary>
    public DateTimeOffset? TokenEnd { get; init; }

    /// <summary>"ready", "renew", "create" or "removed".</summary>
    public string State { get; init; } = "ready";

    /// <summary>Account of a process with no person behind it (schedulers).</summary>
    public bool Assumed { get; init; }
}

/// <summary>A suspicious wilco-* group (read from Proxmox): the reason says what to take out of it.</summary>
public sealed record IdentityGroupIssueDto
{
    public string Group { get; init; } = "";

    /// <summary>"ForeignMember" (account outside the realm) or "ForbiddenPrivilege" (forbidden right).</summary>
    public string Kind { get; init; } = "";

    public string Detail { get; init; } = "";
}

/// <summary>"Proxmox identities" block of a datacenter.</summary>
public sealed record IdentitiesDto
{
    public IdentityBlockState State { get; init; }

    /// <summary>Datacenter served by a connector outside the stack: the creation token is set on its VM.</summary>
    public bool Remote { get; init; }

    public IReadOnlyList<IdentityAccountDto> Accounts { get; init; } = [];
    public IReadOnlyList<IdentityGroupIssueDto> Issues { get; init; } = [];

    /// <summary>Why the read failed ("Could not be read" block).</summary>
    public string? Error { get; init; }

    /// <summary>End of the last run.</summary>
    public DateTimeOffset? LastPass { get; init; }

    /// <summary>Start of the next periodic run.</summary>
    public DateTimeOffset? NextPass { get; init; }

    /// <summary>Lifetime of each person's token (days): it is renewed one sixth before its expiry.</summary>
    public int RotationDays { get; init; }

    /// <summary>Accounts created by the last run, counted for the progress of the first run.</summary>
    public int Created { get; init; }

    /// <summary>Datacenter name, to retype for "Stop and delete".</summary>
    public string DatacenterName { get; init; } = "";

    /// <summary>"See the preparation": the root commands filled in (<see cref="Services.IdentityPrep" />), without any secret.</summary>
    public IReadOnlyList<IdentityPrepLine> Preparation { get; init; } = [];
}

/// <summary>A preparation command and its comment line ("# …").</summary>
public sealed record IdentityPrepLine(string Comment, string Command);

/// <summary>Rollback: "stop" (accounts kept) or "delete" (accounts and tokens deleted, name retyped).</summary>
public sealed record IdentityStopRequest
{
    public string Mode { get; init; } = "stop";

    /// <summary>Datacenter name retyped (required for "delete").</summary>
    public string? ConfirmName { get; init; }
}

/// <summary>Account creation token to put in the vault (datacenter served by the connector of the stack).</summary>
public sealed record IdentityTokenRequest
{
    public string Secret { get; init; } = "";

    public override string ToString() => nameof(IdentityTokenRequest);
}
