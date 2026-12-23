namespace Entities.Models;

/// <summary>
///     Arming code to copy: 4 digits, single-use and short-lived, specific to a person and a datacenter. Safeguard
///     against arming a production datacenter mechanically (the code is shown to be retyped, it is not a secret).
/// </summary>
public sealed record ArmingChallengeDto
{
    /// <summary>
    ///     False if no code is required ("Code to copy to arm" setting disabled, or test datacenter): arming is done
    ///     without a code, and the following fields are empty.
    /// </summary>
    public bool Required { get; init; }

    /// <summary>True if this datacenter is armed by passkey (production, setting active): no code, the window offers the passkey.</summary>
    public bool Passkey { get; init; }

    /// <summary>Identifier of the code shown, to be sent back with the copied code.</summary>
    public string? ChallengeId { get; init; }

    /// <summary>The 4 digits to copy.</summary>
    public string? Code { get; init; }

    /// <summary>End of validity of the code; beyond that, a new code must be requested.</summary>
    public DateTimeOffset? ExpiresAt { get; init; }
}

/// <summary>Arming request: the copied code and the identifier of the code shown (both empty if no code is required).</summary>
public sealed record ArmRequest
{
    public string? ChallengeId { get; init; }
    public string? Code { get; init; }

    /// <summary>Never the copied code in a trace, even if it is not a secret.</summary>
    public override string ToString() => $"ArmRequest {{ ChallengeId = {ChallengeId}, Code = {(Code is null ? "null" : "***")} }}";
}
