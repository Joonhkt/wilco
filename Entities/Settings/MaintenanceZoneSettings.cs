using Entities.Models;

namespace Entities.Settings;

/// <summary>"Zone by zone" of the maintenance of the whole cluster: how many nodes of a same CRUSH location restart together.</summary>
public static class MaintenanceZoneSettings
{
    public static readonly SettingDefinition MaxNodes = new(
        "maintenance.zone.noeuds-max", SettingGroups.Operations, "Zone par zone : nœuds redémarrés ensemble au plus",
        "Tout le cluster, « Zone par zone » : une zone qui a plus de nœuds est traitée en plusieurs fois.",
        SettingType.Integer, "4", Min: 2, Max: 16, Unit: "nœuds", Order: 239);
}
