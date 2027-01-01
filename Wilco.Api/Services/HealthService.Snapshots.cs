using System.Globalization;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Services;

/// <summary>"Old snapshot" check: the VMs that drag along a snapshot older than N days.</summary>
internal sealed partial class HealthService
{
    /// <summary>
    ///     One item per datacenter: each VM (excluding templates) whose oldest snapshot is at least "sante.snapshot-ancien" days old, with its
    ///     name and age. An unreadable VM (VM.Audit right, node off) is ignored: nothing is asserted.
    /// </summary>
    private async Task CheckOldSnapshotsAsync(ProxmoxClient reader, DatacenterRecord dc, IReadOnlyList<GuestSummary> guests, AddFinding add, List<LocalText> skipped,
        CancellationToken ct)
    {
        var days = (int)settings.GetInteger(HealthSettings.SnapshotMaxDays);
        var now = time.GetUtcNow();
        var reads = (int)settings.GetInteger(HealthSettings.SnapshotReads);
        var found = new System.Collections.Concurrent.ConcurrentBag<(GuestSummary Guest, string Name, int Days)>();
        await Parallel.ForEachAsync(guests.Where(g => !g.IsTemplate), new ParallelOptions { MaxDegreeOfParallelism = reads, CancellationToken = ct },
            async (guest, token) =>
            {
                try
                {
                    var snapshots = await reader.GetAsync<List<PveSnapshot>>($"nodes/{Uri.EscapeDataString(guest.Node)}/{InventoryMapper.PathSegment(guest.Type)}/{guest.VmId}/snapshot", ct: token);
                    if (SnapshotAgeRules.Oldest(snapshots.Select(s => (s.Name, s.SnapTime)), now, days) is { } oldest)
                        found.Add((guest, oldest.Name, oldest.Days));
                }
                catch (ApiException ex)
                {
                    logger.LogDebug("Snapshots de {Guest} illisibles pour la Santé : {Message}", guest.Name, ex.Message);
                }
                catch (Exception ex) when (!ct.IsCancellationRequested)
                {
                    SkipGuest(skipped, dc, guest, () => Messages.Sante_Check_Snapshots, ex);
                }
            });
        AddAll(add, () => OldSnapshotsFinding(dc, found.OrderByDescending(f => f.Days).ThenBy(f => f.Guest.VmId).ToList(), days, MaxItems) is { } finding ? [finding] : []);
    }

    /// <summary>"Old snapshot" item of a datacenter (pure core), null if no VM drags one along: each element opens the VM's Snapshots tab.</summary>
    internal static HealthFindingDto? OldSnapshotsFinding(DatacenterRecord dc, IReadOnlyList<(GuestSummary Guest, string Name, int Days)> rows, int days, int maxItems)
    {
        if (rows.Count == 0)
            return null;
        return new HealthFindingDto
        {
            Severity = HealthSeverity.Warning,
            Check = HealthCheckIds.SnapshotOld,
            Category = Messages.Sante_Category_Vm,
            Title = string.Format(CultureInfo.CurrentCulture, rows.Count == 1 ? Messages.Sante_SnapshotOldOne : Messages.Sante_SnapshotOld, rows.Count, Words.N(days, Messages.Words_Day, Messages.Words_Days)),
            Detail = Messages.Sante_SnapshotOldDetail,
            DatacenterName = dc.Name,
            Link = AppLinks.Inventory(dc.Id),
            Items = rows.Take(maxItems).Select(r => new HealthItemDto
            {
                Label = $"{r.Guest.Name} ({r.Guest.VmId.ToString(CultureInfo.InvariantCulture)})",
                Link = AppLinks.Guest(dc.Id, r.Guest.VmId, "snapshots"),
                Note = string.Format(CultureInfo.CurrentCulture, Messages.Sante_SnapshotOldNote, r.Name, Words.N(r.Days, Messages.Words_Day, Messages.Words_Days))
            }).ToList()
        };
    }
}
