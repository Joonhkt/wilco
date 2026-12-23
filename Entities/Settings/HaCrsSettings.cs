using Entities.Models;

namespace Entities.Settings;

/// <summary>Health advice on the placement of HA VMs ("crs: ha").</summary>
public static class HaCrsSettings
{
    public static readonly SettingDefinition Advice = new(
        "sante.ha.crs-conseil", SettingGroups.Health, "Placement des VM sous HA",
        "Signale un cluster dont les VM sous HA sont placées en « basic », sans tenir compte de leur RAM.",
        SettingType.Boolean, "true", Order: 970);
}
