using System.Text.Json;
using Entities.Services;
using Microsoft.Extensions.Logging;
using Wilco.Contrats;

namespace Wilco.Connecteur.MiseAJour;

/// <summary>
///     Exchange folder with the VM's update tool: the connector puts the request there (<c>demande.json</c>) and its sign
///     of life (<c>vivant.json</c>); the tool, outside the container, writes its last run there (<c>resultat.json</c>). Never a key or a secret.
/// </summary>
public sealed class DossierMiseAJour(string dossier, string? fenetre, ILogger logger)
{
    public const string Demande = "demande.json";
    public const string Vivant = "vivant.json";
    public const string Resultat = "resultat.json";

    private static readonly JsonSerializerOptions _Json = new(JsonSerializerDefaults.Web);

    /// <summary>Exchange folder.</summary>
    public string Chemin { get; } = dossier;

    /// <summary>Puts (or replaces) the request: written alongside then renamed, never half read by the tool; the folder must exist.</summary>
    public void Demander(DemandeMiseAJour demande) => Ecrire(Demande, demande);

    /// <summary>Sign of life of this version, at each opening of the tunnel; never fails.</summary>
    public void SignalerVivant(string version, DateTimeOffset le)
    {
        if (!Directory.Exists(Chemin))
            return;
        try
        {
            Ecrire(Vivant, new SigneVivant(version, le));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning("Mise à jour : signe de vie non écrit dans {Dossier} ({Message})", Chemin, ex.Message);
        }
    }

    /// <summary>State for the core: configured window, pending request, last run of the tool; null if the folder does not exist.</summary>
    public EtatMiseAJour? Etat()
    {
        if (!Directory.Exists(Chemin))
            return null;
        var demande = Lire<DemandeMiseAJour>(Demande);
        var resultat = Lire<ResultatMiseAJour>(Resultat);
        return new EtatMiseAJour(TextRules.NullIfBlank(fenetre), demande?.Version, resultat?.Issue, resultat?.Code,
            resultat?.Version, resultat?.Le);
    }

    /// <summary>JSON file of the folder, read; null if missing or unreadable.</summary>
    public T? Lire<T>(string nom) where T : class
    {
        try
        {
            var chemin = Path.Combine(Chemin, nom);
            return File.Exists(chemin) ? JsonSerializer.Deserialize<T>(File.ReadAllBytes(chemin), _Json) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            logger.LogWarning("Mise à jour : {Fichier} illisible ({Message})", nom, ex.Message);
            return null;
        }
    }

    private void Ecrire<T>(string nom, T valeur)
    {
        // Never created here: the folder only exists where the update tool is installed (Docker stack), otherwise the request is refused.
        var final = Path.Combine(Chemin, nom);
        var temporaire = final + ".tmp";
        File.WriteAllBytes(temporaire, JsonSerializer.SerializeToUtf8Bytes(valeur, _Json));
        File.Move(temporaire, final, overwrite: true);
    }
}
