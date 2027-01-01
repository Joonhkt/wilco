using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Services;

/// <summary>"SDN.Audit right" check: without it, Proxmox returns empty zones and VNets, without error.</summary>
internal sealed partial class HealthService
{
    /// <summary>First time a reread saw pending SDN changes, per datacenter (in memory: a restart starts the delay over).</summary>
    private readonly ConcurrentDictionary<string, DateTimeOffset> _SdnPendingSince = new(StringComparer.Ordinal);

    /// <summary>
    ///     "SDN changes not applied": zones, VNets or subnets saved but not applied for longer than the
    ///     "sdn.sante.non-applique" delay. Unreadable reading: said in "Checks not done", except where the SDN is not installed (404, 501).
    /// </summary>
    private async Task CheckSdnPendingAsync(ProxmoxClient reader, DatacenterRecord dc, AddFinding add, List<LocalText> skipped, CancellationToken ct)
    {
        int pending;
        try
        {
            pending = await SdnPendingCountAsync(reader, ct);
        }
        catch (ApiException ex)
        {
            logger.LogInformation("Changements SDN de {Datacenter} illisibles pour la Santé : {Message}", dc.Name, ex.Message);
            if (ex is not ProxmoxApiException { ProxmoxStatus: 404 or 501 })
                skipped.Add(LocalText.Format(() => Messages.Sante_CheckFailed, dc.Name, new LocalText(() => Messages.Sante_Check_SdnPending), ex.Text));
            return;
        }

        var now = time.GetUtcNow();
        if (pending == 0)
        {
            _SdnPendingSince.TryRemove(dc.Id, out _);
            return;
        }

        var since = _SdnPendingSince.GetOrAdd(dc.Id, now);
        if (!SdnRules.PendingTooLong(pending, since, now, TimeSpan.FromHours(settings.GetInteger(SdnSettings.PendingWarningHours))))
            return;
        AddAll(add, () => [SdnPendingFinding(dc, pending, (int)(now - since).TotalHours)]);
    }

    /// <summary>Pending changes: zones, VNets and subnets read with <c>pending=1</c> (like the SDN page).</summary>
    private static async Task<int> SdnPendingCountAsync(ProxmoxClient reader, CancellationToken ct)
    {
        var query = new Dictionary<string, string?> { ["pending"] = "1" };
        var zones = SdnParsers.Zones(await reader.GetAsync<JsonElement>("cluster/sdn/zones", query, ct));
        var vnets = SdnParsers.Vnets(await reader.GetAsync<JsonElement>("cluster/sdn/vnets", query, ct));
        var count = zones.Count(z => z.Change != SdnChange.None) + vnets.Count(v => v.Change != SdnChange.None);
        foreach (var vnet in vnets.Where(v => v.Change != SdnChange.Deleted))
            count += SdnParsers.Subnets(vnet.Name, await reader.GetAsync<JsonElement>($"cluster/sdn/vnets/{Uri.EscapeDataString(vnet.Name)}/subnets", query, ct))
                .Count(s => s.Change != SdnChange.None);
        return count;
    }

    /// <summary>"SDN changes not applied" item of a datacenter (pure core): warning to the SDN tab, where "Set up" opens Apply.</summary>
    internal static HealthFindingDto SdnPendingFinding(DatacenterRecord dc, int pending, int hours) => new()
    {
        Severity = HealthSeverity.Warning,
        Check = HealthCheckIds.SdnPending,
        Category = Messages.Sante_Category_Datacenter,
        Title = string.Format(CultureInfo.CurrentCulture, Messages.Sante_SdnPending, pending, dc.Name),
        Detail = string.Format(CultureInfo.CurrentCulture, Messages.Sante_SdnPendingDetail, hours),
        DatacenterName = dc.Name,
        Link = AppLinks.Sdn(dc.Id)
    };

    /// <summary>
    ///     Token without SDN.Audit (GET /access/permissions?path=/sdn/zones): the SDN page, the datacenter page and "New VM" then see
    ///     no zone and no VNet. Warning if the SDN shows otherwise on an online node (applied zones, "vnet"
    ///     interfaces of its network configuration), mere information otherwise (a datacenter without SDN loses nothing). Unreadable
    ///     rights: nothing is asserted.
    /// </summary>
    private static async Task CheckSdnAuditAsync(ProxmoxClient reader, DatacenterRecord dc, IReadOnlyList<NodeSummary> nodes, AddFinding add, ILogger logger,
        CancellationToken ct)
    {
        var privileges = await SdnService.SdnPrivilegesAsync(reader, dc, logger, ct);
        if (!SdnRules.AuditMissing(privileges))
            return;
        var seen = await SdnSeenOnNodeAsync(reader, nodes, logger, ct);
        AddAll(add, () => SdnAuditFinding(dc, privileges, seen) is { } finding ? [finding] : []);
    }

    /// <summary>Does the SDN show on the first online node (applied zones, "vnet" interfaces)? Unreadable: no.</summary>
    private static async Task<bool> SdnSeenOnNodeAsync(ProxmoxClient reader, IReadOnlyList<NodeSummary> nodes, ILogger logger, CancellationToken ct)
    {
        if (nodes.FirstOrDefault(n => n.Online) is not { } node)
            return false;
        try
        {
            var zones = SdnParsers.NodeZones(await reader.GetAsync<JsonElement>($"nodes/{Uri.EscapeDataString(node.Name)}/sdn/zones", ct: ct));
            var network = SdnParsers.NodeVnets(await reader.GetAsync<JsonElement>($"nodes/{Uri.EscapeDataString(node.Name)}/network", ct: ct));
            return zones.Count > 0 || network.Count > 0;
        }
        catch (ApiException ex)
        {
            logger.LogInformation("SDN de {Node} illisible pour la Santé : {Message}", node.Name, ex.Message);
            return false;
        }
    }

    /// <summary>
    ///     "SDN.Audit right missing" item of a datacenter (pure core): warning when the SDN shows on the nodes
    ///     (<paramref name="sdnSeen" />), information otherwise; null if the token has the right or if its rights are unreadable.
    /// </summary>
    internal static HealthFindingDto? SdnAuditFinding(DatacenterRecord dc, IReadOnlySet<string>? privileges, bool sdnSeen) =>
        !SdnRules.AuditMissing(privileges)
            ? null
            : new HealthFindingDto
            {
                Severity = sdnSeen ? HealthSeverity.Warning : HealthSeverity.Info,
                Check = HealthCheckIds.SdnAudit,
                Category = Messages.Sante_Category_Datacenter,
                Title = string.Format(CultureInfo.CurrentCulture, Messages.Sante_SdnAudit, dc.Name),
                Detail = sdnSeen ? Messages.Sante_SdnAuditDetail : Messages.Sante_SdnAuditDetailUnseen,
                DatacenterName = dc.Name,
                Link = AppLinks.Sdn(dc.Id)
            };
}
