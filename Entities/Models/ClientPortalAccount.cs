namespace Entities.Models;

/// <summary>
///     "Portal" block of a client's page (one local account per client, member of the "client-&lt;nom&gt;" group): directory ready,
///     operator connected to the directory (the actions depend on it), group name, account address and portal role.
/// </summary>
public sealed record ClientPortalAccountDto(
    bool DirectoryReady,
    bool SignedIn,
    string? GroupName,
    string? Email,
    PortalRole Role,
    DateTimeOffset? UpdatedAt,
    string? UpdatedBy);

/// <summary>Create or replace a client's portal account: sign-in address (one-time code by email) and role.</summary>
public sealed record ClientPortalAccountRequest
{
    public string Email { get; init; } = "";
    public PortalRole Role { get; init; }
}
