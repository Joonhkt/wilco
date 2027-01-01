using System.Globalization;
using System.Text.Json;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Services;

/// <summary>Health, services of a node: a failed or stopped service shows without opening the Services tab of the right node.</summary>
internal sealed partial class HealthService
{
    /// <summary>
    ///     "Failed service": one item per service and per online node (GET /nodes/{node}/services). Critical for a Proxmox service
    ///     (pveproxy, pve-cluster, corosync…), warning for the others. Refused reading: "Checks not done".
    /// </summary>
    private static async Task CheckNodeServicesAsync(ProxmoxClient reader, DatacenterRecord dc, IReadOnlyList<NodeSummary> nodes, bool clustered, AddFinding add,
        List<LocalText> skipped, CancellationToken ct)
    {
        foreach (var node in nodes.Where(n => n.Online))
        {
            JsonElement response;
            try
            {
                response = await reader.GetAsync<JsonElement>($"nodes/{Uri.EscapeDataString(node.Name)}/services", ct: ct);
            }
            catch (ApiException ex)
            {
                skipped.Add(LocalText.Format(() => Messages.Sante_Skipped_Services, dc.Name, node.Name, Reason(ex)));
                continue;
            }

            var failing = NodeParsers.Services(response, clustered).Where(s => s.Severity is not null).ToList();
            if (failing.Any(s => s.Name == Scheduler))
            {
                var running = await ActiveTasksAsync(reader, node.Name, ct);
                failing.RemoveAll(s => WaitsForGuests(s, running));
            }

            AddAll(add, () => failing.Select(s => ServiceFinding(dc, node.Name, s)));
        }
    }

    private const string Scheduler = "pvescheduler";

    /// <summary>
    ///     The Proxmox scheduler only starts once the node has started its VMs (startall task, several minutes after a boot): stopped until then, it has
    ///     not failed.
    /// </summary>
    internal static bool WaitsForGuests(NodeServiceDto service, IEnumerable<PveTaskListItem> tasks) =>
        service.Name == Scheduler && !string.Equals(service.ActiveState, "failed", StringComparison.OrdinalIgnoreCase)
                                  && tasks.Any(t => t is { Type: "startall", EndTime: null });

    /// <summary>Tasks running on a node; unreadable: none (the stopped service is then reported).</summary>
    private static async Task<IReadOnlyList<PveTaskListItem>> ActiveTasksAsync(ProxmoxClient reader, string node, CancellationToken ct)
    {
        try
        {
            return await reader.GetAsync<List<PveTaskListItem>>($"nodes/{Uri.EscapeDataString(node)}/tasks?source=active", ct: ct);
        }
        catch (ApiException)
        {
            return [];
        }
    }

    /// <summary>Item of a failed service (pure core): critical for a Proxmox service, warning otherwise; the node as a badge.</summary>
    internal static HealthFindingDto ServiceFinding(DatacenterRecord dc, string node, NodeServiceDto service) =>
        Finding(dc, HealthCheckIds.ServiceFailed, $"{node}/{service.Name}", NodeParsers.IsEssential(service.Name) ? HealthSeverity.Critical : HealthSeverity.Warning,
            Messages.Sante_Category_Node, string.Format(CultureInfo.CurrentCulture, Messages.Sante_ServiceFailed, service.Name, node),
            string.Format(CultureInfo.CurrentCulture, Messages.Sante_ServiceFailedDetail, service.Name,
                string.Equals(service.ActiveState, "failed", StringComparison.OrdinalIgnoreCase) ? Messages.Sante_ServiceState_Failed : Messages.Sante_ServiceState_Stopped),
            NodeLink(dc.Id, node, "services"),
            [new HealthItemDto { Label = node, Link = NodeLink(dc.Id, node, "services"), Note = service.Name }]);
}
