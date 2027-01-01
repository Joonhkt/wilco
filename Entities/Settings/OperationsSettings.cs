using Entities.Models;

namespace Entities.Settings;

/// <summary>Operations on VMs and nodes: parallelism, reserves, limits of bulk actions.</summary>
public static class OperationsSettings
{
    public static readonly SettingDefinition MigrationParallelDefault = new(
        "operations.migrations.parallele-defaut", SettingGroups.Operations, "Déplacements en parallèle (proposé par défaut)",
        "Migrations simultanées proposées (évacuation, maintenance, rééquilibrage).",
        SettingType.Integer, "2", Min: 1, Max: 50, Unit: "à la fois", Public: true, Order: 10);

    public static readonly SettingDefinition MigrationParallelMax = new(
        "operations.migrations.parallele-max", SettingGroups.Operations, "Déplacements en parallèle (maximum)",
        "Plafond des déplacements simultanés d'une opération.",
        SettingType.Integer, "10", Min: 1, Max: 50, Unit: "à la fois", Public: true, Order: 20);

    // "operations.migrations.reserve-ram" (RAM kept free on a target node) removed: the placement threshold is the Health one
    // (HealthSettings.NodeRamPercent, or the datacenter's). A value left in the database is ignored.

    public static readonly SettingDefinition BulkMaxTargets = new(
        "operations.actions-groupees.max-vm", SettingGroups.Operations, "VM au plus dans une action groupée",
        "VM sélectionnables au plus pour une action groupée de l'inventaire.",
        SettingType.Integer, "50", Min: 1, Max: 500, Unit: "VM", Public: true, Order: 40);

    public static readonly SettingDefinition BulkParallelism = new(
        "operations.actions-groupees.parallele", SettingGroups.Operations, "Actions groupées en parallèle",
        "VM traitées en même temps par une action groupée.",
        SettingType.Integer, "5", Min: 1, Max: 20, Unit: "à la fois", Order: 50);

    public static readonly SettingDefinition ShutdownTimeoutSeconds = new(
        "operations.arret.delai", SettingGroups.Operations, "Arrêt propre d'une VM : délai",
        "Temps laissé à une VM pour s'éteindre proprement ; au-delà, la tâche échoue et la VM reste allumée. Même délai pour la revoir en marche après un redémarrage.",
        SettingType.Integer, "180", Min: 10, Max: 3600, Unit: "s", Public: true, Order: 60);

    public static readonly SettingDefinition DeleteGracefulWaitSeconds = new(
        "operations.suppression.arret-propre", SettingGroups.Operations, "Suppression : attente de l'arrêt propre",
        "Temps laissé à une VM en marche pour s'éteindre proprement avant sa suppression ; au-delà, l'arrêt est forcé.",
        SettingType.Integer, "30", Min: 5, Max: 600, Unit: "s", Public: true, Order: 65);

    public static readonly SettingDefinition IdentityNoMarkerSeconds = new(
        "operations.identite.sans-repere", SettingGroups.Operations, "Machine sans repère stable : délai du geste",
        "Une VM ou un conteneur sans repère stable (ni MAC, ni uuid, ni date de création) ne subit un geste confirmé (suppression, restauration, geste groupé) que dans ce délai après la confirmation, et seulement si rien n'a recréé ou restauré son n° entre-temps.",
        SettingType.Integer, "120", Min: 10, Max: 3600, Unit: "s", Public: true, Order: 68);

    public static readonly SettingDefinition IdentityHistoryPage = new(
        "operations.identite.historique-lignes", SettingGroups.Operations, "Historique des tâches d'un n° : lignes par nœud",
        "Lignes lues au plus par nœud dans l'historique des tâches d'un n° de VM, pour vérifier qu'il n'a pas été recréé depuis la confirmation ; un lot plein compte comme tronqué, donc sans preuve, et le geste est refusé.",
        SettingType.Integer, "500", Min: 50, Max: 5000, Unit: "lignes", Public: true, Order: 69);

    public static readonly SettingDefinition IdentityHistorySlackSeconds = new(
        "operations.identite.historique-marge", SettingGroups.Operations, "Historique des tâches d'un n° : marge avant la confirmation",
        "Marge prise avant l'heure de la confirmation pour lire l'historique des tâches (horloges de l'application et de Proxmox décalées) ; plus grande, elle est plus sûre mais lit plus de lignes.",
        SettingType.Integer, "300", Min: 0, Max: 3600, Unit: "s", Public: true, Order: 69);

    public static readonly SettingDefinition DeleteStopAttempts = new(
        "operations.suppression.essais-arret", SettingGroups.Operations, "Suppression : essais d'arrêt forcé",
        "Essais d'arrêt forcé d'une VM en marche avant d'abandonner sa suppression (verrou, tâche en échec).",
        SettingType.Integer, "3", Min: 1, Max: 10, Unit: "essais", Public: true, Order: 66);

    public static readonly SettingDefinition DeleteStopRetryPauseSeconds = new(
        "operations.suppression.pause-essais-arret", SettingGroups.Operations, "Suppression : pause entre deux essais d'arrêt",
        "Temps laissé à Proxmox entre deux essais d'arrêt forcé d'une VM à supprimer.",
        SettingType.Integer, "5", Min: 0, Max: 120, Unit: "s", Public: true, Order: 67);

    public static readonly SettingDefinition AgentTimeoutSeconds = new(
        "operations.agent.delai", SettingGroups.Operations, "Lecture des adresses IP d'une VM : délai",
        "Temps laissé à l'agent QEMU pour donner les IP d'une VM à l'ouverture de sa fiche.",
        SettingType.Integer, "5", Min: 1, Max: 60, Unit: "s", Order: 70);

    public static readonly SettingDefinition BackupListingSeconds = new(
        "operations.sauvegardes.delai-liste", SettingGroups.Operations, "Liste des sauvegardes d'une VM : délai par stockage",
        "Temps laissé à Proxmox pour lister un stockage de sauvegarde (onglet Sauvegardes).",
        SettingType.Integer, "120", Min: 10, Max: 900, Unit: "s", Order: 80);

    public static readonly SettingDefinition BackupListCacheSeconds = new(
        "operations.sauvegardes.cache-liste", SettingGroups.Operations, "Liste des sauvegardes d'une VM : durée gardée",
        "Durée de réutilisation de la liste des sauvegardes (et des dossiers d'une sauvegarde parcourue) lue sur Proxmox : une seule lecture sert la fiche, ses onglets et les autres personnes. Vidée après une sauvegarde, une restauration ou une suppression. 0 : relue à chaque affichage.",
        SettingType.Integer, "30", Min: 0, Max: 600, Unit: "s", Order: 81);

    // "Put under HA" in bulk (inventory): Proxmox default values (1 and 1).
    public static readonly SettingDefinition HaMaxRestart = new(
        "operations.ha.max-restart", SettingGroups.Operations, "Mise sous HA : relances sur place",
        "Relances d'une VM sur son nœud avant de la déplacer (max_restart des VM mises sous HA en groupe).",
        SettingType.Integer, "1", Min: 0, Max: 10, Unit: "fois", Order: 90);

    public static readonly SettingDefinition HaMaxRelocate = new(
        "operations.ha.max-relocate", SettingGroups.Operations, "Mise sous HA : déplacements",
        "Déplacements d'une VM vers un autre nœud après échec des relances (max_relocate des VM mises sous HA en groupe).",
        SettingType.Integer, "1", Min: 0, Max: 10, Unit: "fois", Order: 100);

    // Repair of an HA service in error (removal then re-adding): wait for the HA manager to have forgotten the service (one CRM round, ~10 s).
    public static readonly SettingDefinition HaRepairWaitSeconds = new(
        "operations.ha.repair-wait", SettingGroups.Operations, "Réparation HA : attente du gestionnaire",
        "Attente maximale, après le retrait d'un service HA en erreur, que le gestionnaire HA l'oublie avant de le remettre avec les mêmes options.",
        SettingType.Integer, "60", Min: 10, Max: 600, Unit: "s", Order: 105);

    // VM locked (backup, migration…): the requested operation waits for its release instead of being refused.
    public static readonly SettingDefinition LockWaitMaxMinutes = new(
        "operations.verrou.attente-max", SettingGroups.Operations, "Opération en attente : durée maximale",
        "Temps qu'une opération attend la libération d'une VM verrouillée, ou le retour du nœud muet de sa tâche ; au-delà, elle est abandonnée.",
        SettingType.Integer, "240", Min: 5, Max: 1440, Unit: "min", Order: 110);

    public static readonly SettingDefinition LockWaitPollSeconds = new(
        "operations.verrou.relecture", SettingGroups.Operations, "Opération en attente : relecture du verrou",
        "Intervalle entre deux lectures du verrou d'une VM et de l'heure estimée de sa libération, ou d'une tâche au nœud muet.",
        SettingType.Integer, "15", Min: 1, Max: 300, Unit: "s", Order: 120);

    // Relocate: VMs to another datacenter, one at a time by default (chosen in the window up to this ceiling).
    public static readonly SettingDefinition RelocationParallelMax = new(
        "operations.demenager.parallele-max", SettingGroups.Operations, "Déménager : VM en même temps (maximum)",
        "Plafond proposé dans la fenêtre Déménager ; une VM à la fois d'office.",
        SettingType.Integer, "3", Min: 1, Max: 20, Unit: "à la fois", Public: true, Order: 130);

    public static readonly SettingDefinition RelocationReminderDays = new(
        "operations.demenager.rappel", SettingGroups.Operations, "Déménager : rappel de l'originale",
        "Jours avant le rappel (notification et mail) de la VM d'origine gardée arrêtée ; elle n'est jamais supprimée toute seule.",
        SettingType.Integer, "7", Min: 1, Max: 365, Unit: "jours", Public: true, Order: 140);

    public static readonly SettingDefinition RelocationPbsRate = new(
        "operations.demenager.debit-pbs", SettingGroups.Operations, "Déménager par le PBS : débit estimé",
        "Débit de la sauvegarde et de la restauration, pour annoncer la coupure d'un passage par le PBS commun.",
        SettingType.Integer, "100", Min: 1, Max: 10000, Unit: "Mo/s", Order: 150);

    public static readonly SettingDefinition RelocationReminderPollMinutes = new(
        "operations.demenager.rappel-relecture", SettingGroups.Operations, "Déménager : relecture des rappels",
        "Intervalle entre deux recherches des originales arrivées à leur rappel.",
        SettingType.Integer, "60", Min: 5, Max: 1440, Unit: "min", Order: 160);
}
