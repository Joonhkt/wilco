using Entities.Models;
using Entities.Services;

namespace Entities.Settings;

/// <summary>
///     Datacenters page and node page: refresh, re-read of versions, tasks displayed (certificates reported: Health thresholds,
///     <see cref="HealthSettings.CertificateWarningDays" />).
/// </summary>
public static class NoeudsSettings
{
    public static readonly SettingDefinition ListRefreshSeconds = new(
        "interface.datacenters.rafraichissement", SettingGroups.Interface, "Rafraîchissement de la page Datacenters",
        "Intervalle de relecture des pages Datacenters et des fiches. 0 : bouton Rafraîchir seulement.",
        SettingType.Integer, "30", Min: 0, Max: 600, Unit: "s", Public: true, Order: 30);

    public static readonly SettingDefinition NodeTaskCount = new(
        "interface.noeud.taches", SettingGroups.Interface, "Tâches récentes sur la fiche d'un nœud",
        "Tâches montrées dans l'onglet Tâches de la fiche d'un nœud.",
        SettingType.Integer, "50", Min: 5, Max: 500, Unit: "tâches", Order: 50);

    public static readonly SettingDefinition IoWaitMarkPercent = new(
        "interface.noeud.attente-es", SettingGroups.Interface, "Attente E/S signalée sur la fiche d'un nœud",
        "Repère de la courbe « Attente E/S » de la fiche d'un nœud.",
        SettingType.Integer, "5", Min: 1, Max: 100, Unit: "%", Order: 62);

    public static readonly SettingDefinition DetailKeepSeconds = new(
        "interface.noeud.lectures-gardees", SettingGroups.Interface, "Paquets, abonnement et certificats gardés sur la fiche d'un nœud",
        "Durée pendant laquelle la fiche d'un nœud sert sa dernière lecture, préchargée à l'ouverture du datacenter ; relue en fond ensuite. 0 : relue à chaque ouverture.",
        SettingType.Integer, "300", Min: 0, Max: 3600, Unit: "s", Order: 63);

    /// <summary>"Set up the host" of a node (repositories, NTP and clock through the key, DNS): no longer read again through the key at each visit.</summary>
    public static readonly SettingDefinition HostSettingsKeepSeconds = new(
        "interface.noeud.reglages-gardes", SettingGroups.Interface, "Réglages de l'hôte gardés sur la fiche d'un nœud",
        "Durée pendant laquelle « Configurer l'hôte » (dépôts, NTP, horloge, DNS) sert sa dernière lecture ; relue en fond ensuite. 0 : relue en fond à chaque ouverture.",
        SettingType.Integer, "300", Min: 0, Max: 3600, Unit: "s", Order: 65);

    public static readonly SettingDefinition RrdKeepSeconds = new(
        "interface.noeud.courbes-gardees", SettingGroups.Interface, "Courbes de charge gardées d'un nœud",
        "Durée pendant laquelle les courbes d'un nœud servent leur dernière lecture, préchargée à l'ouverture du datacenter. 0 : relues à chaque fois.",
        SettingType.Integer, "60", Min: 0, Max: 600, Unit: "s", Order: 64);

    public static readonly SettingDefinition DatacenterTaskCount = new(
        "interface.datacenter.taches", SettingGroups.Interface, "Tâches récentes sur la fiche d'un datacenter",
        "Tâches montrées dans l'onglet Tâches de la fiche d'un datacenter (la page Tâches les montre toutes).",
        SettingType.Integer, "50", Min: 5, Max: 500, Unit: "tâches", Public: true, Order: 55);

    public static readonly SettingDefinition UpdatesReloadSeconds = new(
        "interface.rapports.relecture-apt", SettingGroups.Interface, "Relecture des paquets après « Rafraîchir les paquets »",
        "Délai avant de relire la liste après « Rafraîchir les paquets » (apt update).",
        SettingType.Integer, "8", Min: 1, Max: 120, Unit: "s", Public: true, Order: 70);

    /// <summary>Network of a node (No. 47, Network tab): automatic rollback after "Apply", unless "Keep".</summary>
    public static readonly SettingDefinition NetworkRevertSeconds = new(
        "noeuds.reseau.retour", SettingGroups.Operations, "Réseau des nœuds : retour automatique",
        "Après « Appliquer » sur l'onglet Réseau d'un nœud, l'ancienne configuration revient seule au bout de ce délai, sauf « Garder ».",
        SettingType.Integer, "90", Min: NodeSshRules.NetRevertMinSeconds, Max: NodeSshRules.NetRevertMaxSeconds, Unit: "s", Order: 228);

    /// <summary>Server scripts updated at startup (<c>WILCO_SCRIPTS_AUTO</c> of the docker compose): wait after startup.</summary>
    public static readonly SettingDefinition ScriptsAutoDelaySeconds = new(
        "noeuds.scripts-auto.delai", SettingGroups.Operations, "Scripts des serveurs : attente au démarrage",
        "Avec WILCO_SCRIPTS_AUTO=true dans le docker compose, {app} attend ce délai après son démarrage, puis met à jour les scripts des serveurs une fois.",
        SettingType.Integer, "60", Min: 0, Max: 3600, Unit: "s", Order: 228);

    /// <summary>Firewall (datacenter, node, groups, profiles): the node puts the old firewall back after this delay, unless "Keep".</summary>
    public static readonly SettingDefinition FirewallRevertSeconds = new(
        "parefeu.retour.secondes", SettingGroups.Operations, "Pare-feu : retour automatique",
        "Avant chaque modification du pare-feu, le nœud garde l'ancien et le remet seul au bout de ce délai, sauf si {app} le joint encore (8006 et 22).",
        SettingType.Integer, "60", Min: NodeSshRules.NetRevertMinSeconds, Max: NodeSshRules.NetRevertMaxSeconds, Unit: "s", Order: 229);

    /// <summary>Wait before checking wilco's access after a firewall change (Proxmox applies it in 10 s at most).</summary>
    public static readonly SettingDefinition FirewallCheckWaitSeconds = new(
        "parefeu.retour.attente", SettingGroups.Operations, "Pare-feu : attente avant la vérification",
        "Après une modification du pare-feu, {app} attend ce délai (Proxmox l'applique toutes les 10 s) puis vérifie qu'il joint encore chaque nœud.",
        SettingType.Integer, "15", Min: 12, Max: 120, Unit: "s", Order: 230);

    /// <summary>Hardware encryption (SED) of disks read through the SSH key: kept this long, it only changes when it is enabled.</summary>
    public static readonly SettingDefinition SedScanCacheMinutes = new(
        "noeuds.chiffrement.cache", SettingGroups.Operations, "Chiffrement des disques : relecture",
        "Le chiffrement matériel (SED) de chaque disque, lu par la clé SSH, est gardé ce temps avant d'être relu.",
        SettingType.Integer, "60", Min: 1, Max: 1440, Unit: "min", Order: 231);
}
