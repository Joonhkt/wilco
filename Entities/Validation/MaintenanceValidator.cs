using Entities.Models;
using Entities.Resources;
using Entities.Services;

namespace Entities.Validation;

/// <summary>Validation of a node maintenance request (shared: the UI shows it, the API redoes it).</summary>
public static class MaintenanceValidator
{
    /// <summary>VMs shut down during the maintenance, at most (assistant choice).</summary>
    public const int MaxShutdownVms = 500;

    /// <summary>Nodes excluded from the plan, at most (far beyond the 32 nodes of a Proxmox cluster).</summary>
    public const int MaxExcludedNodes = 64;

    /// <summary>Upper bound of parallel migrations with local disks (that of the setting).</summary>
    public const int MaxLocalDiskParallelism = 8;

    /// <summary>
    ///     Error to show, or null: at least one operation, known values, Restart or Stop (not both), parallelism between 0
    ///     (default) and the configured maximum.
    /// </summary>
    public static string? Request(MaintenanceRequest request, int maxParallelism)
    {
        ArgumentNullException.ThrowIfNull(request);
        // Lists set to null in the JSON ("excludedNodes": null): clean refusal (400), not an error at first access (500).
        if (request.ShutdownVmIds is null || request.ExcludedNodes is null || request.MoveAnywayVmIds is null
            || request.StoppedStayVmIds is null || request.RunningStayVmIds is null || request.ReturnStayVmIds is null
            || request.ReturnAnywayVmIds is null || request.DeleteSnapshotVmIds is null || request.Packages is null)
            return Messages.Maintenance_Validation_Unknown;
        if ((request.Operations & ~MaintenanceOperations.Known) != 0 || (request.ManualOperations & ~MaintenanceOperations.Known) != 0
            || request.ShutdownVmIds.Count > MaxShutdownVms || request.ShutdownVmIds.Any(id => id <= 0)
            || request.MoveAnywayVmIds.Count > MaxShutdownVms || request.MoveAnywayVmIds.Any(id => id <= 0)
            || !MaintenanceStoppedRules.IsValid(request.StoppedStayVmIds, MaxShutdownVms)
            || !MaintenanceStoppedRules.IsValid(request.RunningStayVmIds, MaxShutdownVms) || !MaintenanceStoppedRules.IsValid(request.ReturnStayVmIds, MaxShutdownVms)
            || !MaintenanceStoppedRules.IsValid(request.ReturnAnywayVmIds, MaxShutdownVms) || !MaintenanceStoppedRules.IsValid(request.DeleteSnapshotVmIds, MaxShutdownVms)
            || request.ExcludedNodes.Count > MaxExcludedNodes || request.ExcludedNodes.Any(n => NodeValidator.Name(n) is not null)
            || !Enum.IsDefined(request.Reboot) || !Enum.IsDefined(request.NonMigratable)
            || (request.UpdateMode is { } mode && !Enum.IsDefined(mode)))
            return Messages.Maintenance_Validation_Unknown;
        // Names that go into a root command: checked here, then by the script of the node. Never with another way of updating than the SSH key.
        if (request.Packages.Count > 0 && (!request.UpdateInPlace || request.UpdateMode is not (null or MaintenanceUpdateMode.Ssh)
                                           || NodeSshRules.UpgradeOnlyArgument(request.Packages) is null))
            return string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.Maintenance_Validation_Packages, NodeSshRules.PackagesMax);
        if (request.Operations == MaintenanceOperations.None)
            return Messages.Maintenance_NoOperation;
        if (request.Operations.HasFlag(MaintenanceOperations.Reboot) && request.Operations.HasFlag(MaintenanceOperations.Shutdown))
            return Messages.Maintenance_Validation_RebootOrShutdown;
        if (request.Parallelism < 0 || request.Parallelism > Math.Max(1, maxParallelism))
            return string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.Maintenance_Validation_Parallelism, Math.Max(1, maxParallelism));
        if (request.LocalDiskParallelism < 0 || request.LocalDiskParallelism > MaxLocalDiskParallelism)
            return string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.Maintenance_Validation_LocalDiskParallelism, MaxLocalDiskParallelism);
        return null;
    }
}
