namespace Entities.Models;

/// <summary>Group of the Certificates page, in display order.</summary>
public enum CertificateGroup
{
    Wilco,
    Nodes,
    Pinned,
    Gatus
}

/// <summary>Origin of a certificate: "Type" column of the Certificates page.</summary>
public enum CertificateOrigin
{
    SelfSigned,
    Imported,
    Acme,
    Fingerprint,
    Watched
}

/// <summary>State of a certificate: valid, to renew (orange), expiring (red); a fingerprint is pinned.</summary>
public enum CertificateState
{
    Valid,
    Renew,
    Expiring,
    Changed,
    Pinned,

    /// <summary>Certificate of a PBS that wilco could not read (missing right, silent PBS): a "not read" line rather than a banner.</summary>
    Unread
}

/// <summary>One line of the Certificates page.</summary>
public sealed record CertificateEntryDto
{
    public CertificateGroup Group { get; init; }
    public required string Name { get; init; }

    /// <summary>Line under the name ("Node · Paris DC1", wilco address…).</summary>
    public string Context { get; init; } = "";

    public CertificateOrigin Origin { get; init; }
    public CertificateState State { get; init; }
    public DateTimeOffset? NotBefore { get; init; }
    public DateTimeOffset? NotAfter { get; init; }
    public int? DaysLeft { get; init; }
    public string? Subject { get; init; }
    public string? Issuer { get; init; }
    public string? Fingerprint { get; init; }

    /// <summary>Node whose served certificate is the one pinned by its datacenter: an import pins it again, an ACME renewal cuts the connection.</summary>
    public bool ServesPinnedFingerprint { get; init; }

    /// <summary>Pinned fingerprint of a datacenter: certificate presented instead (ACME renewal), its issuer and its end; null if it is the same.</summary>
    public string? PresentedFingerprint { get; init; }

    public string? PresentedIssuer { get; init; }

    public DateTimeOffset? PresentedNotAfter { get; init; }

    /// <summary>Presented certificate trusted by a public authority (Let's Encrypt or equivalent): "Verify" rather than a fingerprint.</summary>
    public bool PresentedPubliclyTrusted { get; init; }

    public IReadOnlyList<string> SubjectAltNames { get; init; } = [];

    public string? DatacenterId { get; init; }
    public string? DatacenterName { get; init; }
    public DatacenterProtection Protection { get; init; } = DatacenterProtection.Production;
    public string? Node { get; init; }

    /// <summary>ACME configured on the node (domain set): "Renew with ACME"; otherwise "Enable ACME".</summary>
    public bool AcmeConfigured { get; init; }

    /// <summary>PBS server (port 8007): read-only here.</summary>
    public bool Pbs { get; init; }

    /// <summary>Pinned fingerprint of an IPMI: read-only, actions on the node page.</summary>
    public bool Ipmi { get; init; }

    public string? AcmeDomain { get; init; }
    public string? AcmeAccount { get; init; }
}

/// <summary>Certificates page: the lines known to the API (nodes, fingerprints), the thresholds, and what could not be read.</summary>
public sealed record CertificatesOverviewDto
{
    public IReadOnlyList<CertificateEntryDto> Entries { get; init; } = [];
    public int WarningDays { get; init; } = 30;
    public int CriticalDays { get; init; } = 7;
    public IReadOnlyList<string> Skipped { get; init; } = [];
}

/// <summary>Import of a certificate on a node (POST /nodes/{nœud}/certificates/custom): PEM chain and PEM key, never kept.</summary>
public sealed record NodeCertificateImportRequest
{
    public string Certificates { get; init; } = "";
    public string Key { get; init; } = "";

    /// <summary>Never the private key (logs, error messages).</summary>
    public override string ToString() => $"{nameof(NodeCertificateImportRequest)} {{ Certificates = {Certificates.Length} car., Key = *** }}";
}

/// <summary>"Enable ACME" on a node: account (created if missing), domain, HTTP or DNS challenge (plugin and its variables), then order.</summary>
public sealed record AcmeActivationRequest
{
    public string Account { get; init; } = "default";
    public string Email { get; init; } = "";
    public string Domain { get; init; } = "";

    /// <summary>False: HTTP challenge (port 80 of the node reachable); true: DNS challenge through a plugin.</summary>
    public bool Dns { get; init; }

    /// <summary>API of the Proxmox DNS plugin (cloudflare, ovh, gandi…).</summary>
    public string DnsApi { get; init; } = "";

    /// <summary>Plugin variables, one "KEY=value" per line (secrets sent to Proxmox, never kept by wilco).</summary>
    public string DnsData { get; init; } = "";

    /// <summary>Let's Encrypt test directory (untrusted certificate, for trials).</summary>
    public bool Staging { get; init; }

    /// <summary>Never the DNS plugin variables (API tokens).</summary>
    public override string ToString() =>
        $"{nameof(AcmeActivationRequest)} {{ Account = {Account}, Email = {Email}, Domain = {Domain}, Dns = {Dns}, DnsApi = {DnsApi}, DnsData = ***, Staging = {Staging} }}";
}

/// <summary>wilco certificate imported (the HTTPS binding is reloaded by the interface): trace for the audit.</summary>
public sealed record WilcoCertificateAuditRequest
{
    public string Subject { get; init; } = "";
    public string Fingerprint { get; init; } = "";
    public DateTimeOffset NotAfter { get; init; }
    public bool Success { get; init; } = true;

    /// <summary>Self-signed certificate regenerated (9486) rather than imported (9476).</summary>
    public bool Regenerated { get; init; }

    /// <summary>Written before a regeneration: the certificate about to be replaced (the new one is not known yet).</summary>
    public bool Asked { get; init; }

    public string? Error { get; init; }
}

/// <summary>"Accept the new fingerprint" (Certificates): the old and the new one as shown and confirmed.</summary>
public sealed record FingerprintAcceptRequest
{
    public string OldFingerprint { get; init; } = "";

    public string NewFingerprint { get; init; } = "";
}
