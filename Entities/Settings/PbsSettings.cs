using Entities.Models;

namespace Entities.Settings;

/// <summary>Backups and Proxmox Backup Server: age thresholds, reads, caches, vzdump logs examined.</summary>
public static class PbsSettings
{
    public static readonly SettingDefinition AgeWarningHours = new(
        "pbs.age.avertissement", SettingGroups.Backups, "Âge d'une dernière sauvegarde : avertissement",
        "Âge de la dernière sauvegarde d'un groupe PBS qui passe en orange.",
        SettingType.Integer, "26", Min: 1, Max: 2160, Unit: "h", Public: true, Order: 10);

    public static readonly SettingDefinition AgeAlertHours = new(
        "pbs.age.alerte", SettingGroups.Backups, "Âge d'une dernière sauvegarde : alerte",
        "Âge au-delà duquel elle passe en rouge : plusieurs sauvegardes quotidiennes ont manqué.",
        SettingType.Integer, "72", Min: 1, Max: 8760, Unit: "h", Public: true, Order: 20);

    public static readonly SettingDefinition SaturationDays = new(
        "pbs.saturation.alerte", SettingGroups.Backups, "Saturation estimée d'un datastore : alerte",
        "Un datastore que PBS voit saturé dans moins de ce nombre de jours passe en rouge.",
        SettingType.Integer, "30", Min: 1, Max: 365, Unit: "jours", Public: true, Order: 30);

    public static readonly SettingDefinition NightsWarning = new(
        "pbs.nuits.avertissement", SettingGroups.Backups, "Place restante d'un datastore : avertissement",
        "Sous ce nombre de nuits de sauvegarde, la ligne « Plein dans environ N jours » d'un datastore passe en orange.",
        SettingType.Integer, "14", Min: 1, Max: 365, Unit: "nuits", Public: true, Order: 32);

    public static readonly SettingDefinition MinHistoryDays = new(
        "pbs.historique.minimum", SettingGroups.Backups, "Place restante d'un datastore : historique minimum",
        "Jours d'historique d'occupation nécessaires pour estimer en combien de jours un datastore sera plein ; en dessous, la ligne n'est pas affichée.",
        SettingType.Integer, "2", Min: 1, Max: 30, Unit: "jours", Public: true, Order: 33);

    public static readonly SettingDefinition SizeDropPercent = new(
        "pbs.taille.chute", SettingGroups.Backups, "Sauvegarde anormalement petite : chute de taille",
        "Quand la dernière sauvegarde d'un groupe est plus petite que la précédente d'au moins ce pourcentage, le groupe est marqué « Taille anormale » (disque vide, VM cassée, chiffrement) et la Santé le signale.",
        SettingType.Integer, "50", Min: 10, Max: 99, Unit: "%", Public: true, Order: 33);

    public static readonly SettingDefinition RefreshMinutes = new(
        "pbs.relecture", SettingGroups.Backups, "Relecture des pages PBS",
        "Intervalle de relecture en fond des pages Proxmox Backup.",
        SettingType.Integer, "60", Min: 5, Max: 1440, Unit: "min", Public: true, Order: 35);

    public static readonly SettingDefinition TaskCount = new(
        "pbs.taches.nombre", SettingGroups.Backups, "Tâches PBS lues",
        "Tâches récentes lues sur un serveur PBS.",
        SettingType.Integer, "200", Min: 10, Max: 2000, Unit: "tâches", Order: 40);

    public static readonly SettingDefinition SyncHistoryCount = new(
        "pbs.synchro.historique", SettingGroups.Backups, "Passages d'une synchro affichés",
        "Derniers passages d'un job de synchro entre PBS montrés dans son historique (durée, volume copié, issue).",
        SettingType.Integer, "10", Min: 1, Max: 100, Unit: "passages", Public: true, Order: 45);

    public static readonly SettingDefinition GroupsPerPage = new(
        "pbs.contenu.groupes-par-page", SettingGroups.Backups, "Groupes affichés par page",
        "Groupes affichés avant « Afficher plus » dans le contenu d'un datastore.",
        SettingType.Integer, "100", Min: 10, Max: 2000, Unit: "groupes", Public: true, Order: 50);

    public static readonly SettingDefinition NamespaceParallelism = new(
        "pbs.contenu.paralleles", SettingGroups.Backups, "Namespaces lus à la fois",
        "Namespaces d'un datastore lus en même temps (contenu, simulation de rétention) : plus, c'est plus vite, mais plus de charge sur le PBS.",
        SettingType.Integer, "4", Min: 1, Max: 32, Unit: "namespaces", Order: 60);

    public static readonly SettingDefinition ReadSnapshots = new(
        "pbs.contenu.snapshots", SettingGroups.Backups, "Tailles et vérifications dans le contenu",
        "Lit les snapshots (taille, dernière vérification). À couper si un gros datastore est trop lent.",
        SettingType.Boolean, "true", Order: 60);

    public static readonly SettingDefinition HeavyReadSeconds = new(
        "pbs.lecture.delai", SettingGroups.Backups, "Délai d'une liste de snapshots",
        "Temps laissé à PBS pour rendre une liste de snapshots (lent sur un gros datastore).",
        SettingType.Integer, "120", Min: 10, Max: 1800, Unit: "s", Order: 65);

    public static readonly SettingDefinition ContentCacheSeconds = new(
        "pbs.contenu.cache", SettingGroups.Backups, "Contenu d'un datastore gardé",
        "Durée de réutilisation du contenu lu d'un datastore ; « Rafraîchir » relit. 0 : relu à chaque affichage.",
        SettingType.Integer, "120", Min: 0, Max: 3600, Unit: "s", Order: 70);

    public static readonly SettingDefinition WritersCacheSeconds = new(
        "pbs.stockages-pve.cache", SettingGroups.Backups, "Définition des stockages PBS des datacenters gardée",
        "Durée de réutilisation des stockages « pbs » des datacenters et de leurs échecs vzdump récents.",
        SettingType.Integer, "300", Min: 0, Max: 3600, Unit: "s", Order: 80);

    public static readonly SettingDefinition AccessCacheSeconds = new(
        "pbs.droits.cache", SettingGroups.Backups, "Diagnostic des droits du jeton gardé",
        "Durée de réutilisation des droits lus d'un jeton PBS ; « Revérifier les droits » relit.",
        SettingType.Integer, "300", Min: 0, Max: 3600, Unit: "s", Order: 90);

    public static readonly SettingDefinition AccessMaxStores = new(
        "pbs.droits.datastores", SettingGroups.Backups, "Datastores contrôlés par le diagnostic des droits",
        "Datastores au plus dont les droits du jeton sont lus (un GET /access/permissions chacun).",
        SettingType.Integer, "10", Min: 1, Max: 100, Unit: "datastores", Order: 95);

    public static readonly SettingDefinition VzdumpLogs = new(
        "pbs.vzdump.journaux", SettingGroups.Backups, "Journaux vzdump examinés par datacenter",
        "Journaux de tâches vzdump en échec lus par datacenter pour rattacher les échecs aux groupes PBS. 0 : aucun.",
        SettingType.Integer, "10", Min: 0, Max: 100, Unit: "tâches", Order: 100);

    public static readonly SettingDefinition VzdumpLogLines = new(
        "pbs.vzdump.lignes", SettingGroups.Backups, "Lignes lues par journal vzdump",
        "Lignes lues au plus dans le journal d'une tâche vzdump en échec.",
        SettingType.Integer, "20000", Min: 100, Max: 200000, Unit: "lignes", Order: 105);

    public static readonly SettingDefinition VzdumpWindowHours = new(
        "pbs.vzdump.fenetre", SettingGroups.Backups, "Ancienneté des échecs vzdump rattachés",
        "Période des tâches vzdump en échec examinées.",
        SettingType.Integer, "72", Min: 1, Max: 720, Unit: "h", Order: 110);

    public static readonly SettingDefinition RestoreTestAgentSeconds = new(
        "pbs.test-restauration.delai", SettingGroups.Backups, "Tester la restauration : délai de démarrage",
        "Temps laissé à la VM temporaire d'un test de restauration pour démarrer et faire répondre son agent QEMU ; au-delà, le test est en échec.",
        SettingType.Integer, "300", Min: 30, Max: 1800, Unit: "s", Public: true, Order: 115);

    public static readonly SettingDefinition RestoreTestGoneSeconds = new(
        "pbs.test-restauration.disparition", SettingGroups.Backups, "Tester la restauration : attente de la suppression",
        "Temps laissé à la VM temporaire pour disparaître de Proxmox après sa suppression (relue toutes les 5 s) ; au-delà, l'étape échoue et le test reste à nettoyer.",
        SettingType.Integer, "30", Min: 5, Max: 600, Unit: "s", Order: 116);

    public static readonly SettingDefinition EarlierGuestMarginSeconds = new(
        "pbs.ancienne-vm.marge", SettingGroups.Backups, "Sauvegarde d'une ancienne VM : marge sur la date de création",
        "Tolérance entre la date de création d'une VM (sa configuration) et celle de ses sauvegardes : une sauvegarde plus ancienne que la création moins cette marge est celle d'une VM précédente du même n°.",
        SettingType.Integer, "60", Min: 0, Max: 3600, Unit: "s", Order: 117);
}
