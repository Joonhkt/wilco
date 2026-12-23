using Entities.Models;

namespace Entities.Settings;

/// <summary>VM inventory: deleted VMs of which a backup remains (greyed rows).</summary>
public static class InventaireSettings
{
    public static readonly SettingDefinition DeletedCacheSeconds = new(
        "interface.inventaire.vm-supprimees", SettingGroups.Interface, "Relecture des VM supprimées de l'inventaire",
        "Intervalle minimal entre deux recherches des VM supprimées qui ont encore une sauvegarde. 0 : toujours.",
        SettingType.Integer, "60", Min: 0, Max: 3600, Unit: "s", Order: 90);

    public static readonly SettingDefinition RestartedHours = new(
        "interface.inventaire.redemarree-heures", SettingGroups.Interface, "Seuil de « Redémarrée récemment » dans l'inventaire",
        "Une VM en marche depuis moins de ce nombre d'heures est « Redémarrée récemment » (filtre Statut de l'inventaire).",
        SettingType.Integer, "24", Min: 1, Max: 720, Unit: "h", Public: true, Order: 91);

    public static readonly SettingDefinition TemplatedGraceMinutes = new(
        "interface.inventaire.modele-delai", SettingGroups.Interface, "Délai d'affichage d'un modèle tout juste converti",
        "Après une conversion en modèle réussie, la VM reste affichée comme modèle pendant ce nombre de minutes si Proxmox la montre encore comme une VM.",
        SettingType.Integer, "3", Min: 1, Max: 30, Unit: "min", Order: 92);

    public static readonly SettingDefinition ReusedNumberMarginSeconds = new(
        "interface.inventaire.vm-reprise-marge", SettingGroups.Interface, "VM qui reprend un n° : marge sur la date de création",
        "Ce que {app} garde d'une VM (système lu, profils de pare-feu posés) avant la création de la VM actuelle du même n°, moins cette marge, est celui d'une VM supprimée : il est oublié.",
        SettingType.Integer, "60", Min: 0, Max: 3600, Unit: "s", Order: 93);
}
