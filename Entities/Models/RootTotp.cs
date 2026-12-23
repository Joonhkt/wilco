namespace Entities.Models;

/// <summary>
///     Step 1 of "Set up root 2FA" (Health, <c>POST api/health/root-totp/secret</c>): TOTP secret drawn by the API, shown only once
///     in this window and kept nowhere. Reserved for this window: never reused in another DTO, nor in a log
///     (<see cref="ToString" /> overridden).
/// </summary>
public sealed record RootTotpSecretDto
{
    /// <summary>Base32 secret (key to enter by hand).</summary>
    public required string Secret { get; init; }

    /// <summary>otpauth:// address of the QR code.</summary>
    public required string Uri { get; init; }

    /// <summary>Node reached with the SSH key where the TOTP will be set.</summary>
    public required string Node { get; init; }

    public override string ToString() => $"RootTotpSecretDto {{ Node = {Node} }}";
}

/// <summary>Step 2: the address from step 1 and the 6-digit code, checked again by the API before any write.</summary>
public sealed record RootTotpRequest
{
    public required string Uri { get; init; }
    public required string Code { get; init; }

    public override string ToString() => "RootTotpRequest { *** }";
}

/// <summary>Step 3: TOTP set; recovery codes shown only once (empty: <see cref="RecoveryError" /> says why).</summary>
public sealed record RootTotpResultDto
{
    public required string Node { get; init; }
    public IReadOnlyList<string> RecoveryCodes { get; init; } = [];
    public string? RecoveryError { get; init; }

    public override string ToString() => $"RootTotpResultDto {{ Node = {Node}, RecoveryCodes = {RecoveryCodes.Count} }}";
}
