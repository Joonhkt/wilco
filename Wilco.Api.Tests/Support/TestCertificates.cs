using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Wilco.Api.Tests.Support;

/// <summary>
///     Certificates generated for the tests (CertificateRequest, ECDSA P-256 keys: fast to create): a CA like pve-root-ca.pem,
///     node certificates it signs like pve-ssl.pem.
/// </summary>
internal static class TestCertificates
{
    /// <summary>Root CA (basicConstraints CA:TRUE), with its private key to sign (key kept alive: it signs afterwards).</summary>
    public static X509Certificate2 Authority(string name = "Proxmox Virtual Environment", DateTimeOffset? notAfter = null)
    {
        var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest($"CN={name}, O=PVE Cluster Manager CA", key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
        request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, false));
        return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddYears(-1), notAfter ?? DateTimeOffset.UtcNow.AddYears(10));
    }

    /// <summary>Intermediate CA signed by <paramref name="issuer" />, with its private key.</summary>
    public static X509Certificate2 Intermediate(X509Certificate2 issuer, string name = "PKI interne - émission")
    {
        var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest($"CN={name}", key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, true, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
        request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, false));
        using var certificate = request.Create(issuer, DateTimeOffset.UtcNow.AddDays(-300), DateTimeOffset.UtcNow.AddYears(5), Serial());
        return certificate.CopyWithPrivateKey(key);
    }

    /// <summary>Node certificate (CA:FALSE, serverAuth, DNS name) signed by <paramref name="issuer" />; without private key.</summary>
    public static X509Certificate2 Node(X509Certificate2 issuer, string host = "pve1.example.test", DateTimeOffset? notBefore = null,
        DateTimeOffset? notAfter = null)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest($"CN={host}, OU=PVE Cluster Node, O=Proxmox Virtual Environment", key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], false));
        var san = new SubjectAlternativeNameBuilder();
        san.AddDnsName(host);
        request.CertificateExtensions.Add(san.Build());
        return request.Create(issuer, notBefore ?? DateTimeOffset.UtcNow.AddDays(-1), notAfter ?? DateTimeOffset.UtcNow.AddYears(2), Serial());
    }

    /// <summary>Self-signed certificate without the CA extension (like a pve-ssl.pem pasted by mistake instead of the CA).</summary>
    public static X509Certificate2 SelfSignedLeaf(string host = "pve1.example.test")
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest($"CN={host}", key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
        return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1));
    }

    /// <summary>PEM of the certificate alone (never the key), as <c>cat /etc/pve/pve-root-ca.pem</c> shows it.</summary>
    public static string Pem(params X509Certificate2[] certificates) => string.Join('\n', certificates.Select(c => c.ExportCertificatePem())) + "\n";

    private static byte[] Serial() => RandomNumberGenerator.GetBytes(16);
}
