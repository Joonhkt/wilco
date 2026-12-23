using Entities.Models;

namespace Entities.Settings;

/// <summary>"Change the CPU" of several VMs (Tools › Bulk VMs).</summary>
public static class CpuBulkSettings
{
    public static readonly SettingDefinition Parallelism = new(
        "outils.cpu-masse.paralleles", SettingGroups.Operations, "Changer le CPU : VM changées en même temps",
        "VM dont le CPU est écrit (et la VM redémarrée si demandé) en parallèle dans un même lancement de l'outil.",
        SettingType.Integer, "2", Min: 1, Max: 10, Unit: "VM", Order: 300);
}
