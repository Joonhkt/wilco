using Entities.Models;

namespace Entities.Settings;

/// <summary>Page of a datacenter (cluster map, task feed) and Ceph page: what they show.</summary>
public static class FicheDatacenterSettings
{
    public static readonly SettingDefinition TaskFeedCount = new(
        "interface.datacenter.fil-taches", SettingGroups.Interface, "Fil des tâches de la fiche d'un datacenter",
        "Dernières tâches et prochaines (À venir) de la vue d'ensemble d'un datacenter, côte à côte.",
        SettingType.Integer, "5", Min: 3, Max: 30, Unit: "tâches", Public: true, Order: 54);

    public static readonly SettingDefinition TopGuestCount = new(
        "interface.datacenter.vm-chargees", SettingGroups.Interface, "VM les plus chargées de la fiche d'un datacenter",
        "VM montrées par liste (CPU, RAM) dans « VM les plus chargées » de la fiche d'un datacenter.",
        SettingType.Integer, "5", Min: 1, Max: 20, Unit: "VM", Public: true, Order: 54);

    public static readonly SettingDefinition UpcomingDays = new(
        "interface.datacenter.a-venir", SettingGroups.Interface, "« À venir » de la fiche d'un datacenter",
        "Jours regardés par la carte « À venir » (sauvegardes et maintenances programmées) de la fiche d'un datacenter.",
        SettingType.Integer, "7", Min: 1, Max: 31, Unit: "jours", Public: true, Order: 54);

    public static readonly SettingDefinition CephSlowOsdMs = new(
        "interface.ceph.osd-lent", SettingGroups.Interface, "Latence d'un OSD lent",
        "Latence qui marque un OSD comme lent sur la page Ceph.",
        SettingType.Integer, "50", Min: 1, Max: 10000, Unit: "ms", Public: true, Order: 29);

    public static readonly SettingDefinition CephStaleSeconds = new(
        "interface.ceph.relecture", SettingGroups.Interface, "Fiche d'un nœud : relecture de Ceph",
        "Âge de la dernière lecture de Ceph au-delà duquel la fiche d'un nœud (onglet Disques) la relit ; la page Ceph, elle, relit dès 5 s, quel que soit ce réglage.",
        SettingType.Integer, "60", Min: 5, Max: 3600, Unit: "s", Public: true, Order: 29);

    public static readonly SettingDefinition CephAfterActionSeconds = new(
        "interface.ceph.relecture-apres-action", SettingGroups.Interface, "Page Ceph : relecture après une action",
        "Après une action sur un OSD, la page Ceph relit Ceph à cet intervalle tant qu'il n'est pas revenu sain.",
        SettingType.Integer, "15", Min: 5, Max: 300, Unit: "s", Public: true, Order: 29);

    public static readonly SettingDefinition CephAfterActionMinutes = new(
        "interface.ceph.relecture-apres-action-max", SettingGroups.Interface, "Page Ceph : durée de la relecture après une action",
        "Au-delà, la page cesse de relire Ceph d'elle-même (« Relire Ceph » reste possible).",
        SettingType.Integer, "15", Min: 1, Max: 120, Unit: "min", Public: true, Order: 29);

    public static readonly SettingDefinition BackupNightHours = new(
        "interface.datacenter.nuit-sauvegardes", SettingGroups.Interface, "Sauvegardes de la nuit : période regardée",
        "Un échec de sauvegarde plus récent est « de la nuit » (fiche d'un datacenter et son lien vers l'inventaire).",
        SettingType.Integer, "24", Min: 1, Max: 168, Unit: "h", Public: true, Order: 56);
}
