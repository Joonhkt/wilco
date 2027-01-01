using Entities.Models;
using Entities.Resources;
namespace Entities.Services;

/// <summary>
///     MCP tools "Reads: Nodes and maintenance": short text of the previews and states read (maintenance, hardware, network,
///     adding and removing a node, Corosync, cluster power). Read from the fields of the API DTOs (already without secrets) through
///     <see cref="LectGeneric" />: a field whose name means a secret is never written.
/// </summary>
public static partial class InfraMcpRules
{
    /// <summary>"Reachable: yes" or "no": the answer of the check of a node to add.</summary>
    public static string NodeReachable(bool reachable) => Words.Labeled(Messages.Mcp_LectN1_Reachable, LectYesNo(reachable));

    /// <summary>A preview or a state (a DTO) then its lists, cut at the limit.</summary>
    /// <summary>Disk of a node named "sdb" or "/dev/sdb": always the /dev path that Proxmox reads.</summary>
    public static string DevicePath(string disk)
    {
        var name = (disk ?? "").Trim();
        return name.Length == 0 || name.StartsWith('/') ? name : "/dev/" + name;
    }

    /// <summary>Disk named "sdb" or "/dev/sdb": always the name alone, which the service turns back into a /dev path.</summary>
    public static string DiskName(string disk)
    {
        var name = (disk ?? "").Trim();
        return name.StartsWith("/dev/", StringComparison.Ordinal) ? name[5..] : name;
    }

    public static string NodeReport(object report, int limit)
    {
        ArgumentNullException.ThrowIfNull(report);
        return LectGeneric(report, limit);
    }

    private sealed record MaintenanceScheduleRow(int Id, string DatacenterId, string DatacenterName, string Node, string Title, DateTimeOffset RunAt, DateTimeOffset CreatedAt,
        string RequestedBy, string State, string? Message, MaintenanceRequest Maintenance);

    /// <summary>Scheduled maintenances. A started one gives the state of its job, as in the planner; "Started" when that job is not known.</summary>
    public static string MaintenanceSchedules(IReadOnlyList<ScheduledMaintenanceDto> schedules, int limit)
    {
        ArgumentNullException.ThrowIfNull(schedules);
        return NodeReport(schedules.Select(s => new MaintenanceScheduleRow(s.Id, s.DatacenterId, s.DatacenterName, s.Node, s.Title, s.RunAt, s.CreatedAt, s.RequestedBy,
            s is { State: ScheduledMaintenanceState.Done, LastJobState: { } job } ? JobShown(job, s.LastJobOnlyPassed) : ValueText(s.State), s.Message, s.Maintenance)).ToList(), limit);
    }
}
