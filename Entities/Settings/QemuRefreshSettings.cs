using Entities.Models;

namespace Entities.Settings;

/// <summary>"Relaunch VMs by live migration" (Tools › Bulk VMs) and its "VMs on an old QEMU" Health point.</summary>
public static class QemuRefreshSettings
{
    public static readonly SettingDefinition HealthEnabled = new(
        "sante.qemu.actif", SettingGroups.Health, "VM sur un ancien QEMU",
        "Signale dans la Santé les VM qui tournent encore sur une version de QEMU plus ancienne que celle installée sur leur nœud.",
        SettingType.Boolean, "true", Order: 380);

    public static readonly SettingDefinition HealthCache = new(
        "sante.qemu.cache", SettingGroups.Health, "VM sur un ancien QEMU : relecture",
        "Temps pendant lequel la version de QEMU de chaque VM lue pour la Santé est gardée (une lecture par VM en marche).",
        SettingType.Integer, "60", Min: 5, Max: 1440, Unit: "min", Order: 381);

    public static readonly SettingDefinition CephWait = new(
        "outils.qemu.attente-ceph", SettingGroups.Operations, "Relancer par migration : attente de Ceph",
        "Temps d'attente d'un Ceph sain (pas d'erreur, aucun PG inactif) avant chaque migration ; passé ce délai, la VM n'est pas migrée.",
        SettingType.Integer, "900", Min: 0, Max: 7200, Unit: "s", Order: 720);

    public static readonly SettingDefinition SmallDisks = new(
        "outils.qemu.petits-disques", SettingGroups.Operations, "Relancer par migration : disques déplacés jusqu'à",
        "VM non migrable à chaud : ses disques Ceph sont déplacés sur un stockage temporaire puis remis si leur total ne dépasse pas cette taille (0 : jamais).",
        SettingType.Integer, "10", Min: 0, Max: 100, Unit: "Go", Order: 721);
}
