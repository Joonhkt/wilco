using System.Formats.Asn1;
using System.Security.Cryptography.X509Certificates;

namespace Wilco.Connecteur.Tunnel;

/// <summary>Role carried by a certificate of the internal CA (URI <c>urn:wilco:&lt;rôle&gt;[:&lt;id&gt;]</c> in the SAN).</summary>
public enum RoleCertificat
{
    /// <summary>Connector of a zone: opens <c>/tunnel</c> to the core.</summary>
    Connecteur,

    /// <summary>Core: tunnel listener, and <c>/sync</c> client on the portal.</summary>
    Coeur,
}

/// <summary>Identity read from a certificate: role and identifier (that of the connector, empty for the core).</summary>
public sealed record IdentiteCertificat(RoleCertificat Role, string Id);

/// <summary>
///     Rules of the port 7424 certificates. Pure core:
///     <list type="bullet">
///         <item>a certificate is only accepted if it chains to the pinned internal CA (no other root, not even the system ones) and is within
///         validity;</item>
///         <item>it is bound to a path: a connector certificate only opens <c>/tunnel</c>, the core one only <c>/sync</c>.</item>
///     </list>
///     The certificates are signed by the internal CA at enrollment; here, their check.
/// </summary>
public static class CertificatsTunnel
{
    /// <summary>Prefix of the identity URI in the SAN.</summary>
    public const string PrefixeUri = "urn:wilco:";

    /// <summary>Path of the connector tunnel.</summary>
    public const string CheminTunnel = "/tunnel";

    /// <summary>Path of the portal synchronization.</summary>
    public const string CheminSync = "/sync";

    /// <summary>Default port (PO), configurable; fallback to 443 if 7424 is blocked outbound.</summary>
    public const int PortDefaut = 7424;

    private const string _OidSan = "2.5.29.17";

    /// <summary>
    ///     True if <paramref name="certificat" /> is valid at <paramref name="maintenant" /> and chains to <paramref name="ac" /> only
    ///     (custom trust, without the system roots, without online revocation).
    /// </summary>
    public static bool Valider(X509Certificate2? certificat, X509Certificate2 ac, DateTimeOffset maintenant)
    {
        if (certificat is null || maintenant < certificat.NotBefore.ToUniversalTime() || maintenant > certificat.NotAfter.ToUniversalTime())
            return false;
        using var chaine = new X509Chain();
        chaine.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        chaine.ChainPolicy.CustomTrustStore.Add(ac);
        chaine.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        chaine.ChainPolicy.VerificationTime = maintenant.UtcDateTime;
        chaine.ChainPolicy.VerificationTimeIgnored = false;
        if (!chaine.Build(certificat))
            return false;
        // The root of the built chain is indeed the pinned CA (and not another root of the same name).
        var racine = chaine.ChainElements[^1].Certificate;
        return racine.RawDataMemory.Span.SequenceEqual(ac.RawDataMemory.Span);
    }

    /// <summary>Identity of the certificate (a single <c>urn:wilco:</c> URI), null if absent, multiple or unknown.</summary>
    public static IdentiteCertificat? Identite(X509Certificate2? certificat)
    {
        if (certificat?.Extensions[_OidSan] is not { } san)
            return null;
        var uris = Uris(san.RawData).Where(u => u.StartsWith(PrefixeUri, StringComparison.Ordinal)).ToList();
        return uris.Count == 1 ? Lire(uris[0]) : null;
    }

    /// <summary>Identity of a <c>urn:wilco:connecteur:&lt;id&gt;</c> or <c>urn:wilco:coeur</c> URI, null otherwise.</summary>
    public static IdentiteCertificat? Lire(string uri)
    {
        var parties = uri[PrefixeUri.Length..].Split(':');
        return parties switch
        {
            ["connecteur", var id] when IdValide(id) => new IdentiteCertificat(RoleCertificat.Connecteur, id),
            ["coeur"] => new IdentiteCertificat(RoleCertificat.Coeur, ""),
            _ => null
        };
    }

    /// <summary>True if this role can open this path: connector → <c>/tunnel</c>, core → <c>/sync</c>, nothing else.</summary>
    public static bool CheminAutorise(RoleCertificat role, string? chemin) => role switch
    {
        RoleCertificat.Connecteur => string.Equals(chemin, CheminTunnel, StringComparison.Ordinal),
        RoleCertificat.Coeur => string.Equals(chemin, CheminSync, StringComparison.Ordinal),
        _ => false
    };

    /// <summary>Connector identifier: 1 to 63 characters a-z, 0-9, hyphen.</summary>
    public static bool IdValide(string? id) =>
        id is { Length: > 0 and <= 63 } && id.All(c => c is >= 'a' and <= 'z' or >= '0' and <= '9' or '-') && id[0] != '-';

    private static List<string> Uris(byte[] san)
    {
        var uris = new List<string>();
        try
        {
            var lecteur = new AsnReader(san, AsnEncodingRules.DER).ReadSequence();
            var uri = new Asn1Tag(TagClass.ContextSpecific, 6);
            while (lecteur.HasData)
            {
                if (lecteur.PeekTag() == uri)
                    uris.Add(lecteur.ReadCharacterString(UniversalTagNumber.IA5String, uri));
                else
                    lecteur.ReadEncodedValue();
            }
        }
        catch (AsnContentException)
        {
            return [];
        }

        return uris;
    }
}
