using System.Security.Cryptography.X509Certificates;
using Entities.Settings;
using Wilco.Api.Services;
using Wilco.Api.Tunnel;
using Wilco.Connecteur.Tunnel;

namespace Wilco.Api.Portail;

/// <summary>
///     Folders of the /sync link certificates (<c>Portail:Pki</c> section): the core's one (core key, which the portal never sees) and
///     the portal's one (mounted read-only in its container). Empty: nothing is issued (certificates given by hand).
/// </summary>
public sealed record OptionsPkiPortail(string? DossierCoeur, string? DossierPortail, IReadOnlyList<string> Noms)
{
    public const string FichierEmpreintePortail = "portail.empreinte";
    public const string FichierEmpreinteCoeur = "coeur.empreinte";

    public bool Active => !string.IsNullOrWhiteSpace(DossierCoeur) && !string.IsNullOrWhiteSpace(DossierPortail);

    public static OptionsPkiPortail Lire(IConfiguration configuration)
    {
        var section = configuration.GetSection("Portail:Pki");
        var noms = (section["Noms"] ?? "portail,localhost").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return new OptionsPkiPortail(section["DossierCoeur"], section["DossierPortail"], noms);
    }
}

/// <summary>
///     Automatic issuance of the /sync link certificates (all-in-one installation): at first startup, the core's internal CA issues
///     the core's client certificate and the portal's server certificate, stored in two separate folders (volumes); each side finds there
///     the other's fingerprint to pin. Reissued as soon as less than a third of their duration remains; nothing is written if nothing changes.
/// </summary>
public static class PkiLienPortail
{
    /// <summary>Prepares the files; true if certificates have been (re)issued.</summary>
    public static bool Preparer(AcInterne ac, OptionsPkiPortail options, TimeSpan duree, DateTimeOffset maintenant)
    {
        if (!options.Active)
            return false;
        Directory.CreateDirectory(options.DossierCoeur!);
        Directory.CreateDirectory(options.DossierPortail!);
        var coeur = Lire(Path.Combine(options.DossierCoeur!, "coeur.crt"), maintenant, duree);
        var portail = Lire(Path.Combine(options.DossierPortail!, "portail.crt"), maintenant, duree);
        var emis = false;
        if (coeur is null || !Valide(coeur, ac, maintenant))
        {
            var c = ac.EmettreLien(true, [], maintenant, duree);
            Ecrire(Path.Combine(options.DossierCoeur!, "coeur.key"), c.ClePem, secret: true);
            Ecrire(Path.Combine(options.DossierCoeur!, "coeur.crt"), c.CertificatPem, secret: false);
            Ecrire(Path.Combine(options.DossierPortail!, OptionsPkiPortail.FichierEmpreinteCoeur), c.Empreinte, secret: false);
            emis = true;
        }

        if (portail is null || !Valide(portail, ac, maintenant))
        {
            var p = ac.EmettreLien(false, options.Noms, maintenant, duree);
            Ecrire(Path.Combine(options.DossierPortail!, "portail.key"), p.ClePem, secret: true);
            Ecrire(Path.Combine(options.DossierPortail!, "portail.crt"), p.CertificatPem, secret: false);
            Ecrire(Path.Combine(options.DossierCoeur!, OptionsPkiPortail.FichierEmpreintePortail), p.Empreinte, secret: false);
            emis = true;
        }

        // Fingerprints always consistent with the certificates in place (half-restored folder, erased fingerprint).
        EcrireSiDifferent(Path.Combine(options.DossierPortail!, OptionsPkiPortail.FichierEmpreinteCoeur),
            Liaison.Empreinte(X509CertificateLoader.LoadCertificateFromFile(Path.Combine(options.DossierCoeur!, "coeur.crt"))));
        EcrireSiDifferent(Path.Combine(options.DossierCoeur!, OptionsPkiPortail.FichierEmpreintePortail),
            Liaison.Empreinte(X509CertificateLoader.LoadCertificateFromFile(Path.Combine(options.DossierPortail!, "portail.crt"))));
        return emis;
    }

    /// <summary>Certificate read if it is complete and has more than a third of <paramref name="duree" /> left, otherwise null.</summary>
    private static X509Certificate2? Lire(string chemin, DateTimeOffset maintenant, TimeSpan duree)
    {
        try
        {
            if (!File.Exists(chemin) || !File.Exists(Path.ChangeExtension(chemin, ".key")))
                return null;
            var certificat = X509CertificateLoader.LoadCertificateFromFile(chemin);
            return certificat.NotAfter.ToUniversalTime() - maintenant > duree / 3 && certificat.NotBefore.ToUniversalTime() <= maintenant ? certificat : null;
        }
        catch (Exception ex) when (ex is System.Security.Cryptography.CryptographicException or IOException)
        {
            return null;
        }
    }

    private static bool Valide(X509Certificate2 certificat, AcInterne ac, DateTimeOffset maintenant) => CertificatsTunnel.Valider(certificat, ac.Certificat, maintenant);

    private static void EcrireSiDifferent(string chemin, string contenu)
    {
        if (!File.Exists(chemin) || File.ReadAllText(chemin).Trim() != contenu)
            Ecrire(chemin, contenu, secret: false);
    }

    internal static void Ecrire(string chemin, string contenu, bool secret)
    {
        var temporaire = chemin + ".tmp";
        // A .tmp left there (or a link put in its place) is never reused: the file is created anew, with its final mode right from creation.
        File.Delete(temporaire);
        var mode = secret ? UnixFileMode.UserRead | UnixFileMode.UserWrite : UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead;
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows())
            options.UnixCreateMode = mode;
        using (var flux = new FileStream(temporaire, options))
        using (var ecrivain = new StreamWriter(flux))
            ecrivain.Write(contenu);
        // Key readable by its owner only (the portal runs under the same "app" user as the core); the process mask can
        // only remove rights at creation, never add any.
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(temporaire, mode);
        File.Move(temporaire, chemin, overwrite: true);
    }
}

/// <summary>
///     Keeps the /sync link certificates up to date: a first pass in <c>StartAsync</c> (services start one after the other:
///     the link, registered after it, finds the files ready) then a check every 6 h. Inactive without folders
///     (<see cref="OptionsPkiPortail.Active" />).
/// </summary>
internal sealed class ServicePkiLienPortail(OptionsPkiPortail options, AcInterne ac, ISettingsService reglages, TimeProvider horloge,
    ILogger<ServicePkiLienPortail> journal) : IHostedService, IDisposable
{
    private ITimer? _Minuterie;

    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (!options.Active)
            return Task.CompletedTask;
        Passer();
        _Minuterie = horloge.CreateTimer(_ => Passer(), null, TimeSpan.FromHours(6), TimeSpan.FromHours(6));
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        _Minuterie?.Dispose();
        return Task.CompletedTask;
    }

    public void Dispose() => _Minuterie?.Dispose();

    private void Passer()
    {
        try
        {
            if (PkiLienPortail.Preparer(ac, options, TimeSpan.FromDays(reglages.GetInteger(PortailSettings.LinkCertificateDays)), horloge.GetUtcNow()))
                journal.LogInformation("Portail : certificats du lien /sync émis par l'AC interne");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException)
        {
            journal.LogError("Portail : certificats du lien /sync non émis ({Message})", ex.Message);
        }
    }
}
