using Entities.Services;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Services;

namespace Wilco.Api.Data;

/// <summary>
///     Guard of the master key (installation without .env): its fingerprint is stored in the database at the first startup; afterwards, a different
///     or missing key stops the API with a clear message. The API never creates a new key in front of an existing database (same rule as coffre.cle).
/// </summary>
internal static class CleMaitreGarde
{
    /// <summary>System marker (not part of the configuration export): "v1:…" fingerprint, never the key.</summary>
    public const string Repere = SettingsService.SystemPrefix + "cle-maitre.empreinte";

    public static async Task VerifierAsync(WilcoDbContext db, string? cleBase64, ILogger logger, CancellationToken ct)
    {
        var ligne = await db.AppSettings.FirstOrDefaultAsync(s => s.Key == Repere, ct);
        switch (EmpreinteCleMaitre.Decider(ligne?.Value, cleBase64))
        {
            case DecisionEmpreinte.Conforme:
                return;
            case DecisionEmpreinte.Enregistrer:
                db.AppSettings.Add(new SettingRow
                {
                    Key = Repere, Value = EmpreinteCleMaitre.Calculer(cleBase64!), UpdatedAt = DateTimeOffset.UtcNow, UpdatedBy = "systeme"
                });
                await db.SaveChangesAsync(ct);
                logger.LogInformation("Clé maître : empreinte rangée en base (premier démarrage avec cette garde)");
                return;
            case DecisionEmpreinte.Absente:
                throw new InvalidOperationException(
                    "Clé maître absente devant une base déjà chiffrée : restaurer le volume cles (fichier api/maitre) depuis sa sauvegarde. " +
                    "Aucune clé neuve n'est créée : les secrets de la base seraient perdus.");
            default:
                throw new InvalidOperationException(
                    "Clé maître différente de celle qui a chiffré cette base (volume cles recréé ou mauvais volume) : restaurer le volume cles " +
                    "depuis sa sauvegarde, puis redémarrer. Rien n'est réécrit.");
        }
    }
}
