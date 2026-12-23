using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Wilco.Api.Tests.Tunnel;

/// <summary>Test certificates of the tunnel, without the real internal CA or enrollment.</summary>
internal static class CertificatsDeTest
{
    public static X509Certificate2 Ac(string nom = "AC Wilco test")
    {
        using var cle = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var demande = new CertificateRequest($"CN={nom}", cle, HashAlgorithmName.SHA256);
        demande.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        demande.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
        return demande.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-60), DateTimeOffset.UtcNow.AddYears(1));
    }

    /// <summary>Certificate signed by <paramref name="ac" />, with the identity URI (and localhost for the core).</summary>
    public static X509Certificate2 Emettre(X509Certificate2 ac, string uri, DateTimeOffset? debut = null, DateTimeOffset? fin = null)
    {
        using var cle = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var demande = new CertificateRequest("CN=" + uri, cle, HashAlgorithmName.SHA256);
        var san = new SubjectAlternativeNameBuilder();
        san.AddUri(new Uri(uri));
        san.AddDnsName("localhost");
        san.AddIpAddress(System.Net.IPAddress.Loopback);
        demande.CertificateExtensions.Add(san.Build());
        demande.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
        demande.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
            [new Oid("1.3.6.1.5.5.7.3.1"), new Oid("1.3.6.1.5.5.7.3.2")], false));
        var serie = RandomNumberGenerator.GetBytes(12);
        using var public_ = demande.Create(ac, debut ?? DateTimeOffset.UtcNow.AddHours(-1), fin ?? DateTimeOffset.UtcNow.AddDays(30), serie);
        // Exportable key then reimported: SslStream (Linux) requires a certificate with its private key usable.
        using var avecCle = public_.CopyWithPrivateKey(cle);
        return X509CertificateLoader.LoadPkcs12(avecCle.Export(X509ContentType.Pkcs12), null);
    }
}
