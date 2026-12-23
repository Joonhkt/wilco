using System.Text.Json;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Validation;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>
///     Orphan OSD of a disk (node page, "Wipe"): LVM group ceph-… that is no longer in the cluster, read again and checked before the wipe.
///     Rules: <see cref="CephOrphanRules" />.
/// </summary>
internal sealed partial class CephSetupService
{
    public async Task<CephOrphanInfoDto> OrphanInfoAsync(string datacenterId, string node, string disk, CancellationToken ct)
    {
        var (datacenter, devPath) = await OrphanTargetAsync(datacenterId, node, disk, ct);
        var (osds, _, check) = await CheckOrphanAsync(datacenter, node, devPath, ct);
        var running = Running(datacenter.Id);
        return new CephOrphanInfoDto
        {
            Node = node, DevPath = devPath, OsdIds = osds, VolumeGroup = check.Group, Reasons = check.Reasons, RunningJobId = running?.Id,
            RunningJobTitle = running?.Title
        };
    }

    public async Task<JobDto> WipeOrphanAsync(string datacenterId, string node, string disk, CephOrphanWipeRequest request, AppUser user, CancellationToken ct)
    {
        var (datacenter, devPath) = await OrphanTargetAsync(datacenterId, node, disk, ct);
        var name = NodePlanRules.ShortDevice(devPath);
        // Destructive action: the disk name typed again, checked again here (a direct call does not bypass it).
        if (!CephOrphanRules.IsConfirmed(request.Confirm, devPath))
            throw ApiException.Validation(F(Messages.CephOsd_Confirm, name));
        EnsureIdle(datacenter.Id);
        var (_, _, check) = await CheckOrphanAsync(datacenter, node, devPath, ct);
        if (!check.Allowed)
            throw ApiException.InvalidState(F(Messages.CephOrphan_Refused, string.Join(Words.Semicolon, check.Reasons)));

        // The wipe is checked again by the step itself, just before the group is deleted.
        var step = new JobStep(F(Messages.CephOrphan_Step, name), (context, token) =>
            WipeOrphanNowAsync(datacenter, user, AuditActions.CephOsd, node, devPath, true, context, token, wait: false));
        return await LaunchAsync(datacenter.Id, () => jobs.StartAsync(ToolIds.CephOsd, F(Messages.CephOrphan_Title, name, node), datacenter, user, [step], 1,
            AppLinks.Node(datacenter.Id, node)), ct);
    }

    /// <summary>Datacenter, node of the datacenter and whole disk ("sdd" → /dev/sdd) of a request on an orphan OSD.</summary>
    private async Task<(DatacenterRecord Datacenter, string DevPath)> OrphanTargetAsync(string datacenterId, string node, string disk, CancellationToken ct)
    {
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        if (ProxmoxValidator.NodeName(node) is not null || (await inventory.GetNodesAsync(datacenter, ct)).All(n => n.Name != node))
            throw ApiException.NotFound(F(Messages.Maintenance_NodeNotFound, node, datacenter.Name));
        return (datacenter, CephOrphanRules.DevPathOf(disk) ?? throw ApiException.Validation(F(Messages.CephOrphan_BadDisk, disk)));
    }

    /// <summary>Disk read again (OSD it carries), OSDs of the cluster, LVM groups of the node, and what the wipe would do
    /// (<see cref="CephOrphanRules.Check" />). </summary>
    private async Task<(IReadOnlyList<int> Osds, IReadOnlySet<int>? Cluster, CephOrphanCheck Check)> CheckOrphanAsync(DatacenterRecord datacenter, string node,
        string devPath, CancellationToken ct)
    {
        var reader = clients.CreateReader(datacenter);
        var disks = await reader.GetAsync<List<PveDisk>>($"nodes/{node}/disks/list", ct: ct);
        var disk = disks.FirstOrDefault(d => d.DevPath == devPath)
                   ?? throw ApiException.NotFound(F(Messages.CephOrphan_UnknownDisk, NodePlanRules.ShortDevice(devPath), node));
        var osds = CephSetupRules.OsdsOn(disk.OsdId, disk.OsdIds);
        var cluster = await ClusterOsdsAsync(datacenter, ct);
        var groups = await ReadGroupsAsync(reader, node, ct);
        return (osds, cluster, CephOrphanRules.Check(devPath, osds, cluster, groups));
    }

    /// <summary>
    ///     Wipes the disk of an orphan OSD: everything checked again just before, then DELETE /nodes/{node}/disks/lvm/{vg}?cleanup-disks=1 by the
    ///     armed client (audited, task tracked). <paramref name="required" /> false (before a creation): nothing to do if the disk carries
    ///     no OSD, if Ceph is unreadable or if its OSD is still in the cluster (the creation will say so); otherwise a refusal fails the step.
    ///     <paramref name="wait" />: waits for the end of the task (step that chains on), otherwise returns its UPID (the job waits for it).
    /// </summary>
    private async Task<string?> WipeOrphanNowAsync(DatacenterRecord datacenter, AppUser user, string action, string node, string devPath, bool required,
        JobStepContext context, CancellationToken ct, bool wait = true)
    {
        var (osds, cluster, check) = await CheckOrphanAsync(datacenter, node, devPath, ct);
        if (!required && (osds.Count == 0 || cluster is null || osds.Any(cluster.Contains)))
            return null;
        if (!check.Allowed)
            throw ApiException.InvalidState(F(Messages.CephOrphan_Refused, string.Join(Words.Semicolon, check.Reasons)));

        var name = NodePlanRules.ShortDevice(devPath);
        var group = check.Group!;
        var upid = await WriteAsync(datacenter, user, action, node, F(Messages.CephOrphan_Audit, name, ObjectList.Block(osds.Select(CephSetupRules.OsdName)), group),
            w => w.DeleteAsync($"nodes/{node}/disks/lvm/{Uri.EscapeDataString(group)}", new Dictionary<string, string?> { ["cleanup-disks"] = "1" }, ct));
        await context.ReportAsync(F(Messages.CephOrphan_Wiped, name, group));
        if (!wait || upid is null)
            return wait ? null : upid;
        var task = await tracker.WaitAsync(upid, ct);
        if (task.State is not (TaskState.Ok or TaskState.Warning))
            throw ApiException.InvalidState(F(Messages.CephOrphan_Failed, name, task.ExitStatus));
        return null;
    }

    /// <summary>OSDs of the cluster according to the Ceph view read again (<see cref="CephOrphanRules.ClusterOsds" />); null: unreadable.</summary>
    private async Task<IReadOnlySet<int>?> ClusterOsdsAsync(DatacenterRecord datacenter, CancellationToken ct)
    {
        try
        {
            var overview = await ceph.GetOverviewAsync(datacenter.Id, true, ct);
            return CephOrphanRules.ClusterOsds(overview.Installed, overview.Error, overview.Osds.Total, overview.Hosts.SelectMany(h => h.Osds).Select(o => o.Id));
        }
        catch (ApiException)
        {
            return null;
        }
    }

    /// <summary>LVM groups of a node (GET /nodes/{node}/disks/lvm); null: unreadable.</summary>
    private static async Task<IReadOnlyList<LvmGroup>?> ReadGroupsAsync(ProxmoxClient reader, string node, CancellationToken ct)
    {
        try
        {
            return LvmParser.Parse(await reader.GetAsync<JsonElement>($"nodes/{node}/disks/lvm", ct: ct));
        }
        catch (ApiException)
        {
            return null;
        }
    }
}
