using Entities.Models;

namespace Entities.Settings;

/// <summary>"Configure Ceph" tool: repository and duration of the installation, number of monitors and managers proposed.</summary>
public static class CephSettings
{
    public const string RepositoryNoSubscription = "no-subscription";
    public const string RepositoryEnterprise = "enterprise";
    public const string RepositoryTest = "test";

    public static readonly SettingDefinition Repository = new(
        "ceph.installation.depot", SettingGroups.Operations, "Ceph : dépôt d'installation",
        "Dépôt de « pveceph install » pour l'outil Configurer Ceph.",
        SettingType.Choice, RepositoryNoSubscription,
        Choices:
        [
            new SettingChoice(RepositoryNoSubscription, "Sans abonnement (no-subscription)"), new SettingChoice(RepositoryEnterprise, "Entreprise (enterprise)"),
            new SettingChoice(RepositoryTest, "Test")
        ], Order: 400);

    public static readonly SettingDefinition InstallMinutes = new(
        "ceph.installation.delai", SettingGroups.Operations, "Ceph : durée maximale de l'installation",
        "Durée maximale de l'installation de Ceph sur un nœud, puis action manuelle.",
        SettingType.Integer, "30", Min: 5, Max: 240, Unit: "min", Order: 410);

    public static readonly SettingDefinition Monitors = new(
        "ceph.moniteurs.nombre", SettingGroups.Operations, "Ceph : moniteurs et managers proposés",
        "Moniteurs et managers cochés d'office par Configurer Ceph (ceux en place comptent).",
        SettingType.Integer, "3", Min: 1, Max: 7, Unit: "nœuds", Order: 420);

    public static readonly SettingDefinition PoolName = new(
        "ceph.pool.nom", SettingGroups.Operations, "Ceph : pool créé d'office",
        "Pool et stockage créés par Configurer Ceph quand le cluster n'en a aucun.",
        SettingType.Text, "ceph-vm", Max: 64, Order: 430);

    /// <summary>
    ///     End of the maintenance with a noout set before it: wait for a choice (keep or remove); beyond that, noout is kept and
    ///     the audit says so.
    /// </summary>
    public static readonly SettingDefinition NooutQuestionSeconds = new(
        "ceph.pause.noout-question.attente", SettingGroups.Operations, "Ceph : attente du choix sur noout",
        "Fin de la maintenance Ceph avec un noout posé avant elle : attente d'un choix (garder ou retirer) ; au-delà, noout est gardé et l'audit le dit.",
        SettingType.Integer, "60", Min: 10, Max: 600, Unit: "s", Order: 405);

    public static readonly SettingDefinition OsdSafeHours = new(
        "ceph.osd.attente", SettingGroups.Operations, "Ceph : attente avant de recréer un OSD",
        "Délai pour que Ceph vide un OSD sorti avant sa suppression ; au-delà, il est remis dans le cluster, intact.",
        SettingType.Integer, "2", Min: 1, Max: 48, Unit: "h", Order: 440);

    public static readonly SettingDefinition OsdBackSeconds = new(
        "ceph.osd.retour", SettingGroups.Operations, "Ceph : attente du retour d'un OSD",
        "Délai pour qu'un OSD redémarré ou recréé revienne (up et in), puis l'étape échoue.",
        SettingType.Integer, "300", Min: 5, Max: 3600, Unit: "s", Order: 450);

    public static readonly SettingDefinition QuorumWaitSeconds = new(
        "ceph.depannage.quorum", SettingGroups.Operations, "Ceph : attente du quorum avant un déblocage",
        "Délai pour que les moniteurs retrouvent leur quorum avant de relancer un OSD bloqué ; au-delà, l'étape échoue et le dit.",
        SettingType.Integer, "120", Min: 5, Max: 3600, Unit: "s", Order: 460);

    public static readonly SettingDefinition RebuildMinutes = new(
        "ceph.depannage.reconstruction", SettingGroups.Operations, "Ceph : suivi de la reconstruction après un déblocage",
        "Durée pendant laquelle l'opération suit la reconstruction (% dégradé) jusqu'à HEALTH_OK ; au-delà, elle s'arrête et Ceph continue seul.",
        SettingType.Integer, "30", Min: 1, Max: 720, Unit: "min", Order: 470);

    public static readonly SettingDefinition EventMuteHours = new(
        "ceph.evenements.duree-masquage", SettingGroups.Operations, "Ceph : masquage des événements passés",
        "Durée de la sourdine posée par « Effacer les événements passés » (disque lent, réseau lent) ; Ceph réaffiche l'alerte plus tôt si elle s'aggrave.",
        SettingType.Integer, "24", Min: 1, Max: 168, Unit: "h", Order: 480);

    // Public: the Ceph page colors a pool's quota with the same threshold as Health.
    public static readonly SettingDefinition PoolQuotaWarningPercent = new(
        "ceph.quota.avertissement", SettingGroups.Health, "Quota d'un pool Ceph : avertissement",
        "Part du quota de taille d'un pool à partir de laquelle la Santé avertit et la page Ceph passe à l'orange (à 100 %, les écritures sont bloquées).",
        SettingType.Integer, "80", Min: 10, Max: 99, Unit: "%", Public: true, Order: 490);

    // Without this delay, a stopped or rebooting node would leave the Ceph page empty for 40 s (reads waiting for it).
    public static readonly SettingDefinition NodeReadSeconds = new(
        "ceph.lecture.delai-noeud", SettingGroups.Operations, "Ceph : délai de lecture d'un nœud",
        "Au-delà, un nœud qui ne répond pas à une lecture Ceph est passé (le suivant répond) et la partie non lue est signalée ; la page Ceph sert aussitôt sa dernière vue.",
        SettingType.Integer, "8", Min: 1, Max: 120, Unit: "s", Order: 500);

    // "New CephFS": the created metadata servers must be ready before the CephFS.
    public static readonly SettingDefinition MdsWaitSeconds = new(
        "ceph.mds.attente", SettingGroups.Operations, "Ceph : attente des serveurs de métadonnées",
        "Délai pour que les serveurs de métadonnées créés par « Nouveau CephFS » soient prêts ; au-delà, l'étape échoue et le dit (ils restent en place).",
        SettingType.Integer, "120", Min: 5, Max: 3600, Unit: "s", Order: 510);

    // "Log" block of the Ceph page: lines shown (DBG ones excluded).
    public static readonly SettingDefinition LogLines = new(
        "ceph.journal.lignes", SettingGroups.Operations, "Ceph : lignes du journal",
        "Nombre de lignes du journal de Ceph montrées dans le bloc « Journal » de la page Ceph, les plus récentes d'abord (messages de débogage écartés).",
        SettingType.Integer, "50", Min: 5, Max: 500, Order: 520);

    // Without this cache, the Ceph page would reread the base (12 Proxmox calls, 1 s) at each opening.
    public static readonly SettingDefinition SetupPlanCacheSeconds = new(
        "ceph.configurer.cache", SettingGroups.Operations, "Ceph : socle de « Configurer Ceph » gardé",
        "Durée pendant laquelle l'état du socle Ceph (nœuds, rôles, disques libres) lu pour la page Ceph est repris sans relire Proxmox ; un job lancé depuis le relit aussitôt. 0 : toujours relire.",
        SettingType.Integer, "120", Min: 0, Max: 600, Unit: "s", Order: 530);

    // "Spread the pools across sites" of Health, one pool at a time: the next one starts once Ceph is clean again.
    public static readonly SettingDefinition SpreadWaitHours = new(
        "ceph.sites.attente-pool", SettingGroups.Operations, "Ceph : attente entre deux pools répartis",
        "Délai pour que Ceph redevienne propre (PG active+clean) après la répartition d'un pool entre sites, avant le suivant ; au-delà, l'étape échoue et les pools suivants restent tels quels.",
        SettingType.Integer, "24", Min: 1, Max: 168, Unit: "h", Order: 540);

    // Never a next pool on a false "clean" read before Ceph has taken the new rule.
    public static readonly SettingDefinition SpreadSettleSeconds = new(
        "ceph.sites.prise-regle", SettingGroups.Operations, "Ceph : délai de prise d'une nouvelle règle",
        "Après la nouvelle règle d'un pool réparti entre sites, durée avant de croire Ceph propre s'il n'a encore rien déplacé ; des PG inactifs aussi longtemps arrêtent la répartition.",
        SettingType.Integer, "120", Min: 10, Max: 3600, Unit: "s", Order: 541);
}
