using System.Globalization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Data;

namespace Wilco.Api.Services;

/// <summary>
///     A VM moved to another pool by Proxmox that removes access for people or keys through an object group (audit line 92·84):
///     a Health (and bell) item for the set period, never when nobody loses their view. Carried by the first datacenter, with
///     each VM and its datacenter; the detail of who is read in the log.
/// </summary>
internal sealed class PoolChangeHealthContribution(IAuditRepository auditLog, IDatacenterRepository datacenters, ISettingsService settings,
    TimeProvider time) : IHealthContribution
{
    private const string LoseMarker = nameof(Messages.ObjectGroups_PoolChange_Loses);

    /// <summary>VMs shown in the item's list (the title counts them all) and audit pages read at most (200 lines each).</summary>
    private const int MaxShown = 50;
    private const int MaxAuditPages = 25;

    public string Name => Messages.Sante_Check_PoolChangeLoss;

    public async Task CheckDatacenterAsync(DatacenterRecord dc, HealthService.AddFinding add, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(dc);
        ArgumentNullException.ThrowIfNull(add);
        var targets = HealthResults.Targets(await datacenters.GetAllAsync(ct), []);
        if ((targets.Count > 0 ? targets[0].Record : null) is not { } first || first.Id != dc.Id)
            return;
        var since = time.GetUtcNow().AddDays(-(int)settings.GetInteger(RightsSettings.PoolChangeAlertDays));
        // The log is read page after page (technical safety bound): the moves that cause access loss are mixed with the others.
        var moved = new List<AuditEntryDto>();
        long? before = null;
        for (var pages = 0; pages < MaxAuditPages; pages++)
        {
            var page = await auditLog.QueryAsync(new AuditQuery { Action = AuditActions.ObjectGroupPoolChange, From = since, PageSize = 200, Before = before }, ct);
            moved.AddRange(page.Items.Where(a => a.DetailParts?.Contains(LoseMarker, StringComparison.Ordinal) == true));
            if (page.NextCursor is not { } next)
                break;
            before = next;
        }

        // A VM moved twice counts once (most recent first); the title counts all VMs, the list shown is bounded.
        var all = moved.OrderByDescending(a => a.Timestamp).DistinctBy(a => (a.EntityName, a.DatacenterName))
            .Select(a => new { a.EntityName, a.DatacenterName, a.Timestamp }).ToList();
        if (all.Count == 0)
            return;
        var rows = all.Take(MaxShown).ToList();
        add(new HealthService.AlertId(HealthCheckIds.PoolChangeLoss), HealthSeverity.Warning, () => Messages.Sante_Category_Security,
            () => string.Format(CultureInfo.CurrentCulture, Words.Of(all.Count, Messages.Health_PoolChangeLoss_One, Messages.Health_PoolChangeLoss_Many), all.Count),
            () => Messages.Health_PoolChangeLoss_Detail, "/audit",
            () => [.. rows.Select(r => new HealthItemDto
            {
                Label = $"{r.EntityName} · {r.DatacenterName}", Link = "/audit",
                Note = DisplayFormat.DateTimeMinutes(r.Timestamp)
            })]);
    }
}
