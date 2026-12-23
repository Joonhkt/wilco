using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.Extensions.Logging;

namespace Wilco.Connecteur.Host;

/// <summary>
///     TLS pair of the connector: /etc/wilco-connecteur stays read-only for the service (compose <c>:ro</c>, unit
///     <c>ReadOnlyPaths</c>); a renewed certificate is therefore written to the state folder (<c>/var/lib/wilco-connecteur/tls</c>,
///     writable). At startup, the pair of this folder is read first, that of the configuration serves as fallback: an installation enrolled
///     before has nothing to do (no <c>tls</c> folder, pair of /etc read as before).
/// </summary>
internal static class PaireTls
{
    /// <summary>Subfolder of the renewed pairs, in the state folder (<see cref="OptionsHote.Coffre" />).</summary>
    public const string SousDossier = "tls";

    public static string Dossier(OptionsHote options) => Path.Combine(options.Coffre, SousDossier);

    /// <summary>
    ///     Pair read at startup: that of the state folder if it is complete, matches and is not older than that of the
    ///     configuration (a new enrollment, written to /etc, wins over an earlier renewal); otherwise that of the configuration.
    ///     A renewal cut between the certificate and its key is completed first (<see cref="FichiersConnecteur.ReprendrePaire" />).
    /// </summary>
    public static (string Certificat, string Cle, bool Renouvelee) Choisir(string certificatConfiguration, string cleConfiguration, string dossierTls,
        ILogger logger)
    {
        if (!Directory.Exists(dossierTls))
            return (certificatConfiguration, cleConfiguration, false);
        var fichiers = new FichiersConnecteur(dossierTls);
        try
        {
            if (fichiers.ReprendrePaire(FichiersConnecteur.Cle, FichiersConnecteur.Certificat))
                logger.LogInformation("Renouvellement du certificat interrompu : terminé au démarrage");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning("Dossier {Dossier} : renouvellement interrompu non repris ({Erreur})", dossierTls, ex.Message);
        }

        var certificat = fichiers.Chemin(FichiersConnecteur.Certificat);
        var cle = fichiers.Chemin(FichiersConnecteur.Cle);
        if (!FichiersConnecteur.VontEnsemble(cle, certificat))
            return (certificatConfiguration, cleConfiguration, false);
        if (Debut(certificatConfiguration) is { } enrole && Debut(certificat) is { } renouvele && renouvele < enrole)
        {
            logger.LogInformation("Certificat de {Dossier} plus ancien que celui de l'enrôlement : celui de l'enrôlement est lu", dossierTls);
            return (certificatConfiguration, cleConfiguration, false);
        }

        return (certificat, cle, true);
    }

    /// <summary>
    ///     Writes the renewed pair to the state folder (created in 0700). Never an exception: a non-writable folder is clearly logged
    ///     and returns false; the caller then keeps the old pair (still admitted by the core) and asks for the renewal again
    ///     later.
    /// </summary>
    public static bool Ecrire(string dossierTls, string clePem, string certificatPem, ILogger logger)
    {
        try
        {
            if (OperatingSystem.IsWindows())
                Directory.CreateDirectory(dossierTls);
            else
                Directory.CreateDirectory(dossierTls, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            new FichiersConnecteur(dossierTls).EcrirePaire(FichiersConnecteur.Cle, FichiersConnecteur.Certificat, clePem, certificatPem);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogError("Certificat renouvelé NON écrit dans {Dossier} ({Erreur}) : ancien certificat gardé ; donner l'écriture "
                            + "sur ce dossier au service", dossierTls, ex.Message);
            return false;
        }
    }

    private static DateTime? Debut(string chemin)
    {
        try
        {
            using var certificat = X509Certificate2.CreateFromPem(File.ReadAllText(chemin));
            return certificat.NotBefore.ToUniversalTime();
        }
        catch (Exception ex) when (ex is CryptographicException or ArgumentException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
