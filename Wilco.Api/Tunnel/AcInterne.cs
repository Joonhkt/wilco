using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Wilco.Connecteur.Coffre;
using Wilco.Connecteur.Tunnel;

namespace Wilco.Api.Tunnel;

/// <summary>
///     Internal CA of the core: only root of the certificates of port 7424. Its private key is in the vault
///     (never in the database, a log or a DTO); the CA certificate (public) goes with it. It signs the request (CSR) of an enrolled
///     connector: 30-day certificate, bound to the connector role (therefore to the single path <c>/tunnel</c>), only the request's
///     public key is taken over (subject and extensions of the request ignored).
/// </summary>
public sealed class AcInterne : IDisposable
{
    /// <summary>Lifetime of a connector certificate (decision: 30 days, renewed on its own).</summary>
    public static readonly TimeSpan DureeCertificat = TimeSpan.FromDays(30);

    private static readonly CleSecret _CleCoffre = CleSecret.DuCoeur("ac-interne-cle");
    private static readonly CleSecret _CertificatCoffre = CleSecret.DuCoeur("ac-interne-certificat");
    private readonly ECDsa _Cle;

    private AcInterne(X509Certificate2 certificat, ECDsa cle)
    {
        Certificat = certificat;
        _Cle = cle;
    }

    /// <summary>CA certificate (public).</summary>
    public X509Certificate2 Certificat { get; }

    /// <summary>Fingerprint of the CA, pinned by the <c>enroler</c> command.</summary>
    public string Empreinte => Liaison.Empreinte(Certificat);

    /// <summary>
    ///     CA read from the vault, created and stored on first use (10 years); never recreated when connectors are linked
    ///     (<paramref name="creationInterdite" />, no. 42: lost vault = restore, not silently a new CA).
    /// </summary>
    public static AcInterne ChargerOuCreer(ICoffreSecrets coffre, DateTimeOffset maintenant, bool creationInterdite = false)
    {
        if (coffre.Lire(_CleCoffre) is { } clePem && coffre.Lire(_CertificatCoffre) is { } certificatPem)
        {
            var cle = ECDsa.Create();
            cle.ImportFromPem(clePem);
            return new AcInterne(X509Certificate2.CreateFromPem(certificatPem), cle);
        }

        if (creationInterdite)
            throw new InvalidOperationException(ServiceEnrolement.RestaurerCoffre);
        var ac = Creer(maintenant);
        coffre.Ecrire(_CleCoffre, ac._Cle.ExportPkcs8PrivateKeyPem());
        coffre.Ecrire(_CertificatCoffre, ac.Certificat.ExportCertificatePem());
        return ac;
    }

    /// <summary>New self-signed P-256 CA (without vault: tests).</summary>
    public static AcInterne Creer(DateTimeOffset maintenant)
    {
        var cle = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var demande = new CertificateRequest("CN=Wilco AC interne", cle, HashAlgorithmName.SHA256);
        demande.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, true, 0, true));
        demande.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
        demande.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(demande.PublicKey, false));
        using var autoSigne = demande.CreateSelfSigned(maintenant.AddMinutes(-5), maintenant.AddYears(10));
        return new AcInterne(X509CertificateLoader.LoadCertificate(autoSigne.RawData), cle);
    }

    /// <summary>
    ///     Signs the request <paramref name="csrPem" /> of a connector: request signature verified, P-256 key required; certificate of
    ///     <see cref="DureeCertificat" /> with the role <c>urn:wilco:connecteur:&lt;id&gt;</c>, TLS client only. Null if the request is
    ///     refused (unreadable, badly signed, other key, invalid identifier).
    /// </summary>
    public X509Certificate2? Emettre(string? csrPem, string id, DateTimeOffset maintenant) =>
        ClePublique(csrPem) is { } cle && CertificatsTunnel.IdValide(id) ? Signer(cle, id, maintenant) : null;

    /// <summary>Public key (SPKI) of a properly signed P-256 request, null otherwise.</summary>
    public static byte[]? ClePublique(string? csrPem)
    {
        if (string.IsNullOrWhiteSpace(csrPem) || csrPem.Length > 8192)
            return null;
        try
        {
            // Request signature verified by default (proof of possession of the private key).
            var demande = CertificateRequest.LoadSigningRequestPem(csrPem, HashAlgorithmName.SHA256);
            using var ec = demande.PublicKey.GetECDsaPublicKey();
            // Curve given by its parameters (without OID): not named P-256, refused without exception.
            return ec is not null && ec.ExportParameters(false).Curve.Oid?.Value == ECCurve.NamedCurves.nistP256.Oid.Value
                ? demande.PublicKey.ExportSubjectPublicKeyInfo()
                : null;
        }
        catch (Exception ex) when (ex is CryptographicException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>
    ///     Core certificate for the 7424 listener (role <c>urn:wilco:coeur</c>, DNS names or IPs of <paramref name="noms" />), with its private
    ///     key, born here and never written: reissued at each startup and before it ends.
    /// </summary>
    public X509Certificate2 EmettreCoeur(IReadOnlyCollection<string> noms, DateTimeOffset maintenant)
    {
        using var cle = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var uri = CertificatsTunnel.PrefixeUri + "coeur";
        var demande = new CertificateRequest(new X500DistinguishedName("CN=" + uri), cle, HashAlgorithmName.SHA256);
        var san = new SubjectAlternativeNameBuilder();
        san.AddUri(new Uri(uri));
        foreach (var nom in noms.Where(n => !string.IsNullOrWhiteSpace(n)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (System.Net.IPAddress.TryParse(nom, out var ip))
                san.AddIpAddress(ip);
            else
                san.AddDnsName(nom);
        }

        demande.CertificateExtensions.Add(san.Build(false));
        demande.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        demande.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        demande.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1"), new Oid("1.3.6.1.5.5.7.3.2")], true));
        var serie = RandomNumberGenerator.GetBytes(16);
        serie[0] &= 0x7F;
        using var signataire = Certificat.CopyWithPrivateKey(_Cle);
        var fin = maintenant + DureeCertificat;
        using var public_ = demande.Create(signataire, maintenant.AddMinutes(-5), fin < Certificat.NotAfter ? fin : Certificat.NotAfter.ToUniversalTime(), serie);
        using var avecCle = public_.CopyWithPrivateKey(cle);
        // Reimported from PKCS#12: SslStream (Linux) requires a private key usable outside the ECDsa object.
        return X509CertificateLoader.LoadPkcs12(avecCle.Export(X509ContentType.Pkcs12), null);
    }

    /// <summary>
    ///     Certificate of one end of the /sync link core ↔ portal (all-in-one installation): P-256, role <c>urn:wilco:coeur</c> (TLS
    ///     client only) or <c>urn:wilco:portail</c> (TLS server only, role with no path anywhere else), key born here and returned as PEM. Each
    ///     side pins the other's fingerprint: the CA serves traceability, never the trust of the link.
    /// </summary>
    public CertificatLien EmettreLien(bool coeur, IReadOnlyCollection<string> noms, DateTimeOffset maintenant, TimeSpan duree)
    {
        using var cle = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var uri = CertificatsTunnel.PrefixeUri + (coeur ? "coeur" : "portail");
        var demande = new CertificateRequest(new X500DistinguishedName("CN=" + uri), cle, HashAlgorithmName.SHA256);
        var san = new SubjectAlternativeNameBuilder();
        san.AddUri(new Uri(uri));
        foreach (var nom in noms.Where(n => !string.IsNullOrWhiteSpace(n)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (System.Net.IPAddress.TryParse(nom, out var ip))
                san.AddIpAddress(ip);
            else
                san.AddDnsName(nom);
        }

        demande.CertificateExtensions.Add(san.Build(false));
        demande.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        demande.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        demande.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid(coeur ? "1.3.6.1.5.5.7.3.2" : "1.3.6.1.5.5.7.3.1")], true));
        var serie = RandomNumberGenerator.GetBytes(16);
        serie[0] &= 0x7F;
        using var signataire = Certificat.CopyWithPrivateKey(_Cle);
        var fin = maintenant + duree;
        using var emis = demande.Create(signataire, maintenant.AddMinutes(-5), fin < Certificat.NotAfter ? fin : Certificat.NotAfter.ToUniversalTime(), serie);
        return new CertificatLien(emis.ExportCertificatePem(), cle.ExportPkcs8PrivateKeyPem(), Liaison.Empreinte(emis), emis.NotAfter.ToUniversalTime());
    }

    private X509Certificate2 Signer(byte[] spki, string id, DateTimeOffset maintenant)
    {
        var uri = $"{CertificatsTunnel.PrefixeUri}connecteur:{id}";
        var cle = PublicKey.CreateFromSubjectPublicKeyInfo(spki, out _);
        var demande = new CertificateRequest(new X500DistinguishedName("CN=" + uri), cle, HashAlgorithmName.SHA256);
        var san = new SubjectAlternativeNameBuilder();
        san.AddUri(new Uri(uri));
        demande.CertificateExtensions.Add(san.Build(true));
        demande.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        demande.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        demande.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.2")], true));
        demande.CertificateExtensions.Add(X509AuthorityKeyIdentifierExtension.CreateFromCertificate(Certificat, true, false));
        var serie = RandomNumberGenerator.GetBytes(16);
        serie[0] &= 0x7F;
        using var signataire = Certificat.CopyWithPrivateKey(_Cle);
        var fin = maintenant + DureeCertificat;
        return demande.Create(signataire, maintenant.AddMinutes(-5), fin < Certificat.NotAfter ? fin : Certificat.NotAfter.ToUniversalTime(), serie);
    }

    public void Dispose()
    {
        _Cle.Dispose();
        Certificat.Dispose();
    }

    public override string ToString() => $"{nameof(AcInterne)} {{ Empreinte = {Empreinte} }}";
}

/// <summary>Certificate of one end of the /sync link: certificate PEM, key PEM (never logged), fingerprint and end of validity.</summary>
public sealed record CertificatLien(string CertificatPem, string ClePem, string Empreinte, DateTimeOffset Fin)
{
    public override string ToString() => $"{nameof(CertificatLien)} {{ Empreinte = {Empreinte}, Fin = {Fin:O} }}";
}
