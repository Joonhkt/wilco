using System.Data.Common;

namespace Entities.Services;

/// <summary>
///     Reading of the "cles" volume when the API and the web interface start. The volume comes first; the old environment variable remains
///     a fallback as long as it exists: file absent, the variable is used; variable empty, the file is used; both
///     present and different: stop, without quoting either value (never a silent choice between two secrets).
/// </summary>
public static class ClesLecture
{
    public const string CleMaitre = "Encryption:MasterKey";
    public const string Signature = "Authentication:LocalSigningKey";
    public const string ChaineBase = "ConnectionStrings:Wilco";
    public const string CertificatCookies = "DataProtection:CertificatePfx";
    public const string MotDePasseCookies = "DataProtection:CertificatePassword";

    /// <summary>
    ///     Values to put in the API configuration (whole volume mounted on <paramref name="dossier" />): master key, signing key,
    ///     connection string with the database password. Empty if the volume is not mounted.
    /// </summary>
    public static IReadOnlyDictionary<string, string?> PourApi(string dossier, Func<string, string?> configuration)
    {
        var valeurs = new Dictionary<string, string?>(StringComparer.Ordinal);
        if (!Directory.Exists(dossier))
            return valeurs;

        Poser(valeurs, CleMaitre, configuration(CleMaitre),
            Lire(Path.Combine(dossier, ClesInstallation.SousDossierApi, ClesInstallation.FichierMaitre)), "api/maitre");
        Poser(valeurs, Signature, configuration(Signature),
            Lire(Path.Combine(dossier, ClesInstallation.SousDossierWeb, ClesInstallation.FichierSignature)), "web/signature");

        if (Lire(Path.Combine(dossier, ClesInstallation.SousDossierBase, ClesInstallation.FichierBase)) is { } motDePasse
            && configuration(ChaineBase) is { Length: > 0 } chaine)
        {
            var constructeur = new DbConnectionStringBuilder { ConnectionString = chaine };
            var actuel = constructeur.TryGetValue("Password", out var valeur) ? valeur as string : null;
            if (Choisir(actuel, motDePasse, "base/postgres") is { } retenu)
            {
                constructeur["Password"] = retenu;
                valeurs[ChaineBase] = constructeur.ConnectionString;
            }
        }

        return valeurs;
    }

    /// <summary>
    ///     Values to put in the web interface configuration (only the <c>web</c> subfolder is mounted there, on
    ///     <paramref name="dossierWeb" />): signing key, certificate for the cookie keys and its password.
    /// </summary>
    public static IReadOnlyDictionary<string, string?> PourWeb(string dossierWeb, Func<string, string?> configuration)
    {
        var valeurs = new Dictionary<string, string?>(StringComparer.Ordinal);
        if (!Directory.Exists(dossierWeb))
            return valeurs;

        Poser(valeurs, Signature, configuration(Signature), Lire(Path.Combine(dossierWeb, ClesInstallation.FichierSignature)), "web/signature");

        var cheminPfx = Path.Combine(dossierWeb, ClesInstallation.FichierCookies);
        if (File.Exists(cheminPfx))
        {
            var pfx = Convert.ToBase64String(File.ReadAllBytes(cheminPfx));
            if (Choisir(configuration(CertificatCookies), pfx, "web/cookies.pfx") is { } retenu)
            {
                valeurs[CertificatCookies] = retenu;
                valeurs[MotDePasseCookies] = Lire(Path.Combine(dossierWeb, ClesInstallation.FichierCookiesMotDePasse)) ?? "";
            }
        }

        return valeurs;
    }

    /// <summary>Content of a file of the volume (without the line ending), null if it is absent.</summary>
    public static string? Lire(string chemin) => File.Exists(chemin) ? File.ReadAllText(chemin).TrimEnd('\r', '\n') : null;

    private static void Poser(Dictionary<string, string?> valeurs, string cle, string? environnement, string? fichier, string nom)
    {
        if (Choisir(environnement, fichier, nom) is { } retenu && fichier is not null)
            valeurs[cle] = retenu;
    }

    /// <summary>The file if it exists; the variable alone if the file is missing; stop if the two differ.</summary>
    private static string? Choisir(string? environnement, string? fichier, string nom)
    {
        if (fichier is null)
            return null;
        if (string.IsNullOrWhiteSpace(environnement) || Egales(environnement, fichier))
            return fichier;
        throw new InvalidOperationException(
            $"Volume cles : {nom} diffère de la variable d'environnement qui le précédait. Retirer l'ancienne variable du .env si le volume est le bon, " +
            "sinon restaurer le volume cles depuis sa sauvegarde. Rien n'est choisi d'office.");
    }

    private static bool Egales(string a, string b)
    {
        a = a.Trim();
        b = b.Trim();
        if (string.Equals(a, b, StringComparison.Ordinal))
            return true;
        try
        {
            return Convert.FromBase64String(a).AsSpan().SequenceEqual(Convert.FromBase64String(b));
        }
        catch (FormatException)
        {
            return false;
        }
    }
}
