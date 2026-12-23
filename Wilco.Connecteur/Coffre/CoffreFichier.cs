using Microsoft.Extensions.Logging;

namespace Wilco.Connecteur.Coffre;

/// <summary>Vault of the zone secrets: the only place where the connector keeps tokens and keys, never the core database.</summary>
public interface ICoffreSecrets
{
    /// <summary>Value of the secret, or <c>null</c> if it is not in the vault.</summary>
    string? Lire(CleSecret cle);

    /// <summary>Stores (or replaces) the secret; written to disk before returning.</summary>
    void Ecrire(CleSecret cle, string valeur);

    /// <summary>Removes the secret; false if it was not there.</summary>
    bool Effacer(CleSecret cle);
}

/// <summary>
///     File vault: <c>coffre.bin</c> encrypted with AES-256-GCM (<see cref="CoffreFormat" />) by the local key <c>coffre.cle</c>
///     (32 random bytes, created on first use, permissions 0400), both in the connector folder (all-in-one: its volume,
///     mounted in the API container). A missing key in front of an existing vault stops everything (never a new key that would make the vault
///     unreadable). Atomic write (temporary 0600 file then rename).
/// </summary>
public sealed class CoffreFichier : ICoffreSecrets
{
    public const string NomFichier = "coffre.bin";
    public const string NomCle = "coffre.cle";

    private readonly string _Fichier;
    private readonly string _CheminCle;
    private readonly ILogger _Logger;
    private readonly Lock _Verrou = new();
    // Never modified in place: a write stores a new dictionary after the file rename (lock-free reading).
    private volatile Dictionary<string, string>? _Secrets;
    private byte[]? _Cle;

    public CoffreFichier(string dossier, ILogger logger)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dossier);
        Dossier = Path.GetFullPath(dossier);
        _Fichier = Path.Combine(Dossier, NomFichier);
        _CheminCle = Path.Combine(Dossier, NomCle);
        _Logger = logger;
    }

    /// <summary>Vault folder (file and key).</summary>
    public string Dossier { get; }

    /// <remarks>
    ///     Vault already loaded: read without the lock, otherwise every secret read waited for the rewrite in progress (fsync on a slow
    ///     disk); it sees the vault from before or after the write, never a mix.
    /// </remarks>
    public string? Lire(CleSecret cle)
    {
        if (_Secrets is { } charges)
            return charges.GetValueOrDefault(cle.Texte);
        lock (_Verrou)
            return Charger().GetValueOrDefault(cle.Texte);
    }

    public void Ecrire(CleSecret cle, string valeur)
    {
        ArgumentException.ThrowIfNullOrEmpty(valeur);
        lock (_Verrou)
        {
            var secrets = Charger();
            if (secrets.TryGetValue(cle.Texte, out var actuel) && actuel == valeur)
                return;
            var suivant = new Dictionary<string, string>(secrets, StringComparer.Ordinal) { [cle.Texte] = valeur };
            Enregistrer(suivant);
            _Secrets = suivant;
            _Logger.LogInformation("Coffre : secret {Cle} rangé", cle);
        }
    }

    public bool Effacer(CleSecret cle)
    {
        lock (_Verrou)
        {
            var secrets = Charger();
            if (!secrets.ContainsKey(cle.Texte))
                return false;
            var suivant = new Dictionary<string, string>(secrets, StringComparer.Ordinal);
            suivant.Remove(cle.Texte);
            Enregistrer(suivant);
            _Secrets = suivant;
            _Logger.LogInformation("Coffre : secret {Cle} retiré", cle);
            return true;
        }
    }

    /// <summary>Never the value of a secret: the folder and the number of secrets only.</summary>
    public override string ToString() => $"{nameof(CoffreFichier)} {{ Dossier = {Dossier}, Secrets = {_Secrets?.Count.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "?"} }}";

    private Dictionary<string, string> Charger()
    {
        if (_Secrets is not null)
            return _Secrets;
        var cle = Cle(creer: !File.Exists(_Fichier));
        _Secrets = File.Exists(_Fichier)
            ? new Dictionary<string, string>(CoffreFormat.Dechiffrer(File.ReadAllBytes(_Fichier), cle), StringComparer.Ordinal)
            : new Dictionary<string, string>(StringComparer.Ordinal);
        return _Secrets;
    }

    private byte[] Cle(bool creer)
    {
        if (_Cle is not null)
            return _Cle;
        if (File.Exists(_CheminCle))
        {
            _Cle = File.ReadAllBytes(_CheminCle);
            if (_Cle.Length != CoffreFormat.TailleCle)
                throw new InvalidOperationException($"Clé du coffre {_CheminCle} de {_Cle.Length} octets (attendu : {CoffreFormat.TailleCle}).");
            return _Cle;
        }

        if (!creer)
            throw new InvalidOperationException($"Clé du coffre absente ({_CheminCle}) alors que le coffre {_Fichier} existe : restaurer la clé.");
        if (OperatingSystem.IsWindows())
            Directory.CreateDirectory(Dossier);
        else
            Directory.CreateDirectory(Dossier, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var cle = System.Security.Cryptography.RandomNumberGenerator.GetBytes(CoffreFormat.TailleCle);
        EcrireFichier(_CheminCle, cle);
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(_CheminCle, UnixFileMode.UserRead);
        _Logger.LogWarning("Coffre : clé neuve créée dans {Dossier} (à sauvegarder avec le volume du connecteur)", Dossier);
        _Cle = cle;
        return cle;
    }

    private void Enregistrer(Dictionary<string, string> secrets)
    {
        var cle = Cle(creer: !File.Exists(_Fichier));
        var temporaire = _Fichier + ".tmp";
        File.Delete(temporaire);
        EcrireFichier(temporaire, CoffreFormat.Chiffrer(secrets, cle));
        File.Move(temporaire, _Fichier, overwrite: true);
    }

    private static void EcrireFichier(string chemin, byte[] contenu)
    {
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Options = FileOptions.WriteThrough };
        if (!OperatingSystem.IsWindows())
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        using var flux = new FileStream(chemin, options);
        flux.Write(contenu);
        flux.Flush(flushToDisk: true);
    }
}
