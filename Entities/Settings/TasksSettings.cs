using Entities.Models;

namespace Entities.Settings;

/// <summary>
///     Tasks and jobs: tracking of the Proxmox tasks launched by the application, Tasks page, log of a task, task banner, tracking of a
///     migration requested from HA.
/// </summary>
public static class TasksSettings
{
    public static readonly SettingDefinition LogMaxLines = new(
        "taches.journal.lignes", SettingGroups.Jobs, "Lignes lues du journal d'une tâche",
        "Lignes au plus lues du journal d'une tâche (le début) ; « pvenode task log » sur le nœud donne tout.",
        SettingType.Integer, "5000", Min: 100, Max: 100000, Unit: "lignes", Order: 10);

    public static readonly SettingDefinition PollMilliseconds = new(
        "taches.suivi.intervalle", SettingGroups.Jobs, "Suivi des tâches lancées par l'application",
        "Intervalle de relecture des tâches lancées depuis l'application.",
        SettingType.Integer, "1500", Min: 100, Max: 10000, Unit: "ms", RequiresRestart: true, Order: 11);

    public static readonly SettingDefinition PollReadSeconds = new(
        "taches.suivi.lecture-max", SettingGroups.Jobs, "Suivi des tâches : attente d'une lecture",
        "Temps laissé à un nœud pour donner l'état d'une tâche suivie ; au-delà, la lecture compte comme ratée et le tour passe aux autres tâches.",
        SettingType.Integer, "20", Min: 2, Max: 300, Unit: "s", Order: 11);

    public static readonly SettingDefinition OutsidePollSeconds = new(
        "taches.direct.intervalle", SettingGroups.Jobs, "Tâches lancées ailleurs : relecture",
        "Intervalle de relecture des tâches en cours de chaque datacenter (lancées dans Proxmox, par la HA ou une sauvegarde programmée) : une tâche apparaît dans le bandeau et la page Tâches au plus tard à l'intervalle suivant, sa fin aussi.",
        SettingType.Integer, "3", Min: 1, Max: 600, Unit: "s", Order: 11);

    public static readonly SettingDefinition OutsideCalmSeconds = new(
        "taches.direct.intervalle.calme", SettingGroups.Jobs, "Tâches lancées ailleurs : relecture au calme",
        "Intervalle de relecture quand rien n'a changé depuis plusieurs tours ; le premier changement repasse à l'intervalle normal. Personne de connecté : rien n'est relu.",
        SettingType.Integer, "30", Min: 1, Max: 3600, Unit: "s", Order: 11);

    public static readonly SettingDefinition OutsideCalmAfter = new(
        "taches.direct.tours.calmes", SettingGroups.Jobs, "Tâches lancées ailleurs : tours sans changement avant le calme",
        "Relectures d'affilée sans tâche apparue ni finie avant de passer à l'intervalle « au calme ».",
        SettingType.Integer, "10", Min: 1, Max: 1000, Unit: "tours", Order: 11);

    public static readonly SettingDefinition OutsideStatusTries = new(
        "taches.direct.statut.essais", SettingGroups.Jobs, "Tâches lancées ailleurs : statut illisible",
        "Tours où le statut d'une tâche sortie de la liste reste illisible (nœud éteint, redémarré) avant de la terminer « issue inconnue » au bandeau.",
        SettingType.Integer, "5", Min: 1, Max: 100, Unit: "tours", Order: 11);

    public static readonly SettingDefinition TrackerMaxFailures = new(
        "taches.suivi.echecs", SettingGroups.Jobs, "Lectures en échec avant d'abandonner le suivi d'une tâche",
        "Lectures en échec d'affilée avant « suivi interrompu » (un nœud muet, lui, est attendu).",
        SettingType.Integer, "200", Min: 10, Max: 10000, Unit: "lectures", Order: 12);

    public static readonly SettingDefinition TrackerFinished = new(
        "taches.suivi.terminees", SettingGroups.Jobs, "Tâches terminées gardées en mémoire",
        "Tâches finies de l'application gardées par l'API (bandeau, colonne « par »).",
        SettingType.Integer, "200", Min: 20, Max: 5000, Unit: "tâches", Order: 13);

    public static readonly SettingDefinition HaMigrationTimeoutMinutes = new(
        "taches.ha.duree-max", SettingGroups.Jobs, "Migration HA : durée maximale",
        "Durée maximale du suivi d'une migration HA.",
        SettingType.Integer, "60", Min: 5, Max: 1440, Unit: "min", Order: 14);

    public static readonly SettingDefinition HaMigrationGraceMinutes = new(
        "taches.ha.refus", SettingGroups.Jobs, "Migration HA : délai avant « refusée »",
        "Sans signe de migration passé ce délai, la HA est réputée avoir refusé et l'étape échoue.",
        SettingType.Integer, "3", Min: 1, Max: 60, Unit: "min", Order: 15);

    public static readonly SettingDefinition HaJournalWaitMinutes = new(
        "taches.ha.journal-attente", SettingGroups.Jobs, "Migration HA : attente de la vraie migration dans le journal",
        "Le journal d'une demande de migration à la HA attend la vraie migration (« En attente du gestionnaire HA ») ; passé ce délai, un message dit que rien n'a démarré.",
        SettingType.Integer, "2", Min: 1, Max: 60, Unit: "min", Order: 20);

    public static readonly SettingDefinition QueryMaxTasks = new(
        "taches.liste.max", SettingGroups.Jobs, "Tâches listées par la page Tâches",
        "Tâches terminées chargées à la fois par la page Tâches ; « Voir les plus anciennes » charge les suivantes. Celles en cours sont toutes montrées, en tête.",
        SettingType.Integer, "300", Min: 20, Max: 20000, Unit: "tâches", Order: 16);

    // Task archive: wilco keeps the finished tasks of each node and each PBS beyond what Proxmox keeps.
    public static readonly SettingDefinition ArchiveDays = new(
        "taches.archive.jours", SettingGroups.Jobs, "Historique des tâches : durée gardée",
        "Tâches Proxmox terminées gardées par l'application (page Tâches, onglet Tâches d'une VM, même supprimée) ; 0 : toutes, sans limite.",
        SettingType.Integer, "0", Min: 0, Max: 36500, Unit: "jours", Order: 29);

    public static readonly SettingDefinition ArchiveIntervalMinutes = new(
        "taches.archive.intervalle", SettingGroups.Jobs, "Historique des tâches : collecte",
        "Intervalle de lecture des tâches de chaque nœud et de chaque PBS ; la première lecture remonte aussi loin que Proxmox le permet.",
        SettingType.Integer, "5", Min: 1, Max: 1440, Unit: "min", Order: 30);

    public static readonly SettingDefinition ArchivePageSize = new(
        "taches.archive.tranche", SettingGroups.Jobs, "Historique des tâches : tâches lues par appel",
        "Tâches demandées à Proxmox par appel pendant la collecte.",
        SettingType.Integer, "500", Min: 50, Max: 5000, Unit: "tâches", Order: 31);

    public static readonly SettingDefinition ListRefreshSeconds = new(
        "taches.liste.rafraichissement", SettingGroups.Jobs, "Rafraîchissement de la page Tâches",
        "Intervalle de relecture de l'onglet Tâches.",
        SettingType.Integer, "20", Min: 5, Max: 600, Unit: "s", Public: true, Order: 17);

    public static readonly SettingDefinition LogRefreshSeconds = new(
        "taches.journal.rafraichissement", SettingGroups.Jobs, "Rafraîchissement du journal d'une tâche en cours",
        "Intervalle de relecture du journal d'une tâche en cours à l'écran.",
        SettingType.Integer, "2", Min: 1, Max: 60, Unit: "s", Public: true, Order: 18);

    public static readonly SettingDefinition LiveOutputLines = new(
        "taches.sortie.lignes", SettingGroups.Jobs, "Sortie d'une mise à jour en cours : lignes montrées",
        "Dernières lignes de la sortie d'une mise à jour (nœud, paquets d'une VM) montrées d'office ; « Tout afficher » donne le reste.",
        SettingType.Integer, "8", Min: 5, Max: 30, Unit: "lignes", Public: true, Order: 19);

    public static readonly SettingDefinition ListChangeDelayMilliseconds = new(
        "taches.liste.delai-changement", SettingGroups.Jobs, "Page Tâches : attente après un changement de statut",
        "Attente après le dernier changement de statut d'une tâche avant de relire la page ; plusieurs changements rapprochés ne font qu'une relecture.",
        SettingType.Integer, "1000", Min: 100, Max: 10000, Unit: "ms", Public: true, Order: 20);

    public static readonly SettingDefinition BackgroundMinPauseSeconds = new(
        "taches.lecture-fond.pause-min", SettingGroups.Jobs, "Lectures de fond : pause minimale",
        "Pause au moins laissée après une lecture de fond (inventaire, réseau, rapports, PBS, Docker, planificateur) avant la suivante, même si elle a duré plus que son intervalle.",
        SettingType.Integer, "5", Min: 1, Max: 300, Unit: "s", Order: 32);

    public static readonly SettingDefinition TrayMaxTasks = new(
        "taches.bandeau.max", SettingGroups.Jobs, "Bandeau des tâches : tâches gardées",
        "Tâches gardées par le bandeau d'une page ouverte, les plus récentes d'abord.",
        SettingType.Integer, "30", Min: 5, Max: 200, Unit: "tâches", Public: true, Order: 19);

    public static readonly SettingDefinition TrayRecentMinutes = new(
        "taches.bandeau.recentes", SettingGroups.Jobs, "Bandeau des tâches : tâches finies reprises au chargement",
        "Au chargement d'une page, le bandeau reprend les tâches finies depuis moins de ce temps.",
        SettingType.Integer, "10", Min: 0, Max: 1440, Unit: "min", Public: true, Order: 20);

    public static readonly SettingDefinition TrayEntries = new(
        "taches.bandeau.lignes", SettingGroups.Jobs, "Bandeau des tâches : lignes affichées",
        "Lignes montrées dans le bandeau des tâches.",
        SettingType.Integer, "8", Min: 1, Max: 50, Unit: "lignes", Public: true, Order: 21);

    public static readonly SettingDefinition PathTargets = new(
        "taches.chemin.cibles", SettingGroups.Jobs, "Liens d'une opération : cibles nommées",
        "VM (ou autres cibles) nommées dans les liens d'une opération (page, bandeau, menu des tâches) ; au-delà : « et N autres ».",
        SettingType.Integer, "3", Min: 1, Max: 20, Unit: "cibles", Public: true, Order: 22);

    public static readonly SettingDefinition PanelFinished = new(
        "taches.operations.terminees", SettingGroups.Jobs, "Menu Opérations : terminées montrées",
        "Opérations terminées montrées sous celles en cours, dans le menu Opérations de l'en-tête.",
        SettingType.Integer, "10", Min: 1, Max: 50, Unit: "opérations", Public: true, Order: 23);

    public static readonly SettingDefinition PanelOutside = new(
        "taches.operations.dehors", SettingGroups.Jobs, "Menu Opérations : tâches lancées hors de l'application",
        "Tâches lancées hors de l'application (interface de Proxmox, HA, sauvegarde programmée) montrées sous les opérations de la personne, dans le menu Opérations de l'en-tête : celles en cours d'abord, puis les plus récentes ; 0 : aucune.",
        SettingType.Integer, "10", Min: 0, Max: 50, Unit: "tâches", Public: true, Order: 25);

    public static readonly SettingDefinition PanelBulkSeconds = new(
        "taches.operations.regroupement", SettingGroups.Jobs, "Menu Opérations : action groupée",
        "Tâches de même type lancées sur un datacenter à moins de ce délai l'une de l'autre : une seule ligne (action sur plusieurs VM) ; 0 : jamais.",
        SettingType.Integer, "10", Min: 0, Max: 120, Unit: "s", Public: true, Order: 24);

    public static readonly SettingDefinition TrayCollapseSeconds = new(
        "taches.bandeau.repli", SettingGroups.Jobs, "Bandeau des tâches : repli en pastille",
        "Délai avant que le bandeau, déplié par un lancement ou une fin, se replie en pastille ; jamais après un échec ; 0 : aussitôt.",
        SettingType.Integer, "5", Min: 0, Max: 600, Unit: "s", Public: true, Order: 25);

    public static readonly SettingDefinition InventoryRefreshSeconds = new(
        "taches.inventaire.relecture", SettingGroups.Jobs, "Inventaire relu après une tâche",
        "Seconde lecture de l'inventaire après la fin d'une tâche (Proxmox montre le nouvel état quelques secondes plus tard) ; 0 : jamais.",
        SettingType.Integer, "12", Min: 0, Max: 120, Unit: "s", Order: 26);

    // Read at API startup: tasks launched before a restart resume their tracking, with their author and their number.
    public static readonly SettingDefinition ResumeDays = new(
        "taches.reprise.jours", SettingGroups.Jobs, "Tâches reprises au démarrage",
        "Tâches de l'application encore « en cours » au démarrage, de moins de ce nombre de jours : suivies à nouveau jusqu'à leur fin.",
        SettingType.Integer, "2", Min: 1, Max: 30, Unit: "jours", Order: 28);

    public static readonly SettingDefinition LongerPercent = new(
        "taches.longue.pourcentage", SettingGroups.Jobs, "Tâche en cours : « plus longue que d'habitude » à partir de",
        "Une tâche en cours est signalée en orange quand sa durée dépasse ce pourcentage de la médiane des mêmes tâches (même type, même cible) terminées OK, d'après les tâches chargées.",
        SettingType.Integer, "150", Min: 100, Max: 1000, Unit: "%", Public: true, Order: 21);

    public static readonly SettingDefinition LongerMinSamples = new(
        "taches.longue.references", SettingGroups.Jobs, "Tâche « plus longue que d'habitude » : tâches de référence",
        "Nombre minimal de tâches terminées OK (même type, même cible) pour calculer la médiane ; en dessous, aucune tâche n'est signalée comme plus longue.",
        SettingType.Integer, "3", Min: 1, Max: 50, Unit: "tâches", Public: true, Order: 22);
}
