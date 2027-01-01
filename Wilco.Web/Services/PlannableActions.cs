using Entities.Models;
using Entities.Services;

namespace Wilco.Services;

/// <summary>Parameter to set for a scheduler action.</summary>
public enum PlannableParameter
{
    SnapshotName,
    IncludeRam,
    TargetNode,
    Online,
    Storage,
    BackupMode,
    Reboot,
    Governor,
    BackupJob,
    PbsGroups
}

/// <summary>
///     A schedulable action: target type, family, label
///     and help (translated by <c>T</c>), operation code (<c>docs/numeros.md</c>), icon, tone <see cref="ActionTones" />, and the scheduler
///     action that runs it. Without <see cref="Step" />: "upcoming", not offered yet (no invented write).
/// </summary>
public sealed record PlannableAction(
    PlanTargetKind Target,
    string Family,
    string Label,
    string Hint,
    string? Code,
    string Icon,
    ActionTone? Tone,
    ActionStepKind? Step)
{
    public bool Available => Step is not null;

    /// <summary>Color class (<c>act-*</c>), empty without a tone.</summary>
    public string Css => Tone is { } tone ? ActionTones.Css(tone) : "";

    /// <summary>Parameters to set, depending on the executed action.</summary>
    public IReadOnlyList<PlannableParameter> Parameters => Step switch
    {
        ActionStepKind.Snapshot => [PlannableParameter.SnapshotName, PlannableParameter.IncludeRam],
        ActionStepKind.Migrate => [PlannableParameter.TargetNode, PlannableParameter.Online],
        ActionStepKind.Backup or ActionStepKind.BackupUncovered => [PlannableParameter.Storage, PlannableParameter.BackupMode],
        ActionStepKind.BackupJobSwitch => [PlannableParameter.BackupJob],
        ActionStepKind.MoveDisks => [PlannableParameter.Storage],
        ActionStepKind.NodeGovernor => [PlannableParameter.Governor],
        ActionStepKind.PbsVerifyGroups => [PlannableParameter.Storage, PlannableParameter.PbsGroups],
        ActionStepKind.PackagesUpdate => [PlannableParameter.Reboot],
        _ => []
    };
}

/// <summary>Catalog of schedulable actions, by target type, families from the lightest to the heaviest.</summary>
public static class PlannableActions
{
    /// <summary>CPU profiles offered for "Set the CPU profile" (performance, ondemand or powersave).</summary>
    public static IReadOnlyList<string> Governors { get; } = ["performance", "ondemand", "powersave"];

    public static IReadOnlyList<PlannableAction> All { get; } =
    [
        // Vm
        new(PlanTargetKind.Vm, "Alimentation", "Démarrer", "Démarre la VM ou le conteneur arrêté", "1111", CommandIcons.Start, ActionTone.Green, ActionStepKind.Start),
        new(PlanTargetKind.Vm, "Alimentation", "Éteindre", "Arrêt propre (ACPI ou agent)", "1112", CommandIcons.Shutdown, ActionTone.Red, ActionStepKind.Shutdown),
        new(PlanTargetKind.Vm, "Alimentation", "Redémarrer", "Redémarrage propre", "1113", CommandIcons.Reboot, ActionTone.Yellow, ActionStepKind.Reboot),
        new(PlanTargetKind.Vm, "Alimentation", "Forcer l'arrêt", "Coupe le courant, sans prévenir", "1114", CommandIcons.Stop, ActionTone.Force, ActionStepKind.ForceStop),
        new(PlanTargetKind.Vm, "Alimentation", "Réinitialiser", "Reset matériel, VM seulement", "1115", CommandIcons.Reset, ActionTone.ForceYellow, ActionStepKind.Reset),
        new(PlanTargetKind.Vm, "Alimentation", "Suspendre", "Met en pause, la RAM est gardée", "1116", CommandIcons.Suspend, ActionTone.Neutral, ActionStepKind.Suspend),
        new(PlanTargetKind.Vm, "Alimentation", "Reprendre", "Sort la VM de la pause", "1117", CommandIcons.Resume, ActionTone.Neutral, ActionStepKind.Resume),
        new(PlanTargetKind.Vm, "Sauvegarde et protection", "Sauvegarder", "Vers le stockage choisi", "1131", CommandIcons.Backup, ActionTone.Blue, ActionStepKind.Backup),
        new(PlanTargetKind.Vm, "Sauvegarde et protection", "Protéger", "Refuse suppression et restauration", "1139", CommandIcons.Protect, null, ActionStepKind.Protect),
        new(PlanTargetKind.Vm, "Sauvegarde et protection", "Retirer la protection", "Autorise de nouveau suppression et restauration", "1139", CommandIcons.Unprotect, null, ActionStepKind.Unprotect),
        new(PlanTargetKind.Vm, "Snapshot", "Snapshot", "Prend un snapshot avant la suite", "1141", CommandIcons.Snapshot, ActionTone.Neutral, ActionStepKind.Snapshot),
        new(PlanTargetKind.Vm, "Snapshot", "Supprimer le dernier", "Supprime le dernier snapshot", "1143", CommandIcons.Delete, ActionTone.Pale, ActionStepKind.DeleteSnapshot),
        new(PlanTargetKind.Vm, "Snapshot", "Revenir au dernier", "Remet la VM dans l'état du dernier", "1142", CommandIcons.Rollback, ActionTone.Grey, ActionStepKind.RollbackLast),
        new(PlanTargetKind.Vm, "Snapshot", "Revenir au dernier, puis supprimer", "Retour puis suppression du snapshot", "1142", CommandIcons.Rollback, ActionTone.Slate, ActionStepKind.RollbackLastDelete),
        new(PlanTargetKind.Vm, "Mise à jour", "Mettre à jour les paquets", "apt, dnf ou Windows Update, par l'agent", "1181", CommandIcons.UpdatePackages, ActionTone.Blue, ActionStepKind.PackagesUpdate),
        new(PlanTargetKind.Vm, "Déplacement et HA", "Migrer", "Vers un autre nœud du datacenter", "1121", CommandIcons.Migrate, ActionTone.Violet, ActionStepKind.Migrate),
        new(PlanTargetKind.Vm, "Déplacement et HA", "Déplacer un disque", "Vers un autre stockage", "1122", CommandIcons.MoveDisk, ActionTone.Neutral, ActionStepKind.MoveDisks),
        new(PlanTargetKind.Vm, "Déplacement et HA", "Mettre sous HA", "Ajoute la VM à la haute disponibilité", "1123", CommandIcons.HaApply, null, ActionStepKind.HaAdd),
        new(PlanTargetKind.Vm, "Déplacement et HA", "Sortir de la HA", "Retire la VM de la haute disponibilité", "1125", CommandIcons.HaRemove, null, ActionStepKind.HaRemove),
        new(PlanTargetKind.Vm, "Réseau et médias", "Débrancher la carte réseau", "Coupe le lien, la ligne est gardée", "1168", CommandIcons.NicUnplug, ActionTone.Red, ActionStepKind.NicUnplug),
        new(PlanTargetKind.Vm, "Réseau et médias", "Rebrancher la carte réseau", "Rétablit le lien", "1168", CommandIcons.NicPlug, ActionTone.Green, ActionStepKind.NicPlug),
        new(PlanTargetKind.Vm, "Réseau et médias", "Éjecter les CD", "Retire les ISO de tous les lecteurs", "1164", CommandIcons.Disconnect, null, ActionStepKind.EjectCds),
        // Node
        new(PlanTargetKind.Node, "Alimentation du nœud", "Démarrer le nœud", "Par l'IPMI (iDRAC, iLO)", "2311", CommandIcons.Start, ActionTone.Green, ActionStepKind.NodeStart),
        new(PlanTargetKind.Node, "Alimentation du nœud", "Éteindre le nœud", "Arrêt propre, nœud vidé d'abord", "2312", CommandIcons.Shutdown, ActionTone.Red, ActionStepKind.NodeShutdown),
        new(PlanTargetKind.Node, "Alimentation du nœud", "Redémarrer le nœud", "Redémarrage propre du nœud", "2313", CommandIcons.Reboot, ActionTone.Yellow, ActionStepKind.NodeReboot),
        new(PlanTargetKind.Node, "Maintenance", "Maintenance", "Assistant : vider, mettre à jour, redémarrer, ramener", "2387", CommandIcons.Maintenance, ActionTone.Navy, ActionStepKind.NodeMaintenance),
        new(PlanTargetKind.Node, "Maintenance", "Évacuer", "Chaque VM vers un autre nœud", "2397", CommandIcons.Migrate, ActionTone.Red, ActionStepKind.NodeEvacuate),
        new(PlanTargetKind.Node, "Maintenance", "Ramener les VM", "Remet sur le nœud les VM évacuées", "2397", CommandIcons.Rollback, null, ActionStepKind.NodeReturn),
        new(PlanTargetKind.Node, "Maintenance", "Mettre à jour", "Paquets du nœud, vidé d'abord", "2381", CommandIcons.UpdatePackages, ActionTone.Blue, ActionStepKind.NodeUpdate),
        new(PlanTargetKind.Node, "Maintenance", "Rafraîchir les paquets", "apt update seul, sans rien installer", "2382", CommandIcons.RefreshUpdates, null, ActionStepKind.NodeRefreshPackages),
        new(PlanTargetKind.Node, "Entretien", "Mettre à jour le script SSH", "Script de la clé SSH sur le nœud", "2383", CommandIcons.UpdateScript, ActionTone.Blue, ActionStepKind.NodeSshScript),
        new(PlanTargetKind.Node, "Entretien", "Régler le profil CPU", "performance, ondemand ou powersave", "2384", CommandIcons.Governor, null, ActionStepKind.NodeGovernor),
        new(PlanTargetKind.Node, "Entretien", "Renouveler le certificat", "Certificat du nœud", "2386", CommandIcons.PinCertificate, null, ActionStepKind.NodeCertificate),
        new(PlanTargetKind.Node, "Entretien", "Mettre à jour les firmwares", "Par l'IPMI, un à la fois", "2352", CommandIcons.UpdatePackages, ActionTone.Blue, ActionStepKind.NodeFirmware),
        new(PlanTargetKind.Node, "Entretien", "Sauvegarder la config du nœud", "Vers le PBS, à la demande", "2331", CommandIcons.Backup, ActionTone.Blue, ActionStepKind.NodeHostBackup),
        new(PlanTargetKind.Node, "Les VM du nœud", "Démarrer les VM", "Les VM arrêtées du nœud", "1111", CommandIcons.Start, ActionTone.Green, ActionStepKind.Start),
        new(PlanTargetKind.Node, "Les VM du nœud", "Éteindre les VM", "Les VM en marche du nœud", "1112", CommandIcons.Shutdown, ActionTone.Red, ActionStepKind.Shutdown),
        new(PlanTargetKind.Node, "Les VM du nœud", "Redémarrer les VM", "Les VM en marche du nœud", "1113", CommandIcons.Reboot, ActionTone.Yellow, ActionStepKind.Reboot),
        new(PlanTargetKind.Node, "Les VM du nœud", "Migrer les VM", "Vers un autre nœud", "1121", CommandIcons.Migrate, ActionTone.Violet, ActionStepKind.Migrate),
        // Cluster
        new(PlanTargetKind.Cluster, "Alimentation du cluster", "Redémarrer tous les nœuds", "Un par un : vidé, redémarré, ramené", "2313", CommandIcons.Reboot, ActionTone.Yellow, ActionStepKind.ClusterReboot),
        new(PlanTargetKind.Cluster, "Alimentation du cluster", "Arrêt complet", "Les VM, puis les nœuds, dans l'ordre", "2312", CommandIcons.Shutdown, ActionTone.Red, ActionStepKind.ClusterShutdown),
        new(PlanTargetKind.Cluster, "Alimentation du cluster", "Remise en route", "Les nœuds par l'IPMI, puis les VM", "2311", CommandIcons.Start, ActionTone.Green, ActionStepKind.ClusterStart),
        new(PlanTargetKind.Cluster, "Maintenance", "Maintenance de tous les nœuds", "Un nœud après l'autre", "2387", CommandIcons.Maintenance, ActionTone.Navy, ActionStepKind.ClusterMaintenance),
        new(PlanTargetKind.Cluster, "Maintenance", "Mettre à jour tous les nœuds", "Un nœud après l'autre, redémarrage si besoin", "2381", CommandIcons.UpdatePackages, ActionTone.Blue, ActionStepKind.ClusterUpdate),
        new(PlanTargetKind.Cluster, "Maintenance", "Rééquilibrer la RAM", "Migre à chaud, sans redémarrage", "1121", CommandIcons.Migrate, ActionTone.Green, ActionStepKind.ClusterRebalance),
        new(PlanTargetKind.Cluster, "Maintenance", "Mettre à jour le script SSH", "Sur tous les nœuds", "2383", CommandIcons.UpdateScript, ActionTone.Blue, ActionStepKind.ClusterSshScript),
        new(PlanTargetKind.Cluster, "Maintenance", "Renouveler les certificats", "Sur tous les nœuds", "2386", CommandIcons.PinCertificate, null, ActionStepKind.ClusterCertificates),
        new(PlanTargetKind.Cluster, "Ceph", "Nettoyer les alertes", "Archive les plantages récents", "3291", CommandIcons.CleanState, ActionTone.Green, ActionStepKind.CephCleanAlerts),
        new(PlanTargetKind.Cluster, "Ceph", "Effacer les événements passés", "Alertes passagères mises en sourdine", "3292", CommandIcons.RemoveNag, null, ActionStepKind.CephPastEvents),
        new(PlanTargetKind.Cluster, "Ceph", "Aligner les versions", "Paquets Ceph en retard, un nœud à la fois", "3281", CommandIcons.UpdatePackages, null, ActionStepKind.CephAlign),
        // Datacenter
        new(PlanTargetKind.Datacenter, "Sauvegarde", "Sauvegarder toutes les VM", "Vers le stockage choisi", "1131", CommandIcons.Backup, ActionTone.Blue, ActionStepKind.Backup),
        new(PlanTargetKind.Datacenter, "Sauvegarde", "Sauvegarder celles sans sauvegarde", "Seulement les VM non couvertes", "1131", CommandIcons.Backup, ActionTone.Blue, ActionStepKind.BackupUncovered),
        new(PlanTargetKind.Datacenter, "Sauvegarde", "Nettoyer les jobs", "Retire les VM supprimées des jobs", "2133", CommandIcons.GarbageCollect, ActionTone.Green, ActionStepKind.BackupJobsCleanup),
        new(PlanTargetKind.Datacenter, "Sauvegarde", "Activer ou couper un job", "Job de sauvegarde Proxmox", "2133", CommandIcons.KeepState, null, ActionStepKind.BackupJobSwitch),
        new(PlanTargetKind.Datacenter, "Lectures et rapports", "Envoyer un rapport", "Existe déjà dans Rapports", "9497", CommandIcons.TestIntegration, null, ActionStepKind.ReportSend),
        new(PlanTargetKind.Datacenter, "Lectures et rapports", "Scanner les failles", "Relit les VM, puis les bases", "9879", CommandIcons.Search, null, ActionStepKind.VulnerabilityScan),
        new(PlanTargetKind.Datacenter, "Lectures et rapports", "Détecter les services", "Lecture des services des VM", "9779", CommandIcons.Search, null, ActionStepKind.ServicesDetect),
        new(PlanTargetKind.Datacenter, "Connexion", "Tester la connexion", "Joint le datacenter avec le jeton", "2193", CommandIcons.TestConnection, null, ActionStepKind.ConnectionTest),
        new(PlanTargetKind.Datacenter, "Connexion", "Vérifier les droits du jeton", "Lecture seule", "2193", CommandIcons.Verify, null, ActionStepKind.TokenRights),
        // Pbs
        new(PlanTargetKind.Pbs, "Alimentation du serveur", "Redémarrer le PBS", "Redémarrage propre du serveur", "3113", CommandIcons.Reboot, ActionTone.Yellow, ActionStepKind.PbsReboot),
        new(PlanTargetKind.Pbs, "Alimentation du serveur", "Éteindre le PBS", "Arrêt propre du serveur", "3112", CommandIcons.Shutdown, ActionTone.Red, ActionStepKind.PbsShutdown),
        new(PlanTargetKind.Pbs, "Sauvegardes", "Vérifier", "Contrôle l'intégrité d'un datastore", "3134", CommandIcons.Verify, ActionTone.Blue, ActionStepKind.PbsVerify),
        new(PlanTargetKind.Pbs, "Sauvegardes", "Purger", "Retire les sauvegardes en trop (rétention)", "3135", CommandIcons.Delete, ActionTone.Yellow, ActionStepKind.PbsPrune),
        new(PlanTargetKind.Pbs, "Sauvegardes", "Nettoyer", "Ramasse-miettes : rend la place", "3136", CommandIcons.GarbageCollect, ActionTone.Green, ActionStepKind.PbsGarbageCollect),
        new(PlanTargetKind.Pbs, "Sauvegardes", "Lancer un groupe de sauvegardes", "Vérifie les groupes choisis, un job", "3197", CommandIcons.Backup, null, ActionStepKind.PbsVerifyGroups),
        new(PlanTargetKind.Pbs, "Entretien", "Mettre à jour", "Paquets du serveur, par la clé SSH", "3181", CommandIcons.UpdatePackages, ActionTone.Blue, ActionStepKind.PbsUpdate),
        new(PlanTargetKind.Pbs, "Entretien", "Mettre à jour le script SSH", "Script de la clé SSH sur le serveur", "3183", CommandIcons.UpdateScript, ActionTone.Blue, ActionStepKind.PbsSshScript),
        new(PlanTargetKind.Pbs, "Entretien", "Tester la connexion", "Joint le serveur avec le jeton", "3193", CommandIcons.TestConnection, null, ActionStepKind.PbsTestConnection),
        // Docker
        new(PlanTargetKind.Docker, "Alimentation", "Démarrer", "Conteneur ou pile", "1311", CommandIcons.Start, ActionTone.Green, ActionStepKind.DockerStart),
        new(PlanTargetKind.Docker, "Alimentation", "Arrêter", "Arrêt propre", "1312", CommandIcons.Shutdown, ActionTone.Red, ActionStepKind.DockerStop),
        new(PlanTargetKind.Docker, "Alimentation", "Redémarrer", "Redémarrage propre", "1313", CommandIcons.Reboot, ActionTone.Yellow, ActionStepKind.DockerRestart),
        new(PlanTargetKind.Docker, "Alimentation", "Forcer le redémarrage", "Arrête de force, puis relance", "1313", CommandIcons.Reboot, ActionTone.Yellow, ActionStepKind.DockerForceRestart),
        new(PlanTargetKind.Docker, "Alimentation", "Forcer l'arrêt", "Kill du conteneur", "1314", CommandIcons.Stop, ActionTone.Force, ActionStepKind.DockerKill),
        new(PlanTargetKind.Docker, "Mise à jour", "Mettre à jour", "Tire l'image, puis relance", "1381", CommandIcons.UpdatePackages, ActionTone.Blue, ActionStepKind.DockerUpdate)
    ];

    /// <summary>Actions offered for a type (those that have a service), in catalog order.</summary>
    public static IReadOnlyList<PlannableAction> Offered(PlanTargetKind target) => [.. All.Where(a => a.Target == target && a.Available)];

    /// <summary>Families of a type, in order, with their offered actions (empty families removed).</summary>
    public static IReadOnlyList<IGrouping<string, PlannableAction>> Families(PlanTargetKind target) =>
        [.. Offered(target).GroupBy(a => a.Family, StringComparer.Ordinal)];

    /// <summary>Icon of a target type (types in grey: color is reserved for actions).</summary>
    public static string TargetIcon(PlanTargetKind kind) => kind switch
    {
        PlanTargetKind.Vm => "bi-pc-display",
        PlanTargetKind.Node => "bi-hdd-rack",
        PlanTargetKind.Cluster => "bi-diagram-3",
        PlanTargetKind.Datacenter => "bi-building",
        PlanTargetKind.Pbs => "bi-archive",
        _ => "bi-box-seam"
    };

    /// <summary>Name of a target type (translated by <c>T</c>).</summary>
    public static string TargetName(PlanTargetKind kind) => kind switch
    {
        PlanTargetKind.Vm => "VM",
        PlanTargetKind.Node => "Nœuds",
        PlanTargetKind.Cluster => "Cluster",
        PlanTargetKind.Datacenter => "Datacenter",
        PlanTargetKind.Pbs => "PBS",
        _ => "Docker"
    };

    /// <summary>Action of a node that acts on all its VMs (start, shut down, reboot, migrate), or null: named as such, never like the node's own.</summary>
    public static PlannableAction? NodeGuests(PlanTargetKind target, ActionStepKind step) =>
        target == PlanTargetKind.Node && !PlanTargetRules.IsNodeGesture(step) ? Find(PlanTargetKind.Node, step) : null;

    /// <summary>The catalog action for a type and a scheduler action (label and tone on screen), or null.</summary>
    public static PlannableAction? Find(PlanTargetKind target, ActionStepKind step) =>
        All.FirstOrDefault(a => a.Target == target && a.Step == step);
}
