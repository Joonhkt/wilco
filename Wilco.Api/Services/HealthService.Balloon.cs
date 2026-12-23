using System.Globalization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Data;

namespace Wilco.Api.Services;

internal sealed partial class HealthService
{
    /// <summary>
    ///     Non-reclaimable RAM (BalloonRules): per node, the running VMs whose balloon can give nothing back (disabled, no margin, driver
    ///     missing), when the estimated reclaimable RAM exceeds the configured threshold. Estimate only displayed: never counted as free.
    ///     VMs without a driver (Windows) carry the reason and the driver link in a note, without a button; the others are at the top of the list.
    /// </summary>
    private void CheckBalloon(DatacenterRecord dc, IReadOnlyList<NodeSummary> nodes, IReadOnlyList<GuestSummary> guests, AddFinding add)
    {
        var margin = settings.GetInteger(HealthSettings.BalloonMarginMb);
        var threshold = settings.GetInteger(HealthSettings.BalloonNotableGb) * 1024L * ByteUnits.Mib;
        foreach (var node in nodes.Where(n => n.Online).OrderBy(n => n.Name, StringComparer.Ordinal))
        {
            var rows = guests.Where(g => g is { IsRunning: true, IsTemplate: false, Type: GuestType.Qemu } && g.Node == node.Name && g.MemTotal > 0)
                .Select(g => (Guest: g, State: BalloonRules.State(g.Balloon, running: true)))
                .Where(r => r.State is BalloonState.Disabled or BalloonState.NoMargin or BalloonState.NoDriver)
                .Select(r => (r.Guest, r.State, Bytes: BalloonRules.ReclaimableBytes(r.Guest.MemTotal, r.Guest.MemUsed, margin, r.Guest.Balloon?.BalloonMb)))
                .Where(r => r.Bytes > 0)
                .OrderBy(r => r.State == BalloonState.NoDriver).ThenByDescending(r => r.Bytes).ToList();
            var total = rows.Sum(r => r.Bytes);
            if (rows.Count == 0 || total < threshold)
                continue;
            add(new(HealthCheckIds.BalloonUnused, node.Name), HealthSeverity.Info, () => Messages.Sante_Category_Node,
                () => string.Format(CultureInfo.CurrentCulture, Messages.Health_BalloonUnused, node.Name, DisplayFormat.Bytes(total), rows.Count),
                () => Messages.Health_BalloonUnusedDetail, NodeLink(dc.Id, node.Name),
                () => [.. rows.Select(r => new HealthItemDto
                {
                    Label = r.Guest.Name, Link = AppLinks.Guest(dc.Id, r.Guest.VmId),
                    Note = r.State == BalloonState.NoDriver
                        ? string.Format(CultureInfo.CurrentCulture, Messages.Health_BalloonNoDriver, BalloonRules.DriverUrl)
                        : string.Format(CultureInfo.CurrentCulture, Messages.Health_BalloonItem, DisplayFormat.Bytes(r.Bytes))
                })],
                total);
        }
    }
}
