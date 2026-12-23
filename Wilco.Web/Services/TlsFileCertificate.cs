using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Wilco.Services;

/// <summary>
///     Provided certificate (Tls:Mode=file), reloaded without restart when its file or key changes (renewal): at each
///     TLS handshake, the date and size of the files are compared with those of the last load. An unreadable file (write
///     in progress, wrong password) keeps the previous certificate and will be tried again at the next handshake.
/// </summary>
public sealed class TlsFileCertificate(string certificatePath, string? keyPath, string? password)
{
    private readonly Lock _Lock = new();

    /// <summary>Reload log (set once the application is built).</summary>
    public ILogger? Logger { get; set; }

    private X509Certificate2? _Current;
    private (DateTime, long, DateTime, long) _Stamp;

    /// <summary>The certificate in service; reloaded if the files have changed. The first load throws the error (startup refused).</summary>
    public X509Certificate2 Current
    {
        get
        {
            var stamp = Stamp();
            lock (_Lock)
            {
                if (_Current is not null && stamp == _Stamp)
                    return _Current;
                try
                {
                    var loaded = TlsCertificateProvider.LoadFile(certificatePath, keyPath, password);
                    if (_Current is not null)
                        Logger?.LogInformation("HTTPS (file) : certificat rechargé, {Subject}, valable jusqu'au {NotAfter:yyyy-MM-dd}, empreinte SHA-256 {Fingerprint}",
                            loaded.Subject, loaded.NotAfter, TlsCertificateProvider.Fingerprint(loaded));
                    (_Current, _Stamp) = (loaded, stamp);
                }
                catch (Exception ex) when (_Current is not null && ex is CryptographicException or IOException or UnauthorizedAccessException)
                {
                    Logger?.LogWarning("HTTPS (file) : nouveau certificat illisible, le précédent reste en service : {Error}", ex.Message);
                }

                return _Current;
            }
        }
    }

    private (DateTime, long, DateTime, long) Stamp()
    {
        static (DateTime, long) Of(string? path)
        {
            if (string.IsNullOrEmpty(path))
                return default;
            var info = new FileInfo(path);
            return info.Exists ? (info.LastWriteTimeUtc, info.Length) : default;
        }

        var (certificateTime, certificateLength) = Of(certificatePath);
        var (keyTime, keyLength) = Of(keyPath);
        return (certificateTime, certificateLength, keyTime, keyLength);
    }
}
