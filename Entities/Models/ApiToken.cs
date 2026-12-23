namespace Entities.Models;

/// <summary>Personal API token ("My account"): never its secret, only enough to recognize it.</summary>
public sealed record ApiTokenDto
{
    public long Id { get; init; }
    public string Name { get; init; } = "";

    /// <summary>Start of the token ("wlc_AbCd"), to recognize it.</summary>
    public string Hint { get; init; } = "";

    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset ExpiresAt { get; init; }
    public DateTimeOffset? LastUsedAt { get; init; }
    public bool Expired { get; init; }

    /// <summary>Days left when the expiry is near ("securite.jetons.alerte-expiration" setting); null otherwise or if already expired.</summary>
    public int? ExpiresInDays { get; init; }

    /// <summary>Rights of the token (<see cref="Entities.Services.ApiTokenScopes" />); null: older token, "All my rights".</summary>
    public string? Scope { get; init; }

    /// <summary>Adresses permises (<see cref="Entities.Services.ApiTokenIps" />) ; null : toutes.</summary>
    public string? AllowedIps { get; init; }

    /// <summary>Calls accepted over the last 24 hours.</summary>
    public int Calls24h { get; init; }

    /// <summary>Rights of the token that the person no longer has: the token no longer has them ("lost" badge).</summary>
    public IReadOnlyList<string> Lost { get; init; } = [];

    /// <summary>Object groups of the key; null: everywhere the person has rights.</summary>
    public IReadOnlyList<string>? Perimeter { get; init; }

    /// <summary>The same object groups, named, each one marked "lost" if the person no longer has it (neither does the key); empty: everywhere.</summary>
    public IReadOnlyList<ApiTokenPerimeterGroupDto> PerimeterGroups { get; init; } = [];
}

/// <summary>An object group of a restricted key: its name, and "lost" when the person no longer has this group.</summary>
public sealed record ApiTokenPerimeterGroupDto(string Id, string Name, bool Lost);

/// <summary>An object group that the person can tick for their key: automatic ("Datacenter Paris") or their own, with its number of objects.</summary>
public sealed record ApiTokenPerimeterChoiceDto(string Id, string Name, int Objects, bool BuiltIn);

/// <summary>My tokens, and the settings the form needs.</summary>
public sealed record ApiTokenListDto
{
    /// <summary>Tokens accepted ("securite.jetons.actifs" setting).</summary>
    public bool Enabled { get; init; }

    /// <summary>Lab MCP server open ("labo.mcp.actif" setting).</summary>
    public bool McpEnabled { get; init; }

    public int DefaultDays { get; init; }
    public int MaxDays { get; init; }

    /// <summary>Entra ID account: roles and groups of the token frozen at its creation, shorter lifetime ("securite.jetons.duree-max-entra").</summary>
    public bool RightsFrozen { get; init; }

    /// <summary>Emergency account: no API token (creation refused, existing tokens refused when used).</summary>
    public bool BreakGlass { get; init; }

    public IReadOnlyList<ApiTokenDto> Tokens { get; init; } = [];

    /// <summary>Rights that the person can give to a token (the other checkboxes are greyed out).</summary>
    public IReadOnlyList<string> Available { get; init; } = [];

    /// <summary>Productions armed by passkey: a token that writes there is signed at its creation (empty outside this mode).</summary>
    public IReadOnlyList<ApiTokenProductionDto> PasskeyProductions { get; init; } = [];

    /// <summary>Object groups that I can tick for a key: those where I have rights, all of them if I have "All".</summary>
    public IReadOnlyList<ApiTokenPerimeterChoiceDto> Groups { get; init; } = [];
}

/// <summary>Active token of a person, seen by an administrator (Rights page, Tokens tab): never its secret.</summary>
public sealed record ApiTokenAdminDto
{
    public string OwnerId { get; init; } = "";
    public string OwnerLogin { get; init; } = "";
    public string? OwnerName { get; init; }
    public bool RightsFrozen { get; init; }
    public required ApiTokenDto Token { get; init; }

    /// <summary>Rights that the person can give to this token ("Rights" window).</summary>
    public IReadOnlyList<string> Available { get; init; } = [];

    /// <summary>Object groups that the administrator can tick for this key: those of the person, without ever widening the key.</summary>
    public IReadOnlyList<ApiTokenPerimeterChoiceDto> Groups { get; init; } = [];
}

public sealed record ApiTokenCreateRequest
{
    public string Name { get; init; } = "";

    /// <summary>Lifetime in days; the default from the Settings if missing.</summary>
    public int? Days { get; init; }

    /// <summary>Rights of the token (<see cref="Entities.Services.ApiTokenScopes" />); "Read everything" if missing.</summary>
    public string? Scope { get; init; }

    /// <summary>Allowed addresses: IP addresses or CIDR networks separated by commas; empty: all.</summary>
    public string? AllowedIps { get; init; }

    /// <summary>
    ///     Production under "Production arming by passkey": scope of the token signed by the passkey, one per production datacenter where it
    ///     will write; required for a token that writes.
    /// </summary>
    public IReadOnlyList<ApiTokenPasskeyProof> Passkeys { get; init; } = [];

    /// <summary>
    ///     "Only here": object groups where the key acts, among those where the person has rights; missing or empty: everywhere the person
    ///     has rights. A restricted key never has PBS, clients, audit, settings or rights.
    /// </summary>
    public IReadOnlyList<string>? Perimeter { get; init; }
}

/// <summary>Scope of a token signed by the passkey for a production datacenter.</summary>
public sealed record ApiTokenPasskeyProof
{
    public string DatacenterId { get; init; } = "";
    public PasskeyResponseRequest Proof { get; init; } = new();
}

/// <summary>Production datacenter or PBS server where a token that writes must be signed by passkey.</summary>
public sealed record ApiTokenProductionDto
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public EndpointKind Kind { get; init; }
}

/// <summary>New rights of a token ("Rights" button), never more than those of the person.</summary>
public sealed record ApiTokenScopeRequest
{
    public string Scope { get; init; } = "";

    /// <summary>Allowed addresses; null: unchanged, empty: all.</summary>
    public string? AllowedIps { get; init; }

    /// <summary>
    ///     Object groups of the key; null: unchanged, empty: everywhere the person has rights. An administrator can only
    ///     restrict someone else's key, never widen it.
    /// </summary>
    public IReadOnlyList<string>? Perimeter { get; init; }
}

/// <summary>Token created: the secret is returned only here, only once.</summary>
public sealed record ApiTokenCreatedDto
{
    public required string Token { get; init; }
    public required ApiTokenDto Info { get; init; }

    /// <summary>Never the secret in a log.</summary>
    public override string ToString() => $"{nameof(ApiTokenCreatedDto)} {{ Id = {Info.Id}, Name = {Info.Name} }}";
}
