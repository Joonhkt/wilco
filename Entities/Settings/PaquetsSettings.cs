using Entities.Models;

namespace Entities.Settings;

/// <summary>
///     Package updates in VMs: interval of the reading of pending updates; Windows Update: wait for
///     the QEMU agent after a restart, restarts at most, total duration.
/// </summary>
public static class PaquetsSettings
{
    public const string AutoManual = "manuel";
    public const string AutoNow = "maintenant";
    public const string AutoHour = "1h";
    public const string AutoDay = "1j";
    public const string AutoWeek = "7j";

    public static readonly SettingDefinition SnapshotAuto = new(
        "operations.paquets.snapshot.suppression", SettingGroups.Operations, "Paquets : suppression du snapshot d'avant",
        "Choix d'office de « Supprimer automatiquement après » dans la fenêtre des mises à jour : à la main, tout de suite si l'agent QEMU confirme que tout va bien (0 min), après une heure, un jour ou sept jours.",
        SettingType.Choice, AutoManual,
        Choices:
        [
            new SettingChoice(AutoManual, "Manuel"), new SettingChoice(AutoNow, "0 min (si l'agent QEMU confirme)"), new SettingChoice(AutoHour, "1 h"),
            new SettingChoice(AutoDay, "1 jour"), new SettingChoice(AutoWeek, "7 jours")
        ], Order: 100);

    public static readonly SettingDefinition PendingHours = new(
        "operations.paquets.en-attente", SettingGroups.Operations, "Paquets : mises à jour en attente",
        "Intervalle de la lecture des mises à jour en attente de chaque VM (apt list --upgradable, dnf check-update), faite avec ses logiciels.",
        SettingType.Integer, "24", Min: 1, Max: 720, Unit: "h", Order: 100);

    public static readonly SettingDefinition SnapshotAutoCheckSeconds = new(
        "operations.paquets.snapshot.verification", SettingGroups.Operations, "Paquets : suppressions de snapshots regardées toutes les",
        "Intervalle de la recherche des snapshots d'avant mise à jour dont l'heure de suppression automatique est venue.",
        SettingType.Integer, "60", Min: 10, Max: 3600, Unit: "s", Order: 100);

    public static readonly SettingDefinition FollowCutMinutes = new(
        "operations.paquets.suivi.coupure", SettingGroups.Operations, "Paquets : coupure acceptée pendant une mise à jour",
        "Temps sans pouvoir relire la sortie d'une mise à jour (nœud ou tunnel coupé, agent QEMU qui redémarre) avant d'arrêter le suivi ; la mise à jour, elle, continue dans la VM.",
        SettingType.Integer, "15", Min: 1, Max: 240, Unit: "min", Order: 100);

    public static readonly SettingDefinition WindowsAgentWaitMinutes = new(
        "operations.paquets.windows.attente-agent", SettingGroups.Operations, "Windows Update : attente de l'agent",
        "Après un redémarrage demandé par Windows, attente de l'agent QEMU au plus ; au-delà, le suivi s'arrête en le disant (rien n'est annulé).",
        SettingType.Integer, "20", Min: 1, Max: 120, Unit: "min", Order: 100);

    public static readonly SettingDefinition WindowsMaxReboots = new(
        "operations.paquets.windows.redemarrages", SettingGroups.Operations, "Windows Update : redémarrages au plus",
        "Redémarrages faits au plus par une mise à jour Windows (case « Redémarrer à la fin si nécessaire » cochée), avant de laisser la suite.",
        SettingType.Integer, "3", Min: 0, Max: 10, Unit: "redémarrages", Order: 100);

    public static readonly SettingDefinition WindowsTotalHours = new(
        "operations.paquets.windows.duree", SettingGroups.Operations, "Windows Update : durée totale",
        "Durée au plus d'une mise à jour Windows, redémarrages compris ; au-delà, le suivi s'arrête en le disant.",
        SettingType.Integer, "3", Min: 1, Max: 24, Unit: "h", Order: 100);

    public static readonly SettingDefinition DistMinFreeMb = new(
        "operations.paquets.montee.place", SettingGroups.Operations, "Montée de version : place libre sur /",
        "Place libre au moins sur la racine d'une VM Debian avant sa montée de version majeure ; en dessous, « Lancer » est grisé.",
        SettingType.Integer, "2048", Min: 512, Max: 102400, Unit: "Mo", Order: 100);

    public static readonly SettingDefinition DistMinBootMb = new(
        "operations.paquets.montee.boot", SettingGroups.Operations, "Montée de version : place libre sur /boot",
        "Place libre au moins sur /boot (quand c'est une partition à part) avant la montée de version : le nouveau noyau doit y tenir.",
        SettingType.Integer, "100", Min: 20, Max: 2048, Unit: "Mo", Order: 100);
}
