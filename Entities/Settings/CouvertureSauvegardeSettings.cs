using Entities.Models;

namespace Entities.Settings;

/// <summary>Backup coverage: VMs for which no backup is expected, by the start of their name.</summary>
public static class CouvertureSauvegardeSettings
{
    // Empty by default.
    public static readonly SettingDefinition SkippedPrefixes = new(
        "sauvegardes.couverture.prefixes-ecartes", SettingGroups.Backups, "Couverture : préfixes écartés",
        "Débuts de nom des VM dont on n'attend pas de sauvegarde (« test-, tmp- »), séparés par des virgules : ni signalées ni cochées d'office (rapport, fiches, mail, Santé). Vide : aucune.",
        SettingType.Text, "", Max: 200, Order: 1);
}
