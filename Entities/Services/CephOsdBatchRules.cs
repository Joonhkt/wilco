using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using static Entities.Localization.Text;

namespace Entities.Services;

/// <summary>
///     "Add disks" (Ceph page, pure core, tested): free disks from several nodes become OSDs, one by one, each one awaited up and in
///     before the next; the first failure stops the rest. Refused when Ceph is not healthy or is paused: a new OSD triggers a
///     rebalance that must be able to run. The API revalidates the request against the re-read plan (disks still free).
/// </summary>
public static class CephOsdBatchRules
{
    /// <summary>
    ///     The open dialog re-reads the plan once nothing refuses any more (Ceph became healthy again while it was open): it has neither a plan
    ///     nor a displayed error, and no read is in progress.
    /// </summary>
    public static bool ShouldLoadPlan(bool open, bool refused, bool planRead, bool failed, bool reading) => open && !refused && !planRead && !failed && !reading;

    /// <summary>
    ///     All the reasons to refuse: Ceph unreadable or in error, PGs not clean, OSDs down, Ceph paused (noout, norebalance…) or
    ///     recovery suspended. Empty: possible.
    /// </summary>
    public static IReadOnlyList<string> Refusals(CephOverviewDto overview)
    {
        ArgumentNullException.ThrowIfNull(overview);
        if (!overview.Available)
            return [Messages.CephOsd_Health_Unreadable];
        var reasons = new List<string>();
        if (overview.Health == CephHealth.Err)
            reasons.Add(Messages.CephSites_HealthErr);
        reasons.AddRange(CephSetupRules.HealthIssues(overview, -1));
        var flags = overview.Flags.Select(f => f.Name).ToHashSet(StringComparer.Ordinal);
        if (CephPauseRules.IsPaused(flags))
            reasons.Add(F(Messages.CephOsdBatch_Paused, string.Join(", ", CephPauseRules.All.Where(flags.Contains))));
        else if (CephSetupRules.RecoveryFlags.Where(flags.Contains).ToList() is { Count: > 0 } blocking)
            reasons.Add(F(Messages.CephOsd_RecoveryFlags, string.Join(", ", blocking)));
        if (CephSetupRules.StuckFlags(flags, CephSetupRules.AddFlags) is { } stuck)
            reasons.Add(stuck);
        return reasons;
    }

    /// <summary>
    ///     Request invalid against the plan (null: valid): no disk, duplicate disk, unknown class, node where Ceph is not ready, disk
    ///     no longer free.
    /// </summary>
    public static string? Validate(CephOsdBatchRequest request, CephSetupPlanDto plan)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(plan);
        if (request.Disks.Count == 0)
            return Messages.CephOsdBatch_None;
        // Empty node or path: a required field, reported as such, before any read of the free disks.
        foreach (var disk in request.Disks)
        {
            if (string.IsNullOrWhiteSpace(disk.Node))
                return F(Messages.Error_Validation_FieldRequired, "node");
            if (string.IsNullOrWhiteSpace(disk.DevPath))
                return F(Messages.Error_Validation_FieldRequired, "devPath");
        }

        if (!string.IsNullOrWhiteSpace(request.DeviceClass) && !NodeSshRules.OsdDeviceClasses.Contains(request.DeviceClass.Trim(), StringComparer.Ordinal))
            return F(Messages.CephOsdBatch_BadClass, request.DeviceClass.Trim());
        // Encryption: Hardware (SED) or Ceph (dm-crypt), never both.
        if (request.Hardware && request.Encrypted)
            return Messages.CephOsdBatch_HardwareAndCeph;
        // "Locking enabled" does not prove that the disk locks on power loss; without confirmation, dm-crypt.
        if (!DiskSedRules.HardwareRangeAccepted(request.Hardware, request.HardwareRangeConfirmed))
            return Messages.CephOsdBatch_HardwareRangeUnconfirmed;
        // Separate DB/WAL: a whole disk, never one of the disks of the OSDs being created.
        foreach (var separate in new[] { request.DbDevice, request.WalDevice }.Where(d => !string.IsNullOrWhiteSpace(d)))
        {
            if (NodeSshRules.OsdDiskArgument(separate!.Trim()) is null)
                return F(Messages.CephOsdBatch_BadDbDevice, separate.Trim());
            if (request.Disks.Any(d => d.DevPath == separate.Trim()))
                return F(Messages.CephOsdBatch_DbIsOsd, separate.Trim());
        }

        if (request.Disks.GroupBy(d => (d.Node, d.DevPath)).FirstOrDefault(g => g.Count() > 1) is { } twice)
            return F(Messages.CephOsdBatch_Twice, NodePlanRules.ShortDevice(twice.Key.DevPath), twice.Key.Node);
        foreach (var disk in request.Disks)
        {
            var node = plan.Nodes.FirstOrDefault(n => n.Name == disk.Node);
            if (node is not { State: CephNodeState.Ready })
                return F(Messages.CephOsdBatch_NodeNotReady, disk.Node);
            if (node.FreeDisks.All(d => d.DevPath != disk.DevPath))
                return F(Messages.CephOsdBatch_NotFree, NodePlanRules.ShortDevice(disk.DevPath), disk.Node);
            if (IsAnother(disk, node))
                return F(Messages.CephOsd_DiskChanged, NodePlanRules.ShortDevice(disk.DevPath), disk.Node);
        }

        return null;
    }

    /// <summary>The free disk that has this name now is not the one shown (other serial number, or none any more).</summary>
    public static bool IsAnother(CephDiskRef disk, CephSetupNodeDto node)
    {
        ArgumentNullException.ThrowIfNull(disk);
        ArgumentNullException.ThrowIfNull(node);
        return !string.IsNullOrEmpty(disk.Serial) && node.FreeDisks.FirstOrDefault(d => d.DevPath == disk.DevPath) is { } now
               && !string.Equals(now.Serial, disk.Serial, StringComparison.Ordinal);
    }

    /// <summary>Disk ticked in the plan shown, with its serial number (compared again at the launch).</summary>
    public static CephDiskRef Shown(CephSetupPlanDto? plan, string node, string devPath) => new()
    {
        Node = node, DevPath = devPath,
        Serial = plan?.Nodes.FirstOrDefault(n => n.Name == node)?.FreeDisks.FirstOrDefault(d => d.DevPath == devPath)?.Serial
    };

    /// <summary>Creation order: node after node (by name), then disk by disk.</summary>
    public static IReadOnlyList<CephDiskRef> Order(IEnumerable<CephDiskRef> disks) =>
        disks.OrderBy(d => d.Node, StringComparer.Ordinal).ThenBy(d => d.DevPath, StringComparer.Ordinal).ToList();

    /// <summary>Nodes where a free disk can become an OSD (Ceph ready, at least one free disk), by name.</summary>
    public static IReadOnlyList<CephSetupNodeDto> Nodes(CephSetupPlanDto plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        return plan.Nodes.Where(n => n.State == CephNodeState.Ready && n.FreeDisks.Count > 0).OrderBy(n => n.Name, StringComparer.Ordinal).ToList();
    }

    /// <summary>Sentence on how the OSDs get created: through the SSH key, or by hand on nodes without a key (command to copy). Null: no disk.</summary>
    public static string? WayNote(IEnumerable<CephDiskRef> disks, CephSetupPlanDto plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var nodes = disks.Select(d => d.Node).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        if (nodes.Count == 0)
            return null;
        var manual = nodes.Where(n => plan.Nodes.FirstOrDefault(p => p.Name == n) is not { OsdBySsh: true }).ToList();
        return manual.Count == 0 ? Messages.CephOsd_Way_Ssh : F(Messages.CephOsd_Way_Manual, ObjectList.Block(manual));
    }
}
