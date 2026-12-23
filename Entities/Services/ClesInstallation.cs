using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Entities.Services;

/// <summary>What the key preparation did with a file of the "cles" volume.</summary>
public enum StatutCle
{
    /// <summary>Absent: randomly generated then written.</summary>
    Creee,

    /// <summary>Already present: never rewritten.</summary>
    Gardee
}

/// <summary>A file of the "cles" volume and what happened to it. Never a value: only the relative path is displayed.</summary>
public sealed record CleProduite(string Fichier, StatutCle Statut)
{
    public override string ToString() => Statut switch
    {
        StatutCle.Creee => $"{Fichier} : créée",
        _ => $"{Fichier} : gardée"
    };
}

/// <summary>
///     "cles" volume (installation without .env): the "cles" service (API image, <c>cles</c> command, no network) creates the missing
///     secrets once only, then stops. Three subfolders, each mounted only where it is used: <c>base</c> (PostgreSQL
///     password, read by postgres and the API), <c>web</c> (api ↔ web signing key, certificate for the cookie keys, read by the web interface
///     and the API), <c>api</c> (master key of the database encryption, read by the API alone). Folders 0700 and files 0400 for the owner (app).
/// </summary>
/// <remarks>An existing file is never rewritten (written to a temporary file, then linked without overwriting).</remarks>
public static class ClesInstallation
{
    public const string DossierParDefaut = "/cles";

    /// <summary>Setting that moves the folder (dev machine, tests): <c>Wilco__KeysDirectory</c>.</summary>
    public const string ReglageDossier = "Wilco:KeysDirectory";

    public const string SousDossierBase = "base";
    public const string SousDossierWeb = "web";
    public const string SousDossierApi = "api";

    public const string FichierBase = "postgres";
    public const string FichierMaitre = "maitre";
    public const string FichierSignature = "signature";
    public const string FichierCookies = "cookies.pfx";
    public const string FichierCookiesMotDePasse = "cookies.motdepasse";

    private const int OctetsMotDePasse = 32;
    private const int OctetsCleMaitre = 32;
    private const int OctetsSignature = 48;

    private const UnixFileMode ModeDossier = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
    private const UnixFileMode ModeFichier = UnixFileMode.UserRead;

    /// <summary>Password of the database (and of the cookie certificate): 256 bits in hexadecimal, no character to escape.</summary>
    public static string NouveauMotDePasse() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(OctetsMotDePasse));

    /// <summary>AES-256 master key in base64 (format of <c>Encryption:MasterKey</c>).</summary>
    public static string NouvelleCleMaitre() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(OctetsCleMaitre));

    /// <summary>HMAC key shared api ↔ web, 384 bits in base64 (format of <c>Authentication:LocalSigningKey</c>).</summary>
    public static string NouvelleCleSignature() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(OctetsSignature));

    /// <summary>Creates what is missing in <paramref name="dossier" />, keeps every existing file.</summary>
    /// <param name="dossier">Root of the volume (<c>/cles</c> in the container).</param>
    public static IReadOnlyList<CleProduite> Generer(string dossier)
    {
        var produites = new List<CleProduite>();
        foreach (var sousDossier in new[] { SousDossierBase, SousDossierApi, SousDossierWeb })
            CreerDossier(Path.Combine(dossier, sousDossier));

        produites.Add(Ecrire(dossier, SousDossierBase, FichierBase, NouveauMotDePasse));
        produites.Add(Ecrire(dossier, SousDossierApi, FichierMaitre, NouvelleCleMaitre));
        produites.Add(Ecrire(dossier, SousDossierWeb, FichierSignature, NouvelleCleSignature));

        // Cookie certificate: the password first, then the .pfx encrypted with it (an interrupted preparation re-reads the stored password).
        var cheminPfx = Path.Combine(dossier, SousDossierWeb, FichierCookies);
        var cheminMotDePasse = Path.Combine(dossier, SousDossierWeb, FichierCookiesMotDePasse);
        if (File.Exists(cheminPfx))
        {
            produites.Add(new CleProduite($"{SousDossierWeb}/{FichierCookiesMotDePasse}", StatutCle.Gardee));
            produites.Add(new CleProduite($"{SousDossierWeb}/{FichierCookies}", StatutCle.Gardee));
        }
        else
        {
            produites.Add(Ecrire(dossier, SousDossierWeb, FichierCookiesMotDePasse, NouveauMotDePasse));
            EcrireSansEcraser(cheminPfx, NouveauCertificatCookies(File.ReadAllText(cheminMotDePasse)));
            produites.Add(new CleProduite($"{SousDossierWeb}/{FichierCookies}", StatutCle.Creee));
        }

        return produites;
    }

    /// <summary>Self-signed certificate that encrypts the web interface's cookie keys (Data Protection), as a .pfx protected by the password.</summary>
    public static byte[] NouveauCertificatCookies(string motDePasse)
    {
        using var rsa = RSA.Create(3072);
        var demande = new CertificateRequest("CN=cookies", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        demande.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyEncipherment | X509KeyUsageFlags.DataEncipherment, true));
        var maintenant = DateTimeOffset.UtcNow;
        using var certificat = demande.CreateSelfSigned(maintenant.AddDays(-1), maintenant.AddYears(30));
        return certificat.Export(X509ContentType.Pkcs12, motDePasse);
    }

    private static void CreerDossier(string chemin)
    {
        if (OperatingSystem.IsWindows())
            Directory.CreateDirectory(chemin);
        else
        {
            Directory.CreateDirectory(chemin, ModeDossier);
            File.SetUnixFileMode(chemin, ModeDossier);
        }

        // Leftover from an interrupted preparation: never read, deleted.
        foreach (var temporaire in Directory.GetFiles(chemin, ".*.tmp"))
            File.Delete(temporaire);
    }

    private static CleProduite Ecrire(string dossier, string sousDossier, string nom, Func<string> nouvelle)
    {
        var chemin = Path.Combine(dossier, sousDossier, nom);
        var relatif = $"{sousDossier}/{nom}";
        if (File.Exists(chemin))
            return new CleProduite(relatif, StatutCle.Gardee);

        EcrireSansEcraser(chemin, System.Text.Encoding.UTF8.GetBytes(nouvelle()));
        return new CleProduite(relatif, StatutCle.Creee);
    }

    /// <summary>Temporary 0600 file written and synced, changed to 0400, then moved without overwriting: never a half-written file.</summary>
    internal static void EcrireSansEcraser(string chemin, byte[] contenu)
    {
        var temporaire = Path.Combine(Path.GetDirectoryName(chemin)!, $".{Path.GetFileName(chemin)}.{Guid.NewGuid():N}.tmp");
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
        if (!OperatingSystem.IsWindows())
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        try
        {
            using (var flux = new FileStream(temporaire, options))
            {
                flux.Write(contenu);
                flux.Flush(true);
            }

            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(temporaire, ModeFichier);
            File.Move(temporaire, chemin, false);
        }
        finally
        {
            if (File.Exists(temporaire))
                File.Delete(temporaire);
        }
    }
}
