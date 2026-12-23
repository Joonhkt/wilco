using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Entities.Resources;

namespace Entities.Services;

/// <summary>HTTPS certificate read at the "Address" step: stored as a PFX protected by a randomly drawn password, or the reason for the refusal.</summary>
public sealed record InstallationCertificateReading(byte[]? Pfx, string? Password, string? Subject, DateTimeOffset? NotAfter, string? Error)
{
    public bool Ok => Error is null;
}

/// <summary>
///     Pure core of the certificate supplied to the setup wizard (first installation): a .pfx, or a .pem with its key (in the same file or
///     apart). Refuses a file that is too big, unreadable, without a private key or expired; otherwise returns it as a PFX, whatever the format
///     received, so that the interface only has one format to read back.
/// </summary>
public static class InstallationCertificate
{
    /// <summary>Maximum size of each file sent.</summary>
    public const int MaxBytes = 64 * 1024;

    public static InstallationCertificateReading Read(byte[]? certificate, byte[]? key, string? password, DateTimeOffset now)
    {
        if (certificate is not { Length: > 0 })
            return Refused(Messages.FirstLaunch_CertificateRequired);
        if (certificate.Length > MaxBytes || key?.Length > MaxBytes)
            return Refused(Messages.FirstLaunch_CertificateTooBig);
        var secret = string.IsNullOrEmpty(password) ? null : password;
        try
        {
            using var loaded = Load(certificate, key, secret);
            if (!loaded.HasPrivateKey)
                return Refused(Messages.FirstLaunch_CertificateNoKey);
            if (loaded.NotAfter.ToUniversalTime() <= now)
                return Refused(Messages.FirstLaunch_CertificateExpired);
            var random = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
            return new InstallationCertificateReading(loaded.Export(X509ContentType.Pkcs12, random), random, loaded.Subject,
                new DateTimeOffset(loaded.NotAfter.ToUniversalTime()), null);
        }
        catch (Exception ex) when (ex is CryptographicException or ArgumentException or FormatException)
        {
            return Refused(Messages.FirstLaunch_CertificateUnreadable);
        }
    }

    private static X509Certificate2 Load(byte[] certificate, byte[]? key, string? password)
    {
        if (!IsPem(certificate))
            return X509CertificateLoader.LoadPkcs12(certificate, password, X509KeyStorageFlags.Exportable);
        var text = Encoding.UTF8.GetString(certificate);
        var keyText = key is { Length: > 0 } ? Encoding.UTF8.GetString(key) : text;
        using var pem = password is null ? X509Certificate2.CreateFromPem(text, keyText) : X509Certificate2.CreateFromEncryptedPem(text, keyText, password);
        // Export to PFX then read back: the key of a PEM is not always exportable as is.
        return X509CertificateLoader.LoadPkcs12(pem.Export(X509ContentType.Pkcs12, "x"), "x", X509KeyStorageFlags.Exportable);
    }

    private static bool IsPem(byte[] data) => Encoding.ASCII.GetString(data, 0, Math.Min(data.Length, 4096)).Contains("-----BEGIN", StringComparison.Ordinal);

    private static InstallationCertificateReading Refused(string error) => new(null, null, null, null, error);
}
