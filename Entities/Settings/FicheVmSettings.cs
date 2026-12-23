using Entities.Models;

namespace Entities.Settings;

/// <summary>Page of a VM: gauge colors (CPU and RAM, and all gauges without their own thresholds, UsageThresholds), last backup badge, user of the Termius link.</summary>
public static class FicheVmSettings
{
    public static readonly SettingDefinition UsageWarningPercent = new(
        "interface.vm.seuil-orange", SettingGroups.Interface, "Jauges en orange",
        "Occupation qui passe une jauge en orange : CPU et RAM d'une VM, anneaux et barres des pages, mail de rapport (hors seuils propres : Santé, Ceph, dashboard).",
        SettingType.Integer, "70", Min: 1, Max: 100, Unit: "%", Public: true, Order: 58);

    public static readonly SettingDefinition UsageCriticalPercent = new(
        "interface.vm.seuil-rouge", SettingGroups.Interface, "Jauges en rouge",
        "Occupation à partir de laquelle une jauge passe en rouge (au-dessus du seuil orange).",
        SettingType.Integer, "90", Min: 1, Max: 100, Unit: "%", Public: true, Order: 59);

    public static readonly SettingDefinition BackupWarningHours = new(
        "interface.vm.sauvegarde-orange", SettingGroups.Interface, "Dernière sauvegarde en orange sur la fiche d'une VM",
        "Âge de la dernière sauvegarde réussie à partir duquel la pastille de l'onglet Sauvegardes passe en orange.",
        SettingType.Integer, "24", Min: 1, Max: 8760, Unit: "h", Public: true, Order: 60);

    public static readonly SettingDefinition BackupCriticalHours = new(
        "interface.vm.sauvegarde-rouge", SettingGroups.Interface, "Dernière sauvegarde en rouge sur la fiche d'une VM",
        "Âge de la dernière sauvegarde qui passe en rouge (aussi pour la Santé).",
        SettingType.Integer, "48", Min: 1, Max: 8760, Unit: "h", Public: true, Order: 61);

    public static readonly SettingDefinition TaskWatchSeconds = new(
        "interface.vm.taches-en-cours", SettingGroups.Interface, "Tâches en cours d'une VM",
        "Intervalle de relecture des tâches en cours d'une VM, fiche ouverte.",
        SettingType.Integer, "10", Min: 2, Max: 300, Unit: "s", Public: true, Order: 63);

    public static readonly SettingDefinition TermiusUser = new(
        "interface.vm.termius-utilisateur", SettingGroups.Interface, "SSH : utilisateur",
        "Utilisateur de la commande SSH copiée (ssh utilisateur@IP) : fiche VM, inventaire, Services. Vide : sans utilisateur.",
        SettingType.Text, "root", Max: 64, Public: true, Order: 64);
}
