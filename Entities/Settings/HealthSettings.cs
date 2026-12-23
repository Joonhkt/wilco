using Entities.Models;
using Entities.Services;

namespace Entities.Settings;

/// <summary>
///     Health: when the checks run (at startup, then every N hours; never when the page opens), history,
///     reporting of new critical points, basis of the N+1 computation and thresholds of the main checks (docs/sante.md).
/// </summary>
public static class HealthSettings
{
    public static readonly SettingDefinition IntervalHours = new(
        "sante.intervalle", SettingGroups.Health, "Intervalle des vérifications automatiques",
        "Intervalle des vérifications automatiques de la Santé.",
        SettingType.Integer, "24", Min: 1, Max: 168, Unit: "h", Order: 10);

    // Server local time (like the host backup). Empty (database): only the interval; a given time also aligns the
    // cycle on it.
    public static readonly SettingDefinition CheckTime = new(
        "sante.heure", SettingGroups.Health, "Heure de la vérification",
        "Heure d'une vérification complète chaque jour, au format HH:MM (heure du serveur de {app}). Vide : seulement à l'intervalle des vérifications automatiques.",
        SettingType.Text, "", Max: 5, Order: 15);

    // Configuration key: integration tests (and an environment that would want it) turn off the startup check. Read at
    // startup only: a change applies at the next API restart.
    public static readonly SettingDefinition RunOnStartup = new(
        "sante.au-demarrage", SettingGroups.Health, "Vérifier au démarrage",
        "Lance les vérifications dès le démarrage de l'API, et celles d'un datacenter ou d'un PBS dès son ajout. Désactivé : le dernier résultat reste affiché.",
        SettingType.Boolean, "true", RequiresRestart: true, Order: 20);

    public static readonly SettingDefinition HistoryRuns = new(
        "sante.historique", SettingGroups.Health, "Vérifications gardées dans l'historique",
        "Exécutions de la Santé gardées en base (historique).",
        SettingType.Integer, "50", Min: 1, Max: 1000, Unit: "exécutions", Order: 30);

    // Public: read by the Health page (summary view and list view).
    public static readonly SettingDefinition PriorityPoints = new(
        "sante.affichage.a-traiter", SettingGroups.Health, "Points « À traiter d'abord »",
        "Points repris sous « À traiter d'abord » dans la vue synthèse, les plus graves d'abord.",
        SettingType.Integer, "3", Min: 1, Max: 20, Unit: "points", Public: true, Order: 32);

    public static readonly SettingDefinition VisibleItems = new(
        "sante.affichage.pastilles", SettingGroups.Health, "Pastilles visibles par point",
        "Éléments montrés en pastilles sous un point de la vue liste ; au-delà, une pastille « +N ».",
        SettingType.Integer, "3", Min: 1, Max: 50, Unit: "pastilles", Public: true, Order: 34);

    public static readonly SettingDefinition NotifyNewCritical = new(
        "sante.notifications.critiques", SettingGroups.Health, "Signaler les nouveaux points critiques",
        "Mail aux destinataires de la messagerie et message Teams pour chaque nouveau point critique de la Santé.",
        SettingType.Boolean, "false", Order: 40);

    public static readonly SettingDefinition SafeFixesAuto = new(
        "sante.gestes-surs", SettingGroups.Health, "Gestes sûrs faits seuls",
        "Les gestes sûrs et réversibles (relancer une réplication, un job PBS, un nettoyage) ne partent seuls qu'en Test, avec un compte rendu (notification et journal) ; en Production, ils se lancent depuis Santé. Les suppressions restent toujours cochées à la main.",
        SettingType.Boolean, "true", Order: 42);

    public static readonly SettingDefinition SafeFixesWindowHours = new(
        "sante.gestes-surs.fenetre", SettingGroups.Health, "Fenêtre des gestes sûrs",
        "Un geste sûr fait seul ne repart pas sur le même point avant ce délai.",
        SettingType.Integer, "24", Min: 1, Max: 168, Unit: "h", Order: 44);

    public const string CapacityBasisUsed = "utilisee";
    public const string CapacityBasisConfigured = "configuree";

    public static readonly SettingDefinition CapacityBasis = new(
        "sante.n1.base", SettingGroups.Health, "Base du calcul N+1",
        "RAM prise pour le calcul N+1 : empreinte des VM sur l'hôte (RAM allouée, ce qui arrive sur la cible) ou RAM utilisée vue de l'invité.",
        SettingType.Choice, CapacityBasisConfigured,
        Choices: [new SettingChoice(CapacityBasisConfigured, "Empreinte sur l'hôte"), new SettingChoice(CapacityBasisUsed, "RAM utilisée")], Order: 50);

    public static readonly SettingDefinition StorageWarningPercent = new(
        "sante.seuils.stockage-avertissement", SettingGroups.Health, "Stockage rempli : avertissement",
        "Occupation d'un stockage Proxmox ou d'un datastore PBS à partir de laquelle la Santé avertit.",
        SettingType.Integer, "85", Min: 50, Max: 99, Unit: "%", Order: 100);

    public static readonly SettingDefinition StorageCriticalPercent = new(
        "sante.seuils.stockage-critique", SettingGroups.Health, "Stockage rempli : critique",
        "Occupation à partir de laquelle le point devient critique (au moins le seuil d'avertissement).",
        SettingType.Integer, "95", Min: 50, Max: 100, Unit: "%", Order: 110);

    // Single threshold: Health warns at this threshold and placements (maintenance, evacuation, migration, rebalancing) never
    // exceed it; a datacenter can have its own (datacenter form, RamThresholdRules).
    public static readonly SettingDefinition NodeRamPercent = new(
        "sante.seuils.ram-noeud", SettingGroups.Health, "RAM d'un nœud : avertissement",
        "RAM utilisée d'un nœud qui fait avertir la Santé ; aucun placement durable ne la dépasse (la maintenance a son plafond). Réglable par datacenter.",
        SettingType.Integer, "80", Min: 50, Max: 100, Unit: "%", Public: true, Order: 120);

    public static readonly SettingDefinition NodeRamCriticalPercent = new(
        "sante.seuils.ram-noeud-critique", SettingGroups.Health, "RAM d'un nœud : critique",
        "RAM utilisée d'un nœud critique pour la Santé (au moins l'avertissement). Réglable par datacenter.",
        SettingType.Integer, "95", Min: 50, Max: 100, Unit: "%", Public: true, Order: 121);

    public static readonly SettingDefinition NodeRamAssignedPercent = new(
        "sante.seuils.ram-attribuee", SettingGroups.Health, "RAM attribuée d'un nœud",
        "RAM des VM en marche d'un nœud, rapportée à sa RAM physique, au-delà de laquelle la Santé avertit.",
        SettingType.Integer, "100", Min: 50, Max: 300, Unit: "%", Order: 125);

    public static readonly SettingDefinition BalloonCoefficient = new(
        "sante.ballon.coefficient", SettingGroups.Health, "RAM dynamique : coefficient du minimum proposé",
        "Mémoire minimale proposée au ballon : RAM utilisée de la VM × ce coefficient + la marge, arrondie au Go.",
        SettingType.Integer, "125", Min: 100, Max: 300, Unit: "%", Order: 126);

    public static readonly SettingDefinition BalloonMarginMb = new(
        "sante.ballon.marge", SettingGroups.Health, "RAM dynamique : marge",
        "Marge ajoutée à la RAM utilisée pour la mémoire minimale proposée et pour la RAM récupérable estimée.",
        SettingType.Integer, "512", Min: 0, Max: 8192, Unit: "Mo", Order: 127);

    public static readonly SettingDefinition BalloonNotableGb = new(
        "sante.ballon.seuil", SettingGroups.Health, "RAM non récupérable d'un nœud",
        "RAM récupérable estimée (VM sans ballon réglé) d'un nœud, au-delà de laquelle la Santé le signale.",
        SettingType.Integer, "2", Min: 1, Max: 1024, Unit: "Go", Order: 128);

    public static readonly SettingDefinition BalloonReadDelaySeconds = new(
        "sante.ballon.relecture", SettingGroups.Health, "RAM dynamique : relecture après « Récupérer maintenant »",
        "Temps laissé au ballon avant de relire la RAM donnée à la VM.",
        SettingType.Integer, "5", Min: 1, Max: 60, Unit: "s", Order: 129);

    public static readonly SettingDefinition NodeCpuPercent = new(
        "sante.seuils.cpu-noeud", SettingGroups.Health, "CPU d'un nœud",
        "Charge CPU d'un nœud à la vérification à partir de laquelle la Santé avertit.",
        SettingType.Integer, "90", Min: 50, Max: 100, Unit: "%", Order: 130);

    public static readonly SettingDefinition NodeIoWaitPercent = new(
        "sante.seuils.attente-es-noeud", SettingGroups.Health, "Attente E/S d'un nœud",
        "Attente E/S moyenne d'un nœud sur la dernière heure à partir de laquelle la Santé avertit.",
        SettingType.Integer, "20", Min: 1, Max: 100, Unit: "%", Order: 131);

    public static readonly SettingDefinition NodeSwapPercent = new(
        "sante.seuils.swap-noeud", SettingGroups.Health, "Swap d'un nœud",
        "Part du swap d'un nœud utilisée à partir de laquelle la Santé avertit (un nœud qui swappe ralentit toutes ses VM).",
        SettingType.Integer, "20", Min: 1, Max: 100, Unit: "%", Order: 132);

    // Peaks of the period: read in the histories already kept in the background for the "max 24 h" (no extra read from Proxmox, which
    // keeps 35 h of history at this precision).
    public static readonly SettingDefinition NodePeakEnabled = new(
        "sante.pics.actif", SettingGroups.Health, "Pics des nœuds sur la période",
        "Signale un nœud dont le CPU, la RAM ou le disque système a dépassé son seuil sur la période.",
        SettingType.Boolean, "true", Order: 132);

    public static readonly SettingDefinition NodePeakCpuPercent = new(
        "sante.pics.cpu", SettingGroups.Health, "Pic de CPU d'un nœud",
        "Charge CPU qui, atteinte une fois sur la période, remonte en alerte.",
        SettingType.Integer, "90", Min: 50, Max: 100, Unit: "%", Order: 133);

    public static readonly SettingDefinition NodePeakRamPercent = new(
        "sante.pics.ram", SettingGroups.Health, "Pic de RAM d'un nœud",
        "RAM utilisée qui, atteinte une fois sur la période, remonte en alerte.",
        SettingType.Integer, "90", Min: 50, Max: 100, Unit: "%", Order: 134);

    public static readonly SettingDefinition NodePeakDiskPercent = new(
        "sante.pics.disque", SettingGroups.Health, "Pic du disque système d'un nœud",
        "Occupation du disque système qui, atteinte une fois sur la période, remonte en alerte.",
        SettingType.Integer, "90", Min: 50, Max: 100, Unit: "%", Order: 135);

    public static readonly SettingDefinition NodePeakHours = new(
        "sante.pics.periode", SettingGroups.Health, "Période des pics des nœuds",
        "Fenêtre de recherche des pics, comptée depuis la vérification (Proxmox garde 35 h à cette précision).",
        SettingType.Integer, "24", Min: 1, Max: 35, Unit: "h", Order: 136);

    public static readonly SettingDefinition RamImbalancePoints = new(
        "sante.seuils.ecart-ram", SettingGroups.Health, "Écart de RAM entre nœuds",
        "Écart entre le nœud le plus et le moins chargé au-delà duquel un rééquilibrage est proposé (information).",
        SettingType.Integer, "10", Min: 1, Max: 100, Unit: "points", Order: 140);

    // Overallocation of a node (Capacity and N+1 report): orange at the warning threshold (and a remark in the report), red at the critical one.
    public static readonly SettingDefinition CpuOvercommitWarning = new(
        "sante.seuils.surallocation-cpu-avertissement", SettingGroups.Health, "Surallocation CPU : avertissement",
        "vCPU des VM en marche par cœur physique d'un nœud à partir desquels le rapport de capacité passe à l'orange.",
        SettingType.Decimal, "4", Min: 1, Max: 64, Unit: "×", Order: 141);

    public static readonly SettingDefinition CpuOvercommitCritical = new(
        "sante.seuils.surallocation-cpu-critique", SettingGroups.Health, "Surallocation CPU : critique",
        "Surallocation CPU à partir de laquelle il passe au rouge (au moins le seuil d'avertissement).",
        SettingType.Decimal, "8", Min: 1, Max: 64, Unit: "×", Order: 142);

    public static readonly SettingDefinition RamOvercommitWarning = new(
        "sante.seuils.surallocation-ram-avertissement", SettingGroups.Health, "Surallocation RAM : avertissement",
        "RAM configurée sur RAM d'un nœud qui passe le rapport de capacité en orange (1 × : tout promis).",
        SettingType.Decimal, "1", Min: 0.5, Max: 8, Unit: "×", Order: 143);

    public static readonly SettingDefinition RamOvercommitCritical = new(
        "sante.seuils.surallocation-ram-critique", SettingGroups.Health, "Surallocation RAM : critique",
        "Surallocation RAM à partir de laquelle il passe au rouge (au moins le seuil d'avertissement).",
        SettingType.Decimal, "1.5", Min: 0.5, Max: 8, Unit: "×", Order: 144);

    public static readonly SettingDefinition BackupMaxAgeDays = new(
        "sante.seuils.sauvegarde-age", SettingGroups.Health, "Âge maximal de la dernière sauvegarde",
        "Une VM en marche sans sauvegarde plus récente est signalée (hors labo et tag « nobackup »).",
        SettingType.Integer, "7", Min: 1, Max: 90, Unit: "jours", Public: true, Order: 150);

    public static readonly SettingDefinition CertificateWarningDays = new(
        "sante.seuils.certificat-avertissement", SettingGroups.Health, "Certificat d'un nœud : avertissement",
        "Jours avant l'expiration du certificat d'un nœud sous lesquels il est signalé, sur la page Santé et sur la fiche du nœud.",
        SettingType.Integer, "30", Min: 1, Max: 365, Unit: "jours", Order: 160);

    public static readonly SettingDefinition CertificateCriticalDays = new(
        "sante.seuils.certificat-critique", SettingGroups.Health, "Certificat d'un nœud : critique",
        "Jours avant l'expiration sous lesquels le point devient critique (expiré compris).",
        SettingType.Integer, "7", Min: 0, Max: 365, Unit: "jours", Order: 170);

    public static readonly SettingDefinition PbsFullSoonDays = new(
        "sante.seuils.pbs-bientot-plein", SettingGroups.Health, "PBS bientôt plein",
        "Jours avant la saturation estimée d'un datastore PBS sous lesquels la Santé avertit.",
        SettingType.Integer, "14", Min: 1, Max: 365, Unit: "jours", Order: 175);

    public static readonly SettingDefinition FailedTasksHours = new(
        "sante.seuils.taches-fenetre", SettingGroups.Health, "Tâches en échec : période regardée",
        "Période des tâches Proxmox en erreur listées (au plus « Éléments listés par point »).",
        SettingType.Integer, "24", Min: 1, Max: 168, Unit: "h", Order: 180);

    public static readonly SettingDefinition BackupListingSeconds = new(
        "sante.delai.liste-sauvegardes", SettingGroups.Health, "Délai de lecture d'un stockage de sauvegarde",
        "Temps laissé à Proxmox pour lister un stockage de sauvegarde (Santé).",
        SettingType.Integer, "120", Min: 10, Max: 900, Unit: "s", Order: 190);

    public static readonly SettingDefinition ReplicationLateHours = new(
        "sante.seuils.replication-retard", SettingGroups.Health, "Réplication en retard",
        "Une réplication pvesr active sans synchronisation réussie depuis plus longtemps est signalée.",
        SettingType.Integer, "24", Min: 1, Max: 720, Unit: "h", Order: 200);

    public static readonly SettingDefinition SysCleanJournalMb = new(
        "sante.disque-systeme.journal", SettingGroups.Health, "Journal gardé au nettoyage du disque système",
        "Taille du journal systemd gardée par « Libérer le disque système » (Santé), le reste est effacé.",
        SettingType.Integer, "200", Min: NodeSshRules.SysCleanMinMb, Max: NodeSshRules.SysCleanMaxMb, Unit: "Mo", Order: 202);

    public static readonly SettingDefinition MonDiskRereadSeconds = new(
        "sante.disque-systeme.moniteur-attente", SettingGroups.Health, "Disque du moniteur : attente de Ceph après le nettoyage",
        "Temps pendant lequel « Libérer le disque du moniteur » (Santé) relit Ceph, toutes les 10 s, avant de dire qu'un moniteur reste sous le seuil ; 0 : une seule lecture.",
        SettingType.Integer, "60", Min: 0, Max: 240, Unit: "s", Order: 202);

    public static readonly SettingDefinition RamReduceMarginPercent = new(
        "sante.ram-reduite.marge", SettingGroups.Health, "RAM réduite : marge sur le pic",
        "« Réduire la RAM » (Santé) propose le pic de RAM utilisée sur la période, plus cette marge, arrondi au Go.",
        SettingType.Integer, "40", Min: 0, Max: 300, Unit: "%", Order: 203);

    public static readonly SettingDefinition RamReduceMinDays = new(
        "sante.ram-reduite.jours", SettingGroups.Health, "RAM réduite : jours de mesures requis",
        "Sans autant de jours de mesures (historique « mois » de Proxmox), « Réduire la RAM » ne propose pas de valeur.",
        SettingType.Integer, "30", Min: 7, Max: 30, Unit: "j", Order: 203);

    public static readonly SettingDefinition IoCapPercent = new(
        "sante.plafond-es.part", SettingGroups.Health, "Plafond d'E/S : part du débit moyen",
        "« Plafonner les E/S » (Santé) propose cette part du débit moyen de la dernière heure, en lecture et en écriture.",
        SettingType.Integer, "70", Min: 10, Max: 100, Unit: "%", Order: 204);

    // Read by GET /nodes/{node}/time, to the second: under 2 s, rounding alone would trigger a warning.
    public static readonly SettingDefinition ClockDriftSeconds = new(
        "sante.seuils.horloge", SettingGroups.Health, "Écart d'horloge d'un nœud",
        "Écart entre l'horloge d'un nœud et celle de {app} au-delà duquel la Santé avertit (mesuré à la seconde).",
        SettingType.Integer, "5", Min: 2, Max: 600, Unit: "s", Order: 205);

    public static readonly SettingDefinition ClockCephMilliseconds = new(
        "sante.seuils.horloge-ceph", SettingGroups.Health, "Écart d'horloge d'un nœud, seuil Ceph",
        "Écart entre l'horloge d'un nœud et sa source de temps (chrony, lu en millisecondes) au-delà duquel la Santé avertit : Ceph se plaint dès 50 ms.",
        SettingType.Integer, "50", Min: 1, Max: 1000, Unit: "ms", Order: 205);

    public static readonly SettingDefinition SubscriptionWarningDays = new(
        "sante.seuils.abonnement", SettingGroups.Health, "Abonnement Proxmox : avertissement",
        "Nombre de jours avant l'échéance de l'abonnement d'un nœud à partir duquel la Santé avertit (critique une fois échu).",
        SettingType.Integer, "30", Min: 1, Max: 365, Unit: "j", Order: 206);

    public static readonly SettingDefinition SsdWearoutWarningPercent = new(
        "sante.seuils.usure-ssd-avertissement", SettingGroups.Health, "Usure d'un SSD : avertissement",
        "Durée de vie restante d'un SSD (SMART) à partir de laquelle la Santé avertit.",
        SettingType.Integer, "20", Min: 1, Max: 100, Unit: "%", Order: 210);

    public static readonly SettingDefinition SsdWearoutCriticalPercent = new(
        "sante.seuils.usure-ssd-critique", SettingGroups.Health, "Usure d'un SSD : critique",
        "Durée de vie restante à partir de laquelle le point devient critique (au plus le seuil d'avertissement).",
        SettingType.Integer, "10", Min: 0, Max: 100, Unit: "%", Order: 220);

    public static readonly SettingDefinition LvmThinMetadataWarningPercent = new(
        "sante.seuils.lvmthin-avertissement", SettingGroups.Health, "Métadonnées LVM-thin : avertissement",
        "Remplissage des métadonnées d'un pool LVM-thin à partir duquel la Santé avertit (pleines, le pool se fige).",
        SettingType.Integer, "75", Min: 10, Max: 99, Unit: "%", Order: 230);

    public static readonly SettingDefinition LvmThinMetadataCriticalPercent = new(
        "sante.seuils.lvmthin-critique", SettingGroups.Health, "Métadonnées LVM-thin : critique",
        "Remplissage à partir duquel le point devient critique (au moins le seuil d'avertissement).",
        SettingType.Integer, "90", Min: 10, Max: 100, Unit: "%", Order: 240);

    // Public: the Ceph page colors the raw capacity with the same thresholds as Health (CephCapacityThresholds).
    public static readonly SettingDefinition CephCapacityWarningPercent = new(
        "sante.seuils.ceph-avertissement", SettingGroups.Health, "Capacité brute de Ceph : avertissement",
        "Occupation brute de Ceph qui avertit (orange). À garder sous 85 % (nearfull).",
        SettingType.Integer, "75", Min: 10, Max: 99, Unit: "%", Public: true, Order: 250);

    public static readonly SettingDefinition CephCapacityCriticalPercent = new(
        "sante.seuils.ceph-critique", SettingGroups.Health, "Capacité brute de Ceph : critique",
        "Occupation brute de Ceph critique (rouge). Ceph : nearfull 85 %, backfillfull 90 %, full 95 %.",
        SettingType.Integer, "85", Min: 10, Max: 100, Unit: "%", Public: true, Order: 260);

    public static readonly SettingDefinition MaxItems = new(
        "sante.limites.elements", SettingGroups.Health, "Éléments listés par point",
        "VM, tâches, réplications ou groupes PBS listés au plus sous un point ; le titre donne toujours le total.",
        SettingType.Integer, "50", Min: 5, Max: 500, Unit: "éléments", Order: 270);

    public static readonly SettingDefinition CephMaxDetailLines = new(
        "sante.limites.ceph-details", SettingGroups.Health, "Lignes de détail d'une alerte Ceph",
        "Lignes de « ceph health detail » reprises sous une alerte Ceph ; la page Ceph montre le reste.",
        SettingType.Integer, "5", Min: 1, Max: 100, Unit: "lignes", Order: 280);

    /// <summary>"noout set for more than N h": beyond that, Health warns about it with the "Remove" button.</summary>
    public static readonly SettingDefinition CephNooutMaxHours = new(
        "sante.seuils.ceph-noout-heures", SettingGroups.Health, "Durée maximale de noout",
        "Au-delà, la Santé signale noout resté posé sur Ceph et propose de le retirer.",
        SettingType.Integer, "12", Min: 1, Max: 720, Unit: "h", Order: 281);

    public static readonly SettingDefinition EntryPointPauseHours = new(
        "sante.pause.noeud-entree", SettingGroups.Health, "Pause d'une URL de secours",
        "Durée de la pause d'une URL de secours qui ne répond pas : l'alerte revient si le nœud reste muet après ce délai.",
        SettingType.Integer, "72", Min: 1, Max: 720, Unit: "h", Order: 291);

    public static readonly SettingDefinition EntryPointProbeSeconds = new(
        "sante.delai.noeud-entree", SettingGroups.Health, "Délai de réponse d'un nœud d'entrée",
        "Temps de réponse laissé à chaque URL d'un datacenter ou d'un PBS.",
        SettingType.Integer, "10", Min: 1, Max: 120, Unit: "s", Order: 290);

    // Public: the "Ignore" window of the Health page offers these three durations (in addition to "until further notice"); the API
    // accepts no other.
    public static readonly SettingDefinition InactiveAccountDays = new(
        "sante.seuils.compte-inactif", SettingGroups.Health, "Compte sans 2FA inactif après",
        "Un compte sans 2FA, sans connexion dans le journal de chaque nœud depuis ce délai et sans jeton, est désactivé par « Régler » (jamais root ni le compte du jeton).",
        SettingType.Integer, "90", Min: 7, Max: 365, Unit: "jours", Order: 293);

    public static readonly SettingDefinition InactiveAccountLogLines = new(
        "sante.seuils.compte-inactif-lignes", SettingGroups.Health, "Journal lu par nœud (comptes inactifs)",
        "Lignes de pvedaemon lues au plus sur chaque nœud ; au-delà, l'inactivité n'est pas prouvée et rien n'est désactivé.",
        SettingType.Integer, "100000", Min: 1000, Max: 1000000, Unit: "lignes", Order: 294);

    public static readonly SettingDefinition IgnoreShortDays = new(
        "sante.ignorer.duree-courte", SettingGroups.Health, "Ignorer une alerte : durée courte",
        "Première durée proposée par « Ignorer » de la page Santé. À l'échéance, l'alerte revient.",
        SettingType.Integer, "7", Min: 1, Max: 365, Unit: "jours", Public: true, Order: 300);

    public static readonly SettingDefinition IgnoreMediumDays = new(
        "sante.ignorer.duree-moyenne", SettingGroups.Health, "Ignorer une alerte : durée moyenne",
        "Deuxième durée proposée par « Ignorer ».",
        SettingType.Integer, "30", Min: 1, Max: 365, Unit: "jours", Public: true, Order: 310);

    public static readonly SettingDefinition IgnoreLongDays = new(
        "sante.ignorer.duree-longue", SettingGroups.Health, "Ignorer une alerte : durée longue",
        "Troisième durée proposée par « Ignorer » (« jusqu'à nouvel ordre » est toujours proposé, avec confirmation).",
        SettingType.Integer, "90", Min: 1, Max: 365, Unit: "jours", Public: true, Order: 320);

    public static readonly SettingDefinition IgnoreHistory = new(
        "sante.ignorer.historique", SettingGroups.Health, "Décisions « Ignorer » listées",
        "Décisions « Ignorer » rendues par l'API : en cours, puis les plus récentes.",
        SettingType.Integer, "200", Min: 10, Max: 5000, Unit: "décisions", Order: 330);

    /// <summary>"Disks without encryption": OSDs with neither dm-crypt nor SED enabled, with SED possible or not; information point.</summary>
    public static readonly SettingDefinition DiskEncryptionEnabled = new(
        "sante.chiffrement.actif", SettingGroups.Health, "Disques sans chiffrement",
        "Signale les OSD Ceph chiffrés ni par Ceph (dm-crypt) ni par le disque (SED), et dit pour chacun si le disque sait chiffrer.",
        SettingType.Boolean, "true", Order: 331);

    /// <summary>"Ceph network not encrypted between sites": two sites or more and ms_cluster_mode without "secure" preferred; information point.</summary>
    public static readonly SettingDefinition CephNetworkEncryptionEnabled = new(
        "sante.chiffrement-reseau.actif", SettingGroups.Health, "Réseau Ceph non chiffré entre sites",
        "Signale un Ceph réparti sur deux sites ou plus dont la réplication entre démons passe en clair (msgr2 en « crc », pas « secure »).",
        SettingType.Boolean, "true", Order: 332);

    /// <summary>Durations offered to ignore an alert, without duplicates, from shortest to longest.</summary>
    public static IReadOnlyList<int> IgnoreDurations(Func<SettingDefinition, long> read) =>
        [.. new[] { IgnoreShortDays, IgnoreMediumDays, IgnoreLongDays }.Select(d => (int)read(d)).Distinct().Order()];

    public static readonly SettingDefinition TokenExpiryDays = new(
        "sante.jeton-expiration", SettingGroups.Health, "Jeton API : signalé avant son expiration de",
        "Nombre de jours avant l'expiration du jeton API d'un datacenter à partir duquel la Santé le signale. Un jeton sans expiration n'est jamais signalé.",
        SettingType.Integer, "14", Min: 1, Max: 365, Unit: "jours", Order: 47);

    public static readonly SettingDefinition SnapshotMaxDays = new(
        "sante.snapshot-ancien", SettingGroups.Health, "Snapshot ancien signalé après",
        "Âge à partir duquel le snapshot d'une VM ou d'un conteneur est signalé dans la Santé.",
        SettingType.Integer, "14", Min: 1, Max: 365, Unit: "jours", Order: 46);

    public static readonly SettingDefinition SnapshotReads = new(
        "sante.snapshot-lectures", SettingGroups.Health, "Snapshots lus en parallèle",
        "Nombre de VM et conteneurs dont la Santé lit les snapshots en même temps, pour « Snapshot ancien ».",
        SettingType.Integer, "8", Min: 1, Max: 32, Unit: "lectures", Order: 48);

    public static readonly SettingDefinition BackupExclusionReads = new(
        "sante.hors-sauvegarde-lectures", SettingGroups.Health, "Configurations lues en parallèle (disques hors sauvegarde)",
        "Nombre de VM et conteneurs dont la Santé lit la configuration en même temps, pour « Disque hors sauvegarde ».",
        SettingType.Integer, "8", Min: 1, Max: 32, Unit: "lectures", Order: 49);
}
