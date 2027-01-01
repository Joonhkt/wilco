using Entities.Models;

namespace Entities.Settings;

/// <summary>"Add a storage" (datacenter page): NFS or PBS added to the whole cluster, then checked on each node.</summary>
public static class StorageSettings
{
    public static readonly SettingDefinition ReachSeconds = new(
        "stockage.ajout.attente", SettingGroups.Operations, "Stockage : attente de l'accès depuis chaque nœud",
        "Délai pour qu'un stockage ajouté soit actif sur chaque nœud, puis le contrôle du nœud échoue.",
        SettingType.Integer, "60", Min: 5, Max: 900, Unit: "s", Order: 470);

    /// <summary>Encryption key generated for a storage: how long it stays in the vault for the person who added it.</summary>
    public static readonly SettingDefinition KeyMinutes = new(
        "stockage.ajout.cle", SettingGroups.Operations, "Stockage : garde d'une clé de chiffrement générée",
        "Durée pendant laquelle la personne qui a ajouté le stockage peut recevoir de nouveau la clé si la réponse s'est perdue ; ensuite la clé est effacée du coffre.",
        SettingType.Integer, "30", Min: 5, Max: 1440, Unit: "min", Order: 471);

    /// <summary>Preview of a purge kept server side with the backups shown: past this delay, the purge asks to reopen it.</summary>
    public static readonly SettingDefinition PurgePreviewMinutes = new(
        "stockage.purge.apercu", SettingGroups.Operations, "Stockage : validité de l'aperçu d'une purge",
        "Délai pendant lequel l'aperçu d'une purge peut être lancé ; ensuite la fenêtre doit être rouverte pour relire les sauvegardes.",
        SettingType.Integer, "15", Min: 1, Max: 240, Unit: "min", Order: 473);
}
