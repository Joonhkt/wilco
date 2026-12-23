using Entities.Models;

namespace Entities.Settings;

/// <summary>
///     Boot and kernels of the nodes: Health point on the space of /boot and of the EFI partitions,
///     number of installed kernels, and purge of old kernels before the update of a maintenance.
/// </summary>
public static class BootSettings
{
    public static readonly SettingDefinition Enabled = new(
        "sante.boot.actif", SettingGroups.Health, "Démarrage et noyaux",
        "Signale un nœud sans place pour un nouveau noyau (/boot, partitions EFI) ou avec trop de noyaux installés (clé SSH de maintenance).",
        SettingType.Boolean, "true", Order: 333);

    public static readonly SettingDefinition MinFreeMb = new(
        "sante.boot.espace-min", SettingGroups.Health, "Démarrage : place libre minimale",
        "Place libre demandée pour un nouveau noyau sur /boot et les partitions EFI ; la taille d'un noyau + 20 % si elle est plus grande.",
        SettingType.Integer, "150", Min: 50, Max: 2000, Unit: "Mo", Order: 334);

    public static readonly SettingDefinition MaxKernels = new(
        "sante.boot.noyaux-max", SettingGroups.Health, "Démarrage : noyaux installés au plus",
        "Au-delà, la Santé propose « Purger les anciens noyaux » (jamais celui en cours ni le plus récent).",
        SettingType.Integer, "3", Min: 2, Max: 10, Unit: "noyaux", Order: 335);

    public static readonly SettingDefinition CacheMinutes = new(
        "sante.boot.cache", SettingGroups.Health, "Démarrage : relecture",
        "Durée pendant laquelle la place de /boot et les noyaux lus sur un nœud sont gardés avant d'être relus.",
        SettingType.Integer, "60", Min: 1, Max: 1440, Unit: "min", Order: 336);

    public static readonly SettingDefinition PurgeBeforeUpdate = new(
        "maintenance.noyaux.purger", SettingGroups.Operations, "Purger les anciens noyaux avant la mise à jour",
        "Maintenance par la clé SSH : si /boot manque de place, les anciens noyaux sont purgés juste avant apt ; l'étape ne bloque jamais.",
        SettingType.Boolean, "true", Order: 713);
}
