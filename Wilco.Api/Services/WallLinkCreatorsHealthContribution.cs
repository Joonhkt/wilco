using System.Globalization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Wilco.Api.Configuration;
using Wilco.Api.Data;

namespace Wilco.Api.Services;

/// <summary>
///     Wall screen links created by an Entra ID or configuration account (rights taken from the token: the database does not know whether
///     the person has left) whose creator has done nothing in wilco for the configured time: one Health item for the whole application,
///     carried by the first block; each link with its wall, its creator and last activity (audit log). "Revoke" stays on the wall page.
/// </summary>
internal sealed class WallLinkCreatorsHealthContribution(IDbContextFactory<WilcoDbContext> contexts, IDatacenterRepository datacenters, ISettingsService settings,
    IOptions<AuthenticationModeOptions> authMode, TimeProvider time) : IHealthContribution
{
    public string Name => Messages.Sante_Check_WallLinkCreatorIdle;

    public async Task CheckDatacenterAsync(DatacenterRecord dc, HealthService.AddFinding add, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(dc);
        ArgumentNullException.ThrowIfNull(add);
        var targets = HealthResults.Targets(await datacenters.GetAllAsync(ct), []);
        if ((targets.Count > 0 ? targets[0].Record : null) is not { } first || first.Id != dc.Id)
            return;
        var now = time.GetUtcNow();
        var days = (int)settings.GetInteger(DashboardSettings.WallLinkCreatorIdleDays);
        await using var db = await contexts.CreateDbContextAsync(ct);
        var links = await db.WallLinks.AsNoTracking().Where(l => l.RevokedAt == null && l.ExpiresAt > now)
            .Join(db.Walls.AsNoTracking(), l => l.WallId, w => w.Id, (l, w) => new { l.Label, l.CreatedById, l.CreatedBy, l.CreatedAt, Wall = w.Name, w.Title })
            .ToListAsync(ct);
        var tokenBorne = links.Where(l => AccountRules.KindOf(l.CreatedById, authMode.Value.IsDev) is AccountKind.Entra or AccountKind.Configuration or AccountKind.Development)
            .ToList();
        if (tokenBorne.Count == 0)
            return;
        var creators = tokenBorne.Select(l => l.CreatedById).Distinct(StringComparer.Ordinal).ToList();
        var activity = await db.AuditLog.AsNoTracking().Where(a => creators.Contains(a.UserId)).GroupBy(a => a.UserId)
            .Select(g => new { UserId = g.Key, Last = g.Max(a => a.Timestamp) }).ToDictionaryAsync(a => a.UserId, a => (DateTimeOffset?)a.Last, StringComparer.Ordinal, ct);
        var idle = tokenBorne.Where(l => WallLinkRules.CreatorIdle(AccountRules.KindOf(l.CreatedById, authMode.Value.IsDev), activity.GetValueOrDefault(l.CreatedById),
            l.CreatedAt, now, days)).OrderBy(l => l.Title, StringComparer.CurrentCultureIgnoreCase).ToList();
        if (idle.Count == 0)
            return;
        add(new HealthService.AlertId(HealthCheckIds.WallLinkCreatorIdle), HealthSeverity.Warning, () => Messages.Sante_Category_Security,
            () => string.Format(CultureInfo.CurrentCulture, Words.Of(idle.Count, Messages.Health_WallLinkCreatorIdle_One, Messages.Health_WallLinkCreatorIdle_Many), idle.Count, days), () => Messages.Health_WallLinkCreatorIdle_Detail,
            $"/reports/walls/{Uri.EscapeDataString(idle[0].Wall)}",
            () => [.. idle.Select(l => new HealthItemDto
            {
                Label = $"{l.Title} · {l.Label}", Link = $"/reports/walls/{Uri.EscapeDataString(l.Wall)}",
                Note = string.Format(CultureInfo.CurrentCulture, Messages.Health_WallLinkCreatorIdle_Item, l.CreatedBy,
                    (activity.GetValueOrDefault(l.CreatedById) ?? l.CreatedAt).ToLocalTime().ToString("d", CultureInfo.CurrentCulture))
            })]);
    }
}
