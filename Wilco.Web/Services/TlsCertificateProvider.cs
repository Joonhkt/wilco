using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Entities.Constants;
using Entities.Services;

namespace Wilco.Services;

/// <summary>
///     HTTPS certificate of the interface. Auto mode: self-signed ECDSA P-256 kept in Tls:Directory (/data/tls, volume), PFX
///     protected by password and permissions 600, recreated only if it expires soon or does not carry the configured names. File mode: provided certificate
///     (PFX, or PEM with its key), reloaded when its file changes (<see cref="TlsFileCertificate" />).
/// </summary>
public sealed class TlsCertificateProvider(string directory, string? password, TimeProvider time)
{
    public const string DefaultDirectory = "/data/tls";
    public const string CertificateFile = "wilco.pfx";
    public const string PasswordFile = "wilco.pfx.pass";

    /// <summary>Certificate provided to the first installation wizard ("file" mode without a path), and its password, in the TLS folder.</summary>
    public const string ProvidedFile = "fourni.pfx";

    public const string ProvidedPasswordFile = "fourni.pfx.pass";

    /// <summary>Certificate of the chosen mode (never called in off mode); Created: self-signed certificate created at this startup.</summary>
    public static (X509Certificate2 Certificate, bool Created) Resolve(TlsMode mode, IConfiguration configuration, TimeProvider time) =>
        mode == TlsMode.File ? (FileSource(configuration).Current, false) : Auto(configuration, time);

    /// <summary>Provided certificate (file mode), reloaded when it changes.</summary>
    public static TlsFileCertificate FileSource(IConfiguration configuration)
    {
        if (configuration["Tls:CertificatePath"] is not { Length: > 0 } path)
            return ProvidedSource(configuration);
        return new TlsFileCertificate(path, configuration["Tls:KeyPath"], configuration["Tls:Password"] is { Length: > 0 } given ? given : null);
    }

    /// <summary>Certificate stored by the wizard (<see cref="ProvidedFile" /> and its password, in the TLS folder); throws if it is missing.</summary>
    public static TlsFileCertificate ProvidedSource(IConfiguration configuration)
    {
        var directory = configuration["Tls:Directory"] is { Length: > 0 } d ? d : DefaultDirectory;
        var path = Path.Combine(directory, ProvidedFile);
        if (!File.Exists(path))
            throw new InvalidOperationException($"HTTPS « file » sans Tls:CertificatePath et sans {ProvidedFile} dans {directory}.");
        var passwordPath = Path.Combine(directory, ProvidedPasswordFile);
        var password = File.Exists(passwordPath) ? File.ReadAllText(passwordPath) : configuration["Tls:Password"];
        return new TlsFileCertificate(path, null, string.IsNullOrEmpty(password) ? null : password);
    }

    private static (X509Certificate2 Certificate, bool Created) Auto(IConfiguration configuration, TimeProvider time)
    {
        var password = configuration["Tls:Password"] is { Length: > 0 } given ? given : null;

        var names = TlsPlan.Names(configuration["Tls:Names"], configuration["Tls:PublicUrl"]);
        var provider = new TlsCertificateProvider(configuration["Tls:Directory"] is { Length: > 0 } d ? d : DefaultDirectory, password, time);
        return provider.GetOrCreate(names);
    }

    /// <summary>Provided certificate: PFX / P12 (optional password), otherwise PEM with its key (Tls:KeyPath, encrypted if there is a password).</summary>
    public static X509Certificate2 LoadFile(string certificatePath, string? keyPath, string? password)
    {
        var extension = Path.GetExtension(certificatePath).ToLowerInvariant();
        if (extension is ".pfx" or ".p12")
            return X509CertificateLoader.LoadPkcs12FromFile(certificatePath, password);
        if (string.IsNullOrEmpty(keyPath))
            throw new InvalidOperationException("Tls:Mode=file avec un certificat PEM : Tls:KeyPath (clé privée PEM) est attendu.");
        using var pem = password is null ? X509Certificate2.CreateFromPemFile(certificatePath, keyPath)
            : X509Certificate2.CreateFromEncryptedPemFile(certificatePath, password, keyPath);
        // Passed through a PKCS#12 again: key usable by Kestrel on all platforms.
        return X509CertificateLoader.LoadPkcs12(pem.Export(X509ContentType.Pkcs12), null);
    }

    /// <summary>"Regenerate": a new self-signed certificate for these names, written to the volume (picked up at startup); auto mode only.</summary>
    public static Func<IReadOnlyList<string>, X509Certificate2> Regenerator(IConfiguration configuration, TimeProvider time)
    {
        var password = configuration["Tls:Password"] is { Length: > 0 } given ? given : null;
        var provider = new TlsCertificateProvider(configuration["Tls:Directory"] is { Length: > 0 } d ? d : DefaultDirectory, password, time);
        return provider.Regenerate;
    }

    /// <summary>New self-signed certificate for these names, written in place of the old one (permissions 600).</summary>
    public X509Certificate2 Regenerate(IReadOnlyList<string> names)
    {
        var pfxPassword = password ?? StoredPassword();
        using var created = Create(names, time.GetUtcNow());
        var bytes = created.Export(X509ContentType.Pkcs12, pfxPassword);
        WritePrivate(Path.Combine(directory, CertificateFile), bytes);
        return X509CertificateLoader.LoadPkcs12(bytes, pfxPassword);
    }

    /// <summary>Self-signed certificate of the volume, reused if it is still good for these names (<see cref="TlsPlan.RenewalNames" />); otherwise
    /// recreated and written (permissions 600).</summary>
    public (X509Certificate2 Certificate, bool Created) GetOrCreate(IReadOnlyList<string> names)
    {
        var path = Path.Combine(directory, CertificateFile);
        var pfxPassword = password ?? StoredPassword();
        if (File.Exists(path))
        {
            try
            {
                var existing = X509CertificateLoader.LoadPkcs12FromFile(path, pfxPassword);
                if (TlsPlan.RenewalNames(existing.NotAfter, NamesOf(existing), names, time.GetUtcNow()) is not { } renewal)
                    return (existing, false);
                names = renewal;
                existing.Dispose();
            }
            catch (CryptographicException)
            {
                // Unreadable file (password changed, damaged file): recreated.
            }
        }

        using var created = Create(names, time.GetUtcNow());
        var bytes = created.Export(X509ContentType.Pkcs12, pfxPassword);
        WritePrivate(path, bytes);
        return (X509CertificateLoader.LoadPkcs12(bytes, pfxPassword), true);
    }

    /// <summary>Self-signed ECDSA P-256 certificate, server only, valid 825 days, DNS names and IP addresses in SAN.</summary>
    public static X509Certificate2 Create(IReadOnlyList<string> names, DateTimeOffset now)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest(new X500DistinguishedName("CN=" + names.FirstOrDefault(n => n != "localhost", "localhost") + ", O=" + Product.Id), key, HashAlgorithmName.SHA256);
        var san = new SubjectAlternativeNameBuilder();
        foreach (var name in names)
        {
            if (IPAddress.TryParse(name, out var ip))
                san.AddIpAddress(ip);
            else
                san.AddDnsName(name);
        }

        request.CertificateExtensions.Add(san.Build());
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], false));
        request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, false));
        return request.CreateSelfSigned(now.AddDays(-1), now.AddDays(TlsPlan.ValidityDays - 1));
    }

    /// <summary>DNS names and IP addresses of the SAN of a certificate.</summary>
    public static IReadOnlyList<string> NamesOf(X509Certificate2 certificate)
    {
        var san = certificate.Extensions.OfType<X509SubjectAlternativeNameExtension>().FirstOrDefault();
        return san is null ? [] : [.. san.EnumerateDnsNames(), .. san.EnumerateIPAddresses().Select(ip => ip.ToString())];
    }

    /// <summary>SHA-256 fingerprint in the browser format, written to the log so that the administrator can compare it.</summary>
    public static string Fingerprint(X509Certificate2 certificate) => TlsPlan.FormatFingerprint(certificate.GetCertHash(HashAlgorithmName.SHA256));

    // PFX password without Tls:Password: drawn at random once, kept next to the certificate (permissions 600).
    private string StoredPassword()
    {
        var path = Path.Combine(directory, PasswordFile);
        if (File.Exists(path) && File.ReadAllText(path).Trim() is { Length: > 0 } stored)
            return stored;
        var generated = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        WritePrivate(path, System.Text.Encoding.ASCII.GetBytes(generated));
        return generated;
    }

    internal static void WritePrivate(string path, byte[] content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + ".tmp";
        var options = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows())
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        using (var stream = new FileStream(temporary, options))
            stream.Write(content);
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(temporary, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        File.Move(temporary, path, overwrite: true);
    }
}
