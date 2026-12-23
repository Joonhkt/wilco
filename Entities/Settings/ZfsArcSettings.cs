using Entities.Models;

namespace Entities.Settings;

/// <summary>
///     Health: ZFS cache (ARC) of a node taking too much RAM (read by "boot-facts", maintenance SSH key) and maximum proposed by "Reduce
///     the ZFS ARC": the larger of the Proxmox floor (base + per TB of pool) and the installer target (share of RAM, capped).
/// </summary>
public static class ZfsArcSettings
{
    public static readonly SettingDefinition Enabled = new(
        "sante.zfs-arc.actif", SettingGroups.Health, "ARC ZFS",
        "Signale un nœud dont le cache ZFS (ARC) prend trop de RAM et propose « Réduire l'ARC ZFS » (clé SSH de maintenance).",
        SettingType.Boolean, "true", Order: 337);

    public static readonly SettingDefinition ThresholdPercent = new(
        "sante.zfs-arc.seuil", SettingGroups.Health, "ARC ZFS : seuil d'alerte",
        "Alerte quand l'ARC dépasse cette part de la RAM du nœud et que son maximum permis aussi.",
        SettingType.Integer, "25", Min: 5, Max: 90, Unit: "%", Order: 338);

    public static readonly SettingDefinition TargetPercent = new(
        "sante.zfs-arc.cible", SettingGroups.Health, "ARC ZFS : maximum proposé",
        "Part de la RAM proposée comme maximum (installeur Proxmox 8.1 et suivants : 10 %), plafonnée ci-dessous.",
        SettingType.Integer, "10", Min: 1, Max: 90, Unit: "%", Order: 339);

    public static readonly SettingDefinition CapGib = new(
        "sante.zfs-arc.plafond", SettingGroups.Health, "ARC ZFS : plafond du maximum proposé",
        "Le maximum proposé ne dépasse pas cette taille (installeur Proxmox : 16 Go), sauf si le plancher est plus haut.",
        SettingType.Integer, "16", Min: 1, Max: 4096, Unit: "Go", Order: 339);

    public static readonly SettingDefinition BaseGib = new(
        "sante.zfs-arc.base", SettingGroups.Health, "ARC ZFS : plancher de base",
        "Proxmox conseille au moins 2 Go, plus le plancher par To de pool : jamais proposé ni accepté en dessous.",
        SettingType.Integer, "2", Min: 1, Max: 256, Unit: "Go", Order: 339);

    public static readonly SettingDefinition PerTibGib = new(
        "sante.zfs-arc.par-to", SettingGroups.Health, "ARC ZFS : plancher par To de pool",
        "Ajouté au plancher de base pour chaque To de pool ZFS commencé (Proxmox : 1 Go par To).",
        SettingType.Integer, "1", Min: 0, Max: 64, Unit: "Go", Order: 339);

    /// <summary>The settings read together.</summary>
    public static ZfsArcPolicy Policy(Func<SettingDefinition, long> read)
    {
        ArgumentNullException.ThrowIfNull(read);
        return new ZfsArcPolicy((int)read(ThresholdPercent), (int)read(TargetPercent), read(CapGib), read(BaseGib), read(PerTibGib));
    }
}
