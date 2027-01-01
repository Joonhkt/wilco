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

/// <summary>"Disk outside backup" check: the VMs with a disk that is not part of their backups.</summary>
internal sealed partial class HealthService
{
    /// <summary>
    ///     One item per datacenter (information): each VM or container (excluding templates and the "nobackup" tag) whose configuration excludes a
    ///     disk from backups (<see cref="BackupExclusionRules" />). An unreadable configuration is ignored: nothing is asserted.
    /// </summary>
    private async Task CheckBackupExclusionsAsync(ProxmoxClient reader, DatacenterRecord dc, IReadOnlyList<GuestSummary> guests, AddFinding add, List<LocalText> skipped,
        CancellationToken ct)
    {
        var reads = (int)settings.GetInteger(HealthSettings.BackupExclusionReads);
        var found = new ConcurrentBag<(GuestSummary Guest, IReadOnlyList<string> Disks)>();
        await Parallel.ForEachAsync(guests.Where(g => !g.IsTemplate && !g.Tags.Contains(BackupPolicy.ExcludeTag, StringComparer.OrdinalIgnoreCase)),
            new ParallelOptions { MaxDegreeOfParallelism = reads, CancellationToken = ct },
            async (guest, token) =>
            {
                try
                {
                    var config = PveJson.TextMap(await reader.GetAsync<JsonElement>(
                        $"nodes/{Uri.EscapeDataString(guest.Node)}/{InventoryMapper.PathSegment(guest.Type)}/{guest.VmId}/config", ct: token));
                    if (BackupExclusionRules.ExcludedDisks(guest.Type, config) is { Count: > 0 } disks)
                        found.Add((guest, disks));
                }
                catch (ApiException ex)
                {
                    logger.LogDebug("Configuration de {Guest} illisible pour la Santé : {Message}", guest.Name, ex.Message);
                }
                catch (Exception ex) when (!ct.IsCancellationRequested)
                {
                    SkipGuest(skipped, dc, guest, () => Messages.Sante_Check_BackupExclusions, ex);
                }
            });
        AddAll(add, () => BackupExclusionsFinding(dc, found.OrderBy(f => f.Guest.VmId).ToList(), MaxItems) is { } finding ? [finding] : []);
    }

    /// <summary>"Disk outside backup" item of a datacenter (pure core), null if no VM has one: each element opens the VM page.</summary>
    internal static HealthFindingDto? BackupExclusionsFinding(DatacenterRecord dc, IReadOnlyList<(GuestSummary Guest, IReadOnlyList<string> Disks)> rows, int maxItems)
    {
        if (rows.Count == 0)
            return null;
        return new HealthFindingDto
        {
            Severity = HealthSeverity.Info,
            Check = HealthCheckIds.DiskNotBackedUp,
            Category = Messages.Sante_Category_Backups,
            Title = rows.Count == 1
                ? string.Format(CultureInfo.CurrentCulture, Messages.Sante_DiskNotBackedUpOne, rows[0].Guest.Name)
                : string.Format(CultureInfo.CurrentCulture, Messages.Sante_DiskNotBackedUp, rows.Count),
            Detail = Messages.Sante_DiskNotBackedUpDetail,
            DatacenterName = dc.Name,
            Link = AppLinks.Inventory(dc.Id),
            Items = rows.Take(maxItems).Select(r => new HealthItemDto
            {
                Label = $"{r.Guest.Name} ({r.Guest.VmId.ToString(CultureInfo.InvariantCulture)})",
                Link = AppLinks.Guest(dc.Id, r.Guest.VmId),
                Note = string.Join(", ", r.Disks)
            }).ToList()
        };
    }
}
