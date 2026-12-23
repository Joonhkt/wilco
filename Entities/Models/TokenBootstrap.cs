using Entities.Services;

namespace Entities.Models;

/// <summary>
///     "wilco creates the token" ("New datacenter" wizard): the address and TLS policy entered (<see cref="Settings" />,
///     its <c>TokenId</c> = the requested token), the Proxmox account (root@pam by default), its password and the second factor code if it has
///     one. The password and the code are only used for this call: never saved, logged, audited nor sent back.
/// </summary>
public sealed record TokenBootstrapRequest
{
    public DatacenterUpsertRequest Settings { get; init; } = new();

    public string Account { get; init; } = "root@pam";

    public string Password { get; init; } = "";

    /// <summary>One-time code (TOTP), asked for only if Proxmox answered that the account has a second factor.</summary>
    public string? Otp { get; init; }

    public PveTokenAccess Access { get; init; } = PveTokenAccess.Manage;

    /// <summary>Role of {app} on / (null: <see cref="TokenCommands.PveRole" />); a free name suggested ("Wilco-2") after <see cref="TokenBootstrapStatus.RoleNotFromApp" />.</summary>
    public string? Role { get; init; }

    /// <summary>Lab role (null: <see cref="TokenCommands.PveLaboRole" />); a free name suggested ("WilcoLabo-2") after <see cref="TokenBootstrapStatus.RoleNotFromApp" />.</summary>
    public string? LaboRole { get; init; }

    /// <summary>Never the password nor the code.</summary>
    public override string ToString() =>
        $"{nameof(TokenBootstrapRequest)} {{ ApiUrl = {Settings.ApiUrl}, TokenId = {Settings.TokenId}, Account = {Account}, Access = {Access}, Role = {Role}, LaboRole = {LaboRole}, Password = ***, Otp = {(string.IsNullOrEmpty(Otp) ? "(vide)" : "***")} }}";
}

public enum TokenBootstrapStatus
{
    /// <summary>Token created: its identifier and secret are returned once.</summary>
    Created,

    /// <summary>The account has a second factor: ask again with the one-time code.</summary>
    NeedOtp,

    /// <summary>
    ///     The presented certificate is not recognized by the TLS policy entered: nothing was sent (neither password nor code); its fingerprint
    ///     (<see cref="TokenBootstrapResult.ObservedFingerprint" />) must be compared with Proxmox's, then pinned.
    /// </summary>
    CertificateToCheck,

    /// <summary>The token already exists: nothing was written; <see cref="TokenBootstrapResult.SuggestedTokenId" /> suggests a free name.</summary>
    TokenExists,

    /// <summary>
    ///     The token's user exists without having been created by {app} (comment without <see cref="TokenCommands.PveUserComment" />): nothing
    ///     was written (the token would inherit its rights); <see cref="TokenBootstrapResult.SuggestedTokenId" /> suggests a free user.
    /// </summary>
    UserNotFromApp,

    /// <summary>
    ///     A role with this name exists with privileges other than those of the chosen access (more or fewer): nothing was written, it is
    ///     never reused nor modified; <see cref="TokenBootstrapResult.ConflictingRole" /> names it, <see cref="TokenBootstrapResult.SuggestedRole" />
    ///     suggests a free name.
    /// </summary>
    RoleNotFromApp,

    /// <summary>
    ///     The user belongs to {app} but already holds rights other than the chosen access (token with <c>privsep=0</c>: they would go to the
    ///     token; if widened, its old token would inherit them): nothing was written; <see cref="TokenBootstrapResult.SuggestedTokenId" /> suggests
    ///     another user.
    /// </summary>
    UserOtherAccess
}

/// <summary>Outcome of "wilco creates the token"; the secret is only in it once created, never in <see cref="ToString" />.</summary>
public sealed record TokenBootstrapResult
{
    public TokenBootstrapStatus Status { get; init; }

    public string TokenId { get; init; } = "";

    public string? TokenSecret { get; init; }

    public string? SuggestedTokenId { get; init; }

    /// <summary>Existing role refused (<see cref="TokenBootstrapStatus.RoleNotFromApp" />).</summary>
    public string? ConflictingRole { get; init; }

    /// <summary>Free role name suggested instead of <see cref="ConflictingRole" /> ("Wilco-2"), null if everything is taken.</summary>
    public string? SuggestedRole { get; init; }

    /// <summary>SHA-256 fingerprint of the presented certificate (<see cref="TokenBootstrapStatus.CertificateToCheck" />).</summary>
    public string? ObservedFingerprint { get; init; }

    /// <summary>What was done, one line per object (user created or reused, role created or reused, rights set).</summary>
    public IReadOnlyList<string> Steps { get; init; } = [];

    public override string ToString() =>
        $"{nameof(TokenBootstrapResult)} {{ Status = {Status}, TokenId = {TokenId}, TokenSecret = {(string.IsNullOrEmpty(TokenSecret) ? "(vide)" : "***")}, SuggestedTokenId = {SuggestedTokenId}, SuggestedRole = {SuggestedRole} }}";
}
