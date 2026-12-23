using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Entities.Services;

namespace Wilco.Services;

/// <summary>
///     HTTPS certificate served by the interface: that of the mode (self-signed from the volume, or provided file), replaced by a certificate
///     imported from Administration › Certificates (auto mode only). The imported one is kept in the volume (imported.pfx, permissions 600) and
///     picked up at startup; Kestrel reads <see cref="Current" /> at each connection: the HTTPS binding changes without restarting.
/// </summary>
public sealed class WilcoCertificateStore
{
    public const string ImportedFile = "imported.pfx";
    public const string ImportedPasswordFile = "imported.pfx.pass";

    private readonly Func<X509Certificate2?> _Fallback;
    private readonly string _Directory;
    private readonly Func<IReadOnlyList<string>, X509Certificate2>? _Regenerate;
    // Read by the Kestrel threads at each connection, written by the configuration: volatile, the new value is visible right away.
    private volatile X509Certificate2? _Imported;
    private volatile X509Certificate2? _SelfSigned;
    private volatile Func<X509Certificate2?>? _Provided;

    public WilcoCertificateStore(TlsMode mode, Func<X509Certificate2?> fallback, string directory, string? publicUrl,
        Func<IReadOnlyList<string>, X509Certificate2>? regenerate = null)
    {
        (Mode, _Fallback, _Directory, PublicUrl, _Regenerate) = (mode, fallback, directory, publicUrl, regenerate);
        if (mode == TlsMode.Auto)
            _Imported = LoadImported();
    }

    /// <summary>Raised when the served certificate changes (import, "Regenerate"): the interface sends it to the API (<see cref="WebCertificateReporter" />).</summary>
    public event Action? Changed;

    public TlsMode Mode { get; private set; }
    /// <summary>Application address (configuration read from the API, reloaded live).</summary>
    public string? PublicUrl { get; set; }

    /// <summary>Served certificate; null: HTTPS outside wilco (proxy in front, development).</summary>
    public X509Certificate2? Current => _Provided?.Invoke() ?? _Imported ?? _SelfSigned ?? _Fallback();

    /// <summary>An imported certificate is served (otherwise: self-signed or provided file).</summary>
    public bool Imported => _Imported is not null;

    /// <summary>Import is only possible in auto mode (in file mode, the certificate comes from TLS_CERTIFICATE).</summary>
    public bool CanImport => Mode == TlsMode.Auto;

    /// <summary>The served self-signed certificate can be regenerated (auto mode, no imported certificate).</summary>
    public bool CanRegenerate => Mode == TlsMode.Auto && !Imported && _Regenerate is not null;

    /// <summary>
    ///     Mode changed live (setting "HTTPS of the interface"): <paramref name="provided" /> not null serves the certificate provided at installation
    ///     (file mode), null goes back to auto mode (imported certificate or self-signed one from the volume). <see cref="Changed" /> raised if the
    ///     mode changes.
    /// </summary>
    public void Follow(TlsMode mode, Func<X509Certificate2?>? provided)
    {
        var file = mode == TlsMode.File && provided is not null;
        if (file == (Mode == TlsMode.File) && (!file || ReferenceEquals(_Provided, provided)))
            return;
        _Provided = file ? provided : null;
        Mode = file ? TlsMode.File : TlsMode.Auto;
        _Imported = file ? null : LoadImported();
        Changed?.Invoke();
    }

    /// <summary>"Regenerate" (9486): new self-signed certificate for the same names, served right away (Kestrel reads <see cref="Current" />); null if impossible.</summary>
    public X509Certificate2? Regenerate()
    {
        if (!CanRegenerate || Current is not { } current)
            return null;
        _SelfSigned = _Regenerate!(TlsCertificateProvider.NamesOf(current));
        Changed?.Invoke();
        return _SelfSigned;
    }

    /// <summary>
    ///     Wanted names changed (Settings › Security, application address): new self-signed certificate for these names, served right away, if the served one
    ///     does not carry them (or expires soon); "localhost" alone (default names) keeps the existing one. Nothing with an imported or provided certificate. True if a certificate was created.
    /// </summary>
    public bool EnsureNames(IReadOnlyList<string> names, DateTimeOffset now)
    {
        if (!CanRegenerate || Current is not { } current
            || TlsPlan.RenewalNames(current.NotAfter, TlsCertificateProvider.NamesOf(current), names, now) is not { } renewal)
            return false;
        _SelfSigned = _Regenerate!(renewal);
        Changed?.Invoke();
        return true;
    }

    /// <summary>Checks then sets the certificate (PFX or PEM and key); if refused, the current one stays in place.</summary>
    public CertificateCheck Import(byte[]? pfx, string? password, string? pem, string? key, DateTimeOffset now)
    {
        if (!CanImport)
            return new CertificateCheck(null, 0, null, null, null, CertificateRules.ErrorUnreadable);
        var check = pfx is not null ? CertificateRules.CheckPfx(pfx, password, now) : CertificateRules.CheckPem(pem, key, now);
        if (!check.Valid)
            return check;
        X509Certificate2Collection all = pfx is not null
            ? X509CertificateLoader.LoadPkcs12Collection(pfx, password, X509KeyStorageFlags.Exportable)
            : Pem(pem!, key!);
        var stored = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var bytes = all.Export(X509ContentType.Pkcs12, stored)!;
        TlsCertificateProvider.WritePrivate(Path.Combine(_Directory, ImportedPasswordFile), System.Text.Encoding.ASCII.GetBytes(stored));
        TlsCertificateProvider.WritePrivate(Path.Combine(_Directory, ImportedFile), bytes);
        _Imported = Leaf(X509CertificateLoader.LoadPkcs12Collection(bytes, stored));
        Changed?.Invoke();
        return check;
    }

    private static X509Certificate2Collection Pem(string pem, string key)
    {
        var all = new X509Certificate2Collection();
        all.ImportFromPem(pem);
        using var withKey = X509Certificate2.CreateFromPem(pem, key);
        all[0] = X509CertificateLoader.LoadPkcs12(withKey.Export(X509ContentType.Pkcs12), null, X509KeyStorageFlags.Exportable);
        return all;
    }

    private static X509Certificate2? Leaf(X509Certificate2Collection all) => all.FirstOrDefault(c => c.HasPrivateKey);

    private X509Certificate2? LoadImported()
    {
        var (path, passwordPath) = (Path.Combine(_Directory, ImportedFile), Path.Combine(_Directory, ImportedPasswordFile));
        if (!File.Exists(path) || !File.Exists(passwordPath))
            return null;
        try
        {
            return Leaf(X509CertificateLoader.LoadPkcs12CollectionFromFile(path, File.ReadAllText(passwordPath).Trim()));
        }
        catch (CryptographicException)
        {
            // Damaged file: the mode's certificate takes over again.
            return null;
        }
    }
}
