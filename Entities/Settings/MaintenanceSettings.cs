using Entities.Models;
using Entities.Services;

namespace Entities.Settings;

/// <summary>
///     Job subtasks and "Node maintenance" assistant: waiting delays (node coming back, healthy Ceph, update), output
///     kept, manual actions, Semaphore integration.
/// </summary>
public static class MaintenanceSettings
{
    // ------------------------------------------------------------------ Jobs

    public static readonly SettingDefinition StepMaxHours = new(
        "jobs.etape.duree-max", SettingGroups.Jobs, "Durée maximale d'une étape d'opération",
        "Au-delà, l'étape est notée en échec (la tâche Proxmox continue). Une action manuelle n'est pas concernée.",
        SettingType.Integer, "6", Min: 1, Max: 48, Unit: "h", Order: 100);

    public static readonly SettingDefinition StepOutputMaxLines = new(
        "jobs.sortie.lignes-max", SettingGroups.Jobs, "Lignes gardées de la sortie d'une étape",
        "Dernières lignes gardées de la sortie technique d'une étape (mise à jour de nœud, tâche Semaphore).",
        SettingType.Integer, "20000", Min: 1000, Max: 200000, Unit: "lignes", Order: 110);

    public static readonly SettingDefinition NotifyManualAction = new(
        "jobs.action-manuelle.notifier", SettingGroups.Jobs, "Prévenir le demandeur d'une action manuelle par e-mail",
        "E-mail au demandeur quand une opération attend une action manuelle ou une décision.",
        SettingType.Boolean, "true", Order: 120);

    // Read when jobs are resumed, at API startup.
    public static readonly SettingDefinition NotifyInterrupted = new(
        "jobs.coupe.notifier", SettingGroups.Jobs, "Prévenir d'une opération coupée",
        "E-mail au demandeur quand un redémarrage de l'application coupe son opération, comme une fin en échec.",
        SettingType.Boolean, "true", Order: 125);

    public static readonly SettingDefinition WaitMaxHours = new(
        "jobs.attente.duree-max", SettingGroups.Jobs, "Attente maximale d'une personne",
        "Attente maximale d'une opération sur une action manuelle, puis elle est interrompue.",
        SettingType.Integer, "24", Min: 1, Max: 168, Unit: "h", Order: 130);

    public static readonly SettingDefinition RecentMaxJobs = new(
        "jobs.recents.max", SettingGroups.Jobs, "Opérations terminées gardées en mémoire",
        "Opérations récentes gardées en mémoire ; une opération en cours n'est jamais retirée.",
        SettingType.Integer, "50", Min: 10, Max: 1000, Unit: "opérations", Order: 140);

    public static readonly SettingDefinition RetentionDays = new(
        "jobs.historique.retention", SettingGroups.Jobs, "Conservation de l'historique des opérations",
        "Jours de conservation d'une opération terminée dans l'historique. 0 : tout garder.",
        SettingType.Integer, "90", Min: 0, Max: Services.JobRules.MaxRetentionDays, Unit: "jours", Order: 150);

    // ------------------------------------------------------------------ Node maintenance

    public static readonly SettingDefinition PollSeconds = new(
        "maintenance.attente.intervalle", SettingGroups.Operations, "Maintenance : intervalle des vérifications",
        "Temps entre deux relectures de l'état attendu pendant la maintenance d'un nœud.",
        SettingType.Integer, "10", Min: 1, Max: 120, Unit: "s", Order: 200);

    public static readonly SettingDefinition NodeDownMinutes = new(
        "maintenance.noeud.delai-arret", SettingGroups.Operations, "Maintenance : délai d'arrêt du nœud",
        "Temps laissé au nœud pour s'arrêter après la demande ; au-delà, l'étape échoue.",
        SettingType.Integer, "10", Min: 1, Max: 60, Unit: "min", Order: 210);

    public static readonly SettingDefinition NodeReturnMinutes = new(
        "maintenance.noeud.delai-retour", SettingGroups.Operations, "Maintenance : délai de retour du nœud",
        "Temps laissé au nœud redémarré pour revenir dans le cluster.",
        SettingType.Integer, "20", Min: 2, Max: 120, Unit: "min", Order: 220);

    public static readonly SettingDefinition ResumeMaxHours = new(
        "maintenance.reprise.delai", SettingGroups.Operations, "Maintenance : âge maximal d'une reprise",
        "Une maintenance interrompue ne se reprend plus au-delà de ce délai, ni quand une maintenance plus récente a touché le même nœud.",
        SettingType.Integer, "2", Min: 1, Max: 72, Unit: "h", Order: 225);

    public static readonly SettingDefinition ReturnProbeSeconds = new(
        "maintenance.retour.intervalle-essai", SettingGroups.Operations, "Maintenance : intervalle des essais de retour",
        "Temps entre deux essais de ping ou de connexion au nœud redémarré.",
        SettingType.Integer, "5", Min: 1, Max: 60, Unit: "s", Order: 221);

    public static readonly SettingDefinition ReturnProbeTimeoutSeconds = new(
        "maintenance.retour.delai-essai", SettingGroups.Operations, "Maintenance : délai d'un essai de retour",
        "Temps laissé à un ping ou à une connexion avant de le compter sans réponse.",
        SettingType.Integer, "2", Min: 1, Max: 30, Unit: "s", Order: 222);

    /// <summary>VM that does not fit yet on the node that came back (RAM not freed yet): return retried on its own.</summary>
    public static readonly SettingDefinition ReturnRamWaitMinutes = new(
        "maintenance.retour.attente-ram", SettingGroups.Operations, "Maintenance : attente de RAM pour un retour",
        "VM qui ne tient pas encore sur le nœud revenu (RAM pas encore libérée) : son retour est réessayé seul pendant ce délai, puis elle reste où elle est. 0 : aucun essai.",
        SettingType.Integer, "5", Min: 0, Max: 60, Unit: "min", Order: 223);

    public static readonly SettingDefinition ReturnRamRetrySeconds = new(
        "maintenance.retour.reessai-ram", SettingGroups.Operations, "Maintenance : temps entre deux essais d'un retour",
        "Temps entre deux relectures de la RAM du nœud pour une VM qui n'a pas encore pu revenir.",
        SettingType.Integer, "30", Min: 5, Max: 600, Unit: "s", Order: 224);

    public static readonly SettingDefinition ReturnHintPingMinutes = new(
        "maintenance.retour.conseil-ping", SettingGroups.Operations, "Maintenance : conseil sans ping",
        "Temps sans réponse au ping, depuis le début du retour, avant de conseiller de vérifier l'alimentation et les câbles réseau du nœud.",
        SettingType.Integer, "8", Min: 1, Max: 120, Unit: "min", Order: 222);

    public static readonly SettingDefinition ReturnHintSshMinutes = new(
        "maintenance.retour.conseil-ssh", SettingGroups.Operations, "Maintenance : conseil sans SSH",
        "Temps sans SSH après la réponse au ping avant de proposer l'IPMI du nœud.",
        SettingType.Integer, "3", Min: 1, Max: 120, Unit: "min", Order: 222);

    public static readonly SettingDefinition ReturnHintProxmoxMinutes = new(
        "maintenance.retour.conseil-proxmox", SettingGroups.Operations, "Maintenance : conseil sans Proxmox",
        "Temps sans les services Proxmox après le retour du SSH avant de proposer le shell du nœud.",
        SettingType.Integer, "3", Min: 1, Max: 120, Unit: "min", Order: 222);

    public static readonly SettingDefinition StopProofFailures = new(
        "maintenance.arret.echecs-preuve", SettingGroups.Operations, "Maintenance : essais sans réponse qui prouvent l'arrêt",
        "Pings ou connexions de suite sans réponse qui prouvent qu'un nœud est arrêté ; une réponse remet le compte à zéro.",
        SettingType.Integer, "2", Min: 2, Max: 10, Unit: "essais", Order: 223);

    public static readonly SettingDefinition TaskLogLines = new(
        "maintenance.tache.lignes-journal", SettingGroups.Operations, "Maintenance : lignes lues du journal d'une tâche",
        "Lignes du journal d'une tâche Proxmox arrêtée relues pour savoir si la cible a été nettoyée.",
        SettingType.Integer, "500", Min: 50, Max: 5000, Unit: "lignes", Order: 224);

    public static readonly SettingDefinition ScreenSeconds = new(
        "maintenance.ecran.intervalle", SettingGroups.Operations, "Maintenance : intervalle des captures d'écran",
        "Temps entre deux captures de l'écran du serveur par son IPMI (iDRAC) pendant l'arrêt et le retour d'un nœud.",
        SettingType.Integer, "15", Min: 5, Max: 300, Unit: "s", Order: 223);

    public static readonly SettingDefinition CephHealthyMinutes = new(
        "maintenance.ceph.delai", SettingGroups.Operations, "Maintenance : délai pour retrouver Ceph sain",
        "Temps laissé à Ceph pour revenir active+clean avant de retirer noout.",
        SettingType.Integer, "30", Min: 1, Max: 240, Unit: "min", Order: 230);

    public static readonly SettingDefinition CorosyncCheckSeconds = new(
        "maintenance.corosync.verification", SettingGroups.Operations, "Liens corosync : attente du quorum après chaque nœud",
        "Après le changement d'un lien corosync sur un nœud, temps laissé au quorum pour revenir comme avant ; au-delà, retour arrière automatique.",
        SettingType.Integer, "30", Min: 10, Max: 300, Unit: "s", Order: 231);

    public static readonly SettingDefinition GuardPollSeconds = new(
        "maintenance.garde.intervalle", SettingGroups.Operations, "Maintenance : intervalle de la garde quorum / Ceph",
        "Intervalle de relecture du quorum et de Ceph par la garde.",
        SettingType.Integer, "30", Min: 1, Max: 600, Unit: "s", Order: 232);

    public static readonly SettingDefinition GuardMaxWaitSeconds = new(
        "maintenance.garde.attente-max", SettingGroups.Operations, "Maintenance : attente maximale de la garde quorum / Ceph",
        "Temps laissé au cluster pour revenir à la normale, puis la garde prévient et attend. 0 : aussitôt.",
        SettingType.Integer, "1800", Min: 0, Max: 14400, Unit: "s", Order: 234);

    public static readonly SettingDefinition GuardMaxWorsened = new(
        "maintenance.garde.aggravations", SettingGroups.Operations, "Maintenance : aggravations avant de demander",
        "Aggravations (santé, OSD, PG, objets) après lesquelles la garde cesse d'attendre.",
        SettingType.Integer, "2", Min: 1, Max: 20, Unit: "fois", Order: 236);

    /// <summary>Ceph unreadable during a maintenance: read again this many times before the question, never taken for "no Ceph".</summary>
    public static readonly SettingDefinition CephReadAttempts = new(
        "maintenance.ceph.lectures", SettingGroups.Operations, "Maintenance : lectures de Ceph avant de demander",
        "Ceph illisible est relu ce nombre de fois ; ensuite, on vous demande.",
        SettingType.Integer, "3", Min: 1, Max: 10, Unit: "lectures", Order: 237);

    public static readonly SettingDefinition CephReadRetrySeconds = new(
        "maintenance.ceph.relecture", SettingGroups.Operations, "Maintenance : intervalle des relectures de Ceph",
        "Temps entre deux lectures de Ceph illisible.",
        SettingType.Integer, "20", Min: 1, Max: 300, Unit: "s", Order: 238);

    public static readonly SettingDefinition HaMoveMinutes = new(
        "maintenance.ha.delai", SettingGroups.Operations, "Maintenance : attente d'une migration menée par la HA",
        "Temps laissé à une migration menée par la HA avant que l'étape échoue.",
        SettingType.Integer, "30", Min: 1, Max: 240, Unit: "min", Order: 240);

    /// <summary>
    ///     Attempts of a migration during the evacuation of a node (same rule as stopping VMs): a failed task is relaunched,
    ///     except for a certain refusal (incompatible storage, snapshot); after the last one, the three-choice question.
    /// </summary>
    public static readonly SettingDefinition MigrationAttempts = new(
        "maintenance.migration.essais", SettingGroups.Operations, "Maintenance : essais d'une migration",
        "Une migration en échec est relancée, sauf refus certain (stockage, snapshot) ; ensuite, on vous demande.",
        SettingType.Integer, "3", Min: 2, Max: 10, Unit: "essais", Order: 242);

    /// <summary>
    ///     VM locked by a backup at migration time: the migration waits for the end of the backup, same
    ///     target, at most this delay; then it is attempted (and follows the attempts, then the question).
    /// </summary>
    public static readonly SettingDefinition BackupLockWaitMinutes = new(
        "maintenance.migration.attente-sauvegarde", SettingGroups.Operations, "Maintenance : attente d'une sauvegarde avant migration",
        "Sauvegarde en cours sur le nœud aux vérifications de départ, ou VM verrouillée par une sauvegarde pendant l'évacuation : la maintenance attend sa fin (même cible) jusqu'à ce délai, puis poursuit.",
        SettingType.Integer, "30", Min: 1, Max: 240, Unit: "min", Order: 243);

    /// <summary>After each migration: time given to the VM to be seen running on its new node, before calling it silent.</summary>
    public static readonly SettingDefinition AfterMoveWaitSeconds = new(
        "maintenance.migration.verification", SettingGroups.Operations, "Maintenance : attente de la VM après une migration",
        "Après chaque migration d'une VM en marche, temps laissé à la VM pour être vue en marche sur son nouveau nœud ; au-delà, l'étape l'avertit et le bilan la nomme. 0 : un seul essai.",
        SettingType.Integer, "30", Min: 0, Max: 600, Unit: "s", Order: 244);

    /// <summary>Migrations with local disks run at the same time from a drained node: proposed value, which drops one step at each failure.</summary>
    public static readonly SettingDefinition LocalDiskParallelism = new(
        "maintenance.migration.disques-locaux-parallele", SettingGroups.Operations, "Maintenance : migrations à disques locaux en parallèle (max)",
        "Au départ, autant de migrations à disques locaux en même temps ; un de moins à chaque échec dû à la charge, jusqu'à 1.",
        SettingType.Integer, "3", Min: 1, Max: 8, Unit: "migrations", Order: 243);

    public static readonly SettingDefinition SimulationParallelism = new(
        "maintenance.test.serveurs-paralleles", SettingGroups.Operations, "Maintenance : serveurs relus ensemble au test du cluster",
        "« Tester sans rien changer » sur tout le cluster : autant de serveurs relus en même temps (lectures seules).",
        SettingType.Integer, "4", Min: 1, Max: 16, Unit: "serveurs", Order: 243);

    public static readonly SettingDefinition StuckGuestNames = new(
        "maintenance.verifications.vm-nommees", SettingGroups.Operations, "Maintenance : VM nommées par raison",
        "Noms de VM non migrables cités par raison dans l'assistant de maintenance ; « (+N) » compte les autres.",
        SettingType.Integer, "3", Min: 1, Max: 50, Unit: "VM", Order: 245);

    /// <summary>
    ///     Attempts to shut down a VM during maintenance: clean shutdowns, the last one forced; still running, the step asks
    ///     a person to stop it (validated on its own as soon as the VM is seen stopped).
    /// </summary>
    public static readonly SettingDefinition ShutdownAttempts = new(
        "maintenance.arret-vm.essais", SettingGroups.Operations, "Maintenance : essais pour éteindre une VM",
        "Arrêts propres, le dernier forcé ; la VM tourne encore, on vous demande de l'arrêter.",
        SettingType.Integer, "3", Min: 2, Max: 10, Unit: "essais", Order: 249);

    /// <summary>A Windows VM that does not stop is often installing updates; waited for before forcing it.</summary>
    public static readonly SettingDefinition WindowsStopWaitMinutes = new(
        "maintenance.arret-vm.attente-windows", SettingGroups.Operations, "Maintenance : attente d'une VM Windows avant de forcer",
        "VM Windows toujours en marche avant l'arrêt forcé : elle peut installer des mises à jour ; attente jusqu'à ce délai qu'elle s'arrête seule. 0 : pas d'attente.",
        SettingType.Integer, "30", Min: 0, Max: 180, Unit: "min", Order: 249);

    /// <summary>VMs on local disk, maintenance of all nodes: migrated by default up to this total of local disks, shut down beyond.</summary>
    public static readonly SettingDefinition LocalDiskMigrateMaxGb = new(
        "maintenance.disques-locaux.migrer-jusqu-a", SettingGroups.Operations, "Maintenance : migrer les disques locaux jusqu'à",
        "Tous les nœuds : une VM sur disque local est migrée par défaut jusqu'à ce total de disques locaux, laissée et éteinte au-delà.",
        SettingType.Integer, "100", Min: 0, Max: 100000, Unit: "Go", Order: 248);

    /// <summary>Estimated throughput of a copy of local disks: the duration displayed next to a VM migrated with its local disks.</summary>
    public static readonly SettingDefinition LocalDiskMBps = new(
        "maintenance.disques-locaux.debit", SettingGroups.Operations, "Maintenance : débit estimé des disques locaux",
        "Débit retenu pour estimer la durée d'une migration avec ses disques locaux, affichée dans l'assistant de maintenance.",
        SettingType.Integer, "100", Min: 1, Max: 10000, Unit: "Mo/s", Order: 248);

    /// <summary>Lines shown of a package changelog, read through the Proxmox API (apt/changelog).</summary>
    public static readonly SettingDefinition ChangelogLines = new(
        "maintenance.paquets.journal-lignes", SettingGroups.Operations, "Maintenance : lignes du journal d'un paquet",
        "Lignes au plus de la dernière entrée du journal des changements d'un paquet, montrées d'un clic dans les mises à jour.",
        SettingType.Integer, "30", Min: 5, Max: 200, Unit: "lignes", Order: 248);

    /// <summary>
    ///     RAM ceiling of the hosts receiving the VMs of a maintenance or an evacuation: for the duration of the work, it may exceed
    ///     the Health threshold (95% by default, as long as it does not overflow and it is stated). Never below the datacenter's Health
    ///     threshold, never above its critical one.
    /// </summary>
    public static readonly SettingDefinition RamCeilingPercent = new(
        "maintenance.ram.plafond", SettingGroups.Operations, "Maintenance : RAM au plus sur les nœuds qui reçoivent",
        "RAM utilisée au plus sur un nœud qui reçoit les VM d'une maintenance ou d'une évacuation ; peut dépasser le seuil de la Santé le temps des travaux, jamais le critique du datacenter.",
        SettingType.Integer, "95", Min: 50, Max: 100, Unit: "%", Public: true, Order: 246);

    /// <summary>
    ///     Ceiling beyond which we ask: a VM that the plan does not place under <see cref="RamCeilingPercent" /> is attempted
    ///     when its turn comes, on the RAM read again; a node that keeps it under this ceiling receives it, otherwise the question
    ///     ("Leave it to HA", "Migrate anyway", "Shut down"). Distinct from the plan's ceiling: that one estimates, this one decides at
    ///     migration time.
    /// </summary>
    public static readonly SettingDefinition AskCeilingPercent = new(
        "maintenance.ram.plafond-question", SettingGroups.Operations, "Maintenance : RAM au-delà de laquelle on vous demande",
        "Une VM que le plan ne place pas est tentée quand vient son tour, sur la RAM relue : un nœud qui la tient sous ce plafond la reçoit ; sinon, on vous demande (sans réponse : la HA, ou le choix de la demande).",
        SettingType.Integer, "95", Min: 50, Max: 100, Unit: "%", Order: 246);

    /// <summary>
    ///     Safeguard (99% by default, with a message saying the maintenance had to stop): no migration
    ///     of a maintenance starts if it would put the destination node beyond it, even on "Try anyway" or "Move anyway".
    ///     Above <see cref="AskCeilingPercent" />: between the two we ask, beyond we stop beforehand.
    /// </summary>
    public static readonly SettingDefinition RamGuardPercent = new(
        "maintenance.ram.garde-fou", SettingGroups.Operations, "Maintenance : garde-fou de RAM, jamais dépassé",
        "Aucune migration d'une maintenance ne part si elle mettait le nœud d'arrivée au-delà, même sur « Essayer quand même » : {app} s'arrête avant, le dit dans l'étape et l'audit, et redemande pour cette VM.",
        SettingType.Integer, "99", Min: 50, Max: 100, Unit: "%", Order: 246);

    /// <summary>
    ///     Wait for an answer to the question asked for a VM that does not fit under <see cref="AskCeilingPercent" />: beyond it, the
    ///     default choice is kept and audited (HA, outside HA the choice of the request); the following VMs of the same step then take
    ///     theirs without waiting again.
    /// </summary>
    public static readonly SettingDefinition QuestionWaitMinutes = new(
        "maintenance.question.attente", SettingGroups.Operations, "Maintenance : attente d'une réponse par VM",
        "Attente d'une réponse à la question posée pour une VM qui ne tient pas sous le plafond ; au-delà, le choix par défaut est retenu et audité (la HA, sinon le choix de la demande), aussi pour les VM suivantes.",
        SettingType.Integer, "15", Min: 1, Max: 1440, Unit: "min", Order: 246);

    /// <summary>
    ///     Migration constraints of the VMs (one read per VM) kept between two recomputations of the maintenance preview: excluding a
    ///     host recomputes the plan without rereading everything; the launch always reads again.
    /// </summary>
    public static readonly SettingDefinition PreviewReuseSeconds = new(
        "maintenance.apercu.garde", SettingGroups.Operations, "Maintenance : lectures gardées entre deux aperçus",
        "Contraintes de migration des VM gardées pour recalculer l'aperçu (nœud exclu) sans tout relire ; le lancement relit toujours.",
        SettingType.Integer, "60", Min: 0, Max: 600, Unit: "s", Order: 247);

    /// <summary>
    ///     Assistant refused for a temporary reason (backup running, another maintenance of the cluster): it rereads on its own at this rate, and
    ///     "Run" is enabled as soon as it ends.
    /// </summary>
    public static readonly SettingDefinition WizardRecheckSeconds = new(
        "maintenance.apercu.relecture", SettingGroups.Operations, "Maintenance : relecture d'un refus passager",
        "Assistant refusé par une sauvegarde en cours ou une autre maintenance : il se relit seul à ce rythme, « Lancer » s'active dès la fin.",
        SettingType.Integer, "15", Min: 5, Max: 300, Unit: "s", Order: 247);

    public static readonly SettingDefinition UpgradeMinutes = new(
        "maintenance.mise-a-jour.delai", SettingGroups.Operations, "Maintenance : durée maximale de la mise à jour",
        "Durée maximale de la mise à jour d'un nœud, puis action manuelle.",
        SettingType.Integer, "60", Min: 5, Max: 480, Unit: "min", Public: true, Order: 250);

    /// <summary>Repositories unreachable before any installation, the update is relaunched (nothing changed on the node).</summary>
    public static readonly SettingDefinition UpgradeAttempts = new(
        "maintenance.mise-a-jour.essais", SettingGroups.Operations, "Maintenance : essais d'une mise à jour aux dépôts injoignables",
        "Dépôts injoignables (miroir, DNS) avant toute installation : la mise à jour est relancée autant de fois, espacées de plus en plus ; un paquet cassé n'est jamais relancé.",
        SettingType.Integer, "3", Min: 1, Max: 10, Unit: "essais", Order: 251);

    public static readonly SettingDefinition UpgradeRetrySeconds = new(
        "maintenance.mise-a-jour.reessai", SettingGroups.Operations, "Maintenance : attente avant un nouvel essai de mise à jour",
        "Attente avant le 2ᵉ essai d'une mise à jour aux dépôts injoignables, doublée à chaque essai suivant.",
        SettingType.Integer, "60", Min: 5, Max: 1800, Unit: "s", Order: 252);

    public static readonly SettingDefinition ConsoleSilenceSeconds = new(
        "maintenance.console.silence", SettingGroups.Operations, "Maintenance : silence de la console avant arrêt",
        "Console muette pendant ce temps : session fermée, étape en action manuelle.",
        SettingType.Integer, "600", Min: 30, Max: 3600, Unit: "s", Order: 260);

    public static readonly SettingDefinition SshConnectSeconds = new(
        "maintenance.ssh.connexion", SettingGroups.Operations, "Maintenance : délai de connexion SSH à un nœud",
        "Délai de connexion de la clé SSH de maintenance à un nœud ; au-delà, l'étape passe en action manuelle.",
        SettingType.Integer, "15", Min: 3, Max: 120, Unit: "s", Order: 265);

    public static readonly SettingDefinition SshKeepAliveSeconds = new(
        "maintenance.ssh.keepalive", SettingGroups.Operations, "Maintenance : keepalive SSH",
        "Signal envoyé au nœud pendant une longue commande SSH, pour qu'un pare-feu ne coupe pas. 0 : aucun.",
        SettingType.Integer, "30", Min: 0, Max: 600, Unit: "s", Order: 265);

    public static readonly SettingDefinition SshHaMinutes = new(
        "maintenance.ssh.ha-delai", SettingGroups.Operations, "Maintenance : attente de la maintenance HA",
        "Délai pour voir l'agent HA du nœud dans son nouvel état après ha-manager ; sinon, action manuelle.",
        SettingType.Integer, "10", Min: 1, Max: 120, Unit: "min", Order: 266);

    public static readonly SettingDefinition CertificateRenewMinutes = new(
        "maintenance.certificats.delai", SettingGroups.Operations, "Certificats : attente du nouveau certificat",
        "Temps laissé à un nœud pour présenter son certificat renouvelé (interface rechargée) ; au-delà, l'étape échoue.",
        SettingType.Integer, "5", Min: 1, Max: 60, Unit: "min", Order: 267);

    public static readonly SettingDefinition CertificateRenewDays = new(
        "maintenance.certificats.jours", SettingGroups.Operations, "Certificats : renouveler à moins de",
        "Cluster › Renouveler les certificats : seuls ceux qui expirent dans moins de ce nombre de jours sont renouvelés (au plus 30, seuil d'ACME).",
        SettingType.Integer, "30", Min: 1, Max: 30, Unit: "jours", Order: 268);

    public static readonly SettingDefinition SemaphoreProject = new(
        "maintenance.semaphore.projet", SettingGroups.Operations, "Maintenance : projet Semaphore",
        "Projet Semaphore du template de mise à jour d'un nœud (0 : non proposé).",
        SettingType.Integer, "0", Min: 0, Max: 1000000, Order: 270);

    public static readonly SettingDefinition SemaphoreTemplate = new(
        "maintenance.semaphore.template", SettingGroups.Operations, "Maintenance : template Semaphore « mise à jour d'un nœud »",
        "Template lancé pour mettre à jour un nœud (0 : non réglé). Le nom du nœud passe par la variable ci-dessous.",
        SettingType.Integer, "0", Min: 0, Max: 1000000, Order: 280);

    public static readonly SettingDefinition SemaphoreNodeVariable = new(
        "maintenance.semaphore.variable", SettingGroups.Operations, "Maintenance : variable Semaphore du nœud",
        "Variable extra (extra_vars) qui porte le nom du nœud.",
        SettingType.Text, "pve_node", Max: 64, Order: 290);

    public static readonly SettingDefinition ScheduleMaxDays = new(
        "maintenance.programmation.jours", SettingGroups.Operations, "Maintenance : programmation au plus tard",
        "Jours à l'avance au plus pour programmer une maintenance ou une évacuation.",
        SettingType.Integer, "30", Min: 1, Max: 365, Unit: "jours", Public: true, Order: 295);

    /// <summary>Planned duration of a scheduled maintenance, crossed with the backups of its VMs.</summary>
    public static readonly SettingDefinition ScheduleWindowHours = new(
        "maintenance.programmation.duree", SettingGroups.Operations, "Maintenance : durée prévue d'une programmation",
        "En programmant, une sauvegarde des VM du nœud qui passe dans ce délai après l'heure choisie est signalée, avec la première heure libre.",
        SettingType.Integer, "2", Min: 1, Max: 12, Unit: "h", Public: true, Order: 295);

    public static readonly SettingDefinition ScheduleDefaultHour = new(
        "maintenance.programmation.heure", SettingGroups.Operations, "Maintenance : heure proposée pour « Plus tard »",
        "Heure de nuit proposée d'office pour programmer une maintenance ou une évacuation (la prochaine à venir).",
        SettingType.Integer, "1", Min: 0, Max: 23, Unit: "h", Public: true, Order: 295);

    public static readonly SettingDefinition ScheduleCheckSeconds = new(
        "maintenance.programmation.intervalle", SettingGroups.Operations, "Maintenance : vérification des programmations",
        "Temps entre deux recherches des maintenances programmées dont l'heure est venue.",
        SettingType.Integer, "30", Min: 10, Max: 600, Unit: "s", Order: 296);

    public static readonly SettingDefinition ScheduleMaxLateMinutes = new(
        "maintenance.programmation.retard-max", SettingGroups.Operations, "Maintenance : retard maximal d'une programmation",
        "Au-delà de ce retard (API arrêtée à l'heure dite…), la programmation n'est pas lancée : « heure dépassée ».",
        SettingType.Integer, "30", Min: 1, Max: 1440, Unit: "min", Order: 297);

    /// <summary>A schedule refused for a temporary reason is retried during this delay before the refusal.</summary>
    public static readonly SettingDefinition ScheduleRetryMinutes = new(
        "maintenance.programmation.reessai-fenetre", SettingGroups.Operations, "Maintenance : essais d'une programmation refusée",
        "À l'heure dite, un refus passager (sauvegarde en cours, autre maintenance) n'annule pas la programmation : nouvel essai pendant ce délai, refus ensuite. 0 : aucun essai.",
        SettingType.Integer, "60", Min: 0, Max: 720, Unit: "min", Order: 297);

    public static readonly SettingDefinition ScheduleRetryEveryMinutes = new(
        "maintenance.programmation.reessai-pas", SettingGroups.Operations, "Maintenance : temps entre deux essais d'une programmation",
        "Temps entre deux essais d'une maintenance programmée refusée pour une raison passagère.",
        SettingType.Integer, "5", Min: 1, Max: 60, Unit: "min", Order: 297);

    public static readonly SettingDefinition ScheduleDoneKeepDays = new(
        "maintenance.programmation.faites-jours", SettingGroups.Operations, "Maintenance : garder une programmation faite",
        "Une maintenance programmée déjà lancée reste « Faite » dans le Planificateur d'actions pendant ce délai, puis elle est effacée.",
        SettingType.Integer, "30", Min: 1, Max: 365, Unit: "jours", Order: 297);

    public static readonly SettingDefinition PauseBackups = new(
        "maintenance.sauvegardes.pause", SettingGroups.Operations, "Maintenance : sauvegardes en pause",
        "Les sauvegardes limitées au nœud qui doivent passer bientôt sont désactivées à « Préparer », réactivées à « Contrôler » ; celles de tout le cluster sont annoncées.",
        SettingType.Boolean, "true", Order: 298);

    public static readonly SettingDefinition PauseBackupsHours = new(
        "maintenance.sauvegardes.horizon", SettingGroups.Operations, "Maintenance : sauvegardes prévues dans les",
        "Une sauvegarde est mise en pause si son prochain passage tombe dans ce délai après le début de la maintenance.",
        SettingType.Integer, "12", Min: 1, Max: 72, Unit: "h", Order: 299);

    /// <summary>noout not removed (Ceph busy when the node comes back): retried before asking.</summary>
    public static readonly SettingDefinition NooutUnsetAttempts = new(
        "maintenance.noout.essais", SettingGroups.Operations, "Maintenance : essais pour retirer noout",
        "noout refusé au retrait (Ceph occupé au retour du nœud) : autant d'essais, espacés de plus en plus, avant l'action manuelle.",
        SettingType.Integer, "3", Min: 1, Max: 10, Unit: "essais", Order: 299);

    public static readonly SettingDefinition NooutUnsetRetrySeconds = new(
        "maintenance.noout.reessai", SettingGroups.Operations, "Maintenance : attente avant un nouvel essai de noout",
        "Attente avant le 2ᵉ essai de retrait de noout, doublée à chaque essai suivant.",
        SettingType.Integer, "20", Min: 5, Max: 600, Unit: "s", Order: 299);

    /// <summary>MON_CLOCK_SKEW just after the restart, the clock settles on its own in 1 to 2 min.</summary>
    public static readonly SettingDefinition CephClockSkewMinutes = new(
        "maintenance.ceph.attente-horloge", SettingGroups.Operations, "Maintenance : attente du recalage de l'horloge",
        "Après le redémarrage, l'alerte Ceph MON_CLOCK_SKEW seule est attendue sans question pendant ce délai (l'horloge se cale en 1 à 2 min), puis la question est posée. 0 : question tout de suite.",
        SettingType.Integer, "5", Min: 0, Max: 30, Unit: "min", Order: 299);

    /// <summary>Backup of the host just before its update, only when it is useful.</summary>
    public static readonly SettingDefinition HostBackupBeforeUpdate = new(
        "maintenance.sauvegarde-hote.actif", SettingGroups.Operations, "Maintenance : sauvegarder l'hôte avant la mise à jour",
        "Étape « Sauvegarder l'hôte » avant « Mettre à jour » : copie de la configuration du nœud vers le PBS, seulement s'il y a des paquets, si la sauvegarde de l'hôte est réglée et sans copie récente. Désactivé : l'étape n'est plus proposée.",
        SettingType.Boolean, "true", Order: 299);

    public static readonly SettingDefinition HostBackupFreshHours = new(
        "maintenance.sauvegarde-hote.recente", SettingGroups.Operations, "Maintenance : copie de l'hôte assez récente",
        "Une copie de l'hôte plus récente que ce délai rend l'étape « Sauvegarder l'hôte » non nécessaire.",
        SettingType.Integer, "24", Min: 1, Max: 168, Unit: "h", Order: 299);

    // ------------------------------------------------------------------ Node optimizations (maintenance SSH key)

    public static readonly SettingDefinition DefaultGovernor = new(
        "optimisations.governor.defaut", SettingGroups.Operations, "Optimisations : governor CPU proposé",
        "Governor CPU proposé pour chaque nœud et attendu par la Santé (« performance » : fréquence max).",
        SettingType.Choice, NodeTuningRules.Performance,
        Choices:
        [
            new SettingChoice(NodeTuningRules.Performance, "performance"), new SettingChoice("schedutil", "schedutil"),
            new SettingChoice("ondemand", "ondemand"), new SettingChoice("conservative", "conservative"), new SettingChoice("powersave", "powersave")
        ],
        Order: 300);

    public static readonly SettingDefinition MajorValidateMinutes = new(
        "maintenance.montee.validite", SettingGroups.Operations, "Montée de version : validité de « Valider »",
        "Durée pendant laquelle « Valider » d'un nœud permet « Lancer » la montée de version majeure ; au-delà, « Valider » est à refaire.",
        SettingType.Integer, "30", Min: 5, Max: 240, Unit: "min", Order: 100);

    public static readonly SettingDefinition MajorUpgradeMinutes = new(
        "maintenance.montee.duree", SettingGroups.Operations, "Montée de version : attente d'apt",
        "Attente au plus de la montée de version majeure d'un nœud (dist-upgrade) ; au-delà, l'étape demande une action à la main (apt n'est jamais coupé).",
        SettingType.Integer, "120", Min: 20, Max: 600, Unit: "min", Order: 100);
}
