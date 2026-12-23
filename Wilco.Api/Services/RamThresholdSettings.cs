using Entities.Services;
using Entities.Settings;
using Wilco.Api.Data;

namespace Wilco.Api.Services;

/// <summary>Single RAM threshold of a node, read for a datacenter: Health and all VM placements share it.</summary>
internal static class RamThresholdSettings
{
    /// <summary>Warning and critical in force on this datacenter (its own, otherwise those of Settings).</summary>
    public static (int Warning, int Critical) RamThresholds(this ISettingsService settings, DatacenterRecord datacenter) =>
        RamThresholdRules.Resolve(datacenter.HealthThresholds, (int)settings.GetInteger(HealthSettings.NodeRamPercent),
            (int)settings.GetInteger(HealthSettings.NodeRamCriticalPercent));

    /// <summary>Share of a target node's RAM kept free by a placement on this datacenter (what exceeds the warning).</summary>
    public static int PlacementReserve(this ISettingsService settings, DatacenterRecord datacenter) =>
        RamThresholdRules.ReservePercent(settings.RamThresholds(datacenter).Warning);

    /// <summary>
    ///     Maximum RAM of a host receiving the VMs of a maintenance or an evacuation: the ceiling from Settings, never below
    ///     the warning nor above the critical of the datacenter's Health (<see cref="RamThresholdRules.MaintenanceCeiling" />); a
    ///     lasting placement (migration, return, rebalancing) keeps <see cref="PlacementReserve" />.
    /// </summary>
    public static int MaintenanceCeiling(this ISettingsService settings, DatacenterRecord datacenter) =>
        RamThresholdRules.MaintenanceCeiling(settings.RamThresholds(datacenter), (int)settings.GetInteger(MaintenanceSettings.RamCeilingPercent));

    /// <summary>Share of RAM kept free on a host receiving the VMs of a maintenance: what exceeds <see cref="MaintenanceCeiling" />.</summary>
    public static int MaintenanceReserve(this ISettingsService settings, DatacenterRecord datacenter) =>
        RamThresholdRules.ReservePercent(settings.MaintenanceCeiling(datacenter));
}
