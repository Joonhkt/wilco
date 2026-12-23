using Entities.Models;

namespace Entities.Settings;

/// <summary>DR Capacity, Updates, Ceph and Backups reports: background re-read; display thresholds of the Updates, Network and Backups pages.</summary>
public static class RapportsSettings
{
    public static readonly SettingDefinition RefreshSeconds = new(
        "interface.rapports.relecture", SettingGroups.Interface, "Relecture des rapports",
        "Intervalle de relecture en fond des rapports (PRA, mises à jour, Ceph, sauvegardes, instantanés de Charge, des Failles et d'Installé).",
        SettingType.Integer, "300", Min: 60, Max: 86400, Unit: "s", Public: true, Order: 79);

    // Views of the Load report read again only if they were opened within this number of intervals, at most at the pace
    // of the view's RRD; no more reading by default (12 by default, i.e. one hour at the default interval).
    public static readonly SettingDefinition LoadSnapshotKeptIntervals = new(
        "interface.rapports.charge.vues-gardees", SettingGroups.Interface, "Charge : vues gardées au chaud",
        "Une vue de la Charge ouverte depuis ce nombre d'intervalles de « Relecture des rapports » est relue en fond (au plus au pas de son historique) ; au-delà, elle est oubliée.",
        SettingType.Integer, "12", Min: 1, Max: 288, Unit: "intervalles", Order: 79);

    public static readonly SettingDefinition ManyUpdates = new(
        "interface.rapports.mises-a-jour.beaucoup", SettingGroups.Interface, "Mises à jour : beaucoup de paquets",
        "Paquets en attente qui passent un nœud en orange ; un correctif de sécurité, en rouge.",
        SettingType.Integer, "10", Min: 1, Max: 500, Unit: "paquets", Public: true, Order: 79);

    public static readonly SettingDefinition BackupsBiggest = new(
        "interface.rapports.sauvegardes.plus-grosses", SettingGroups.Interface, "Sauvegardes : plus grosses montrées",
        "VM de « Les plus grosses sauvegardes » (Rapports › Sauvegardes), la plus grosse d'abord.",
        SettingType.Integer, "5", Min: 1, Max: 50, Unit: "VM", Order: 79);

    // Adjustable color threshold: 10% by default, nothing changes on screen.
    public static readonly SettingDefinition BackupsGrowthPercent = new(
        "interface.rapports.sauvegardes.croissance", SettingGroups.Interface, "Sauvegardes : croissance signalée",
        "Croissance sur 30 jours d'une des plus grosses sauvegardes (Rapports › Sauvegardes) à partir de laquelle elle passe en orange.",
        SettingType.Integer, "10", Min: 1, Max: 1000, Unit: "%", Public: true, Order: 79);

    // "Protected VMs" and "successful runs" rings (Reports › Backups and its tile on the reports home page):
    // 90% and 70% by default, nothing changes on screen.
    public static readonly SettingDefinition BackupsShareOkPercent = new(
        "interface.rapports.sauvegardes.taux-vert", SettingGroups.Interface, "Sauvegardes : taux en vert",
        "Part des VM protégées ou des passages réussis (Rapports › Sauvegardes) à partir de laquelle l'anneau est vert.",
        SettingType.Integer, "90", Min: 1, Max: 100, Unit: "%", Public: true, Order: 79);

    public static readonly SettingDefinition BackupsShareWarningPercent = new(
        "interface.rapports.sauvegardes.taux-orange", SettingGroups.Interface, "Sauvegardes : taux en orange",
        "Part à partir de laquelle l'anneau est orange (au plus le taux en vert) ; en dessous, il est rouge.",
        SettingType.Integer, "70", Min: 0, Max: 100, Unit: "%", Public: true, Order: 79);

    public static readonly SettingDefinition BackupsRefreshMinSeconds = new(
        "interface.rapports.sauvegardes.relecture-min", SettingGroups.Interface, "Sauvegardes : relecture forcée au plus toutes les",
        "« Relire maintenant » de Rapports › Sauvegardes relit tout au plus une fois par ce délai ; avant, la dernière lecture est servie.",
        SettingType.Integer, "60", Min: 10, Max: 3600, Unit: "s", Order: 79);

    public static readonly SettingDefinition VlanSummary = new(
        "interface.rapports.reseau.vlan-resume", SettingGroups.Interface, "Schéma réseau : VLAN résumés au-delà de",
        "Au-delà de ce nombre de VLAN, un datacenter les montre en un bloc résumé (« 498 VLAN › ») sur les schémas.",
        SettingType.Integer, "40", Min: 5, Max: 5000, Unit: "VLAN", Public: true, Order: 79);

    public static readonly SettingDefinition HistoryDays = new(
        "rapports.historique.jours", SettingGroups.Interface, "Historique des rapports : conservation",
        "Passages des rapports gardés en base (failles par VM, couverture des sauvegardes, mises à jour, PRA, Ceph) : effacés au-delà de ce délai, une fois par jour.",
        SettingType.Integer, "180", Min: 7, Max: 3650, Unit: "jours", Order: 79);

    public static readonly SettingDefinition FixedDays = new(
        "rapports.historique.corrigees", SettingGroups.Interface, "Failles : corrigées montrées pendant",
        "Rapports › Failles montre les failles corrigées (disparues d'une VM relue) depuis ce nombre de jours, avec leur date.",
        SettingType.Integer, "30", Min: 1, Max: 3650, Unit: "jours", Public: true, Order: 79);

    public static readonly SettingDefinition HistoryRuns = new(
        "rapports.historique.passages", SettingGroups.Interface, "Historique des rapports : passages montrés",
        "Nombre de passages listés par « Historique » d'un rapport (les plus récents).",
        SettingType.Integer, "100", Min: 10, Max: 2000, Unit: "lignes", Order: 79);
}
