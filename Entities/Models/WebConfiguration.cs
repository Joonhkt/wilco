namespace Entities.Models;

/// <summary>
///     Interface configuration read from the API (no more sign-in, address or HTTPS variables in the interface's .env):
///     application address, trusted proxies of the interface, mode and names of the HTTPS certificate. Null or empty: the setting has no value.
///     The sign-in providers and the directory are not here: the sign-in page reads them from the API each time it opens.
/// </summary>
public sealed record WebConfigurationDto
{
    /// <summary>Application address in effect (setting, otherwise PUBLIC_URL of the API); null: none.</summary>
    public string? PublicUrl { get; init; }

    /// <summary>"securite.proxys-interface" setting.</summary>
    public string TrustedProxies { get; init; } = "";

    /// <summary>"securite.https.mode" setting: auto (wilco's certificate) or off (TLS proxy in front).</summary>
    public string HttpsMode { get; init; } = "";

    /// <summary>"securite.https.noms" setting.</summary>
    public string CertificateNames { get; init; } = "";
}
