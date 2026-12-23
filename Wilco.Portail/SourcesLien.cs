using System.Security.Cryptography.X509Certificates;

namespace Wilco.Portail;

/// <summary>
///     SHA-256 fingerprints accepted for the core: those given in configuration, plus the one of a file (stored by the core's automatic
///     issuance, folder mounted read only) reloaded as soon as it changes: a reissued core certificate is taken without a restart.
/// </summary>
public sealed class SourceEmpreintes(IReadOnlyList<string> fixes, string? fichier)
{
    private readonly Lock _Verrou = new();
    private DateTime _Version;
    private IReadOnlyList<string> _Fichier = [];

    public bool Possible => fixes.Count > 0 || !string.IsNullOrWhiteSpace(fichier);

    public IReadOnlyCollection<string> Courantes()
    {
        if (string.IsNullOrWhiteSpace(fichier))
            return fixes;
        lock (_Verrou)
        {
            try
            {
                if (!File.Exists(fichier))
                {
                    // File removed: its fingerprints are no longer trusted, only those of the configuration remain.
                    _Fichier = [];
                    _Version = default;
                }
                else if (File.GetLastWriteTimeUtc(fichier) is var date && date != _Version)
                {
                    _Fichier = File.ReadAllText(fichier).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                    _Version = date;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // File being written or permissions changed: the last value read is kept.
            }

            return [.. fixes, .. _Fichier];
        }
    }
}

/// <summary>Server certificate of the /sync link reloaded as soon as its file changes (certificate reissued by the core: no restart).</summary>
public sealed class CertificatRechargeable(string certificat, string cle)
{
    private readonly Lock _Verrou = new();
    private DateTime _Version;
    private X509Certificate2? _Courant;

    public X509Certificate2 Courant()
    {
        lock (_Verrou)
        {
            var date = File.GetLastWriteTimeUtc(certificat);
            if (_Courant is null || date != _Version)
            {
                try
                {
                    // Reimported from PKCS#12: SslStream (Linux) requires a private key usable outside the PEM file.
                    using var lu = X509Certificate2.CreateFromPemFile(certificat, cle);
                    _Courant = X509CertificateLoader.LoadPkcs12(lu.Export(X509ContentType.Pkcs12), null);
                    _Version = date;
                }
                // Mismatched key and certificate: ArgumentException. The old one is not disposed: a handshake in
                // progress may still hold it (one object per reissue).
                catch (Exception ex) when (_Courant is not null
                                           && ex is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException or ArgumentException)
                {
                    // Reissue in progress (certificate and key not yet paired): the old one is kept.
                }
            }

            return _Courant!;
        }
    }
}
