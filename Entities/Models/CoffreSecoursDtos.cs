namespace Entities.Models;

/// <summary>Recovery code of the vault: its state, never the code.</summary>
public sealed record CoffreSecoursEtatDto
{
    public bool Exists { get; init; }
    public DateTimeOffset? CreatedAt { get; init; }
    public string? CreatedBy { get; init; }
    public DateTimeOffset? CopiedAt { get; init; }
    public int Secrets { get; init; }
    public DateTimeOffset? LockedUntil { get; init; }
}

/// <summary>Recovery code created: the code, shown this time only.</summary>
public sealed record CoffreSecoursCreeDto
{
    public required string Code { get; init; }
    public required CoffreSecoursEtatDto State { get; init; }
}

/// <summary>Restore the vault with the recovery code.</summary>
public sealed record CoffreSecoursRestaurerRequest
{
    public string Code { get; init; } = "";
}

/// <summary>Vault restored: secrets put back (those that were missing), audit chain key put back or already the right one.</summary>
public sealed record CoffreSecoursRestaureDto
{
    public int Restored { get; init; }
    public bool ChainKeyRestored { get; init; }

    /// <summary>Secrets of the copy not put back: their address changed since, they are to be typed again.</summary>
    public int SetAside { get; init; }
}
