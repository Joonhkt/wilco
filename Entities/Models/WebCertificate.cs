namespace Entities.Models;

/// <summary>
///     HTTPS certificate served by the interface, sent by the interface to the API (startup, import, "Regenerate") for the health item
///     "Self-signed interface": the API never probes the public address.
/// </summary>
public sealed record WebCertificateStateDto
{
    /// <summary>Issuer = subject: no authority signed it.</summary>
    public bool SelfSigned { get; init; }

    public string Subject { get; init; } = "";
    public string Issuer { get; init; } = "";
    public DateTimeOffset NotAfter { get; init; }

    /// <summary>SHA-256 fingerprint in hexadecimal.</summary>
    public string Fingerprint { get; init; } = "";

    /// <summary>Set by the API on receipt.</summary>
    public DateTimeOffset? ReportedAt { get; init; }
}
