using System.Globalization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Data;

namespace Wilco.Api.Services;

/// <summary>
///     Withdrawn application packages: their checksum has changed since the first check, they are no longer offered or installed.
///     One Health point for the whole application, carried by the first block; "Check" remains in Settings › Clients.
/// </summary>
internal sealed class AppPackagesHealthContribution(IDbContextFactory<WilcoDbContext> contexts, IDatacenterRepository datacenters) : IHealthContribution
{
    private static readonly string _Link = $"/settings?g={SettingGroups.Slug(SettingGroups.Clients)}#app-packages";

    public string Name => Messages.Sante_Check_AppPackageWithdrawn;

    public async Task CheckDatacenterAsync(DatacenterRecord dc, HealthService.AddFinding add, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(dc);
        ArgumentNullException.ThrowIfNull(add);
        var targets = HealthResults.Targets(await datacenters.GetAllAsync(ct), []);
        if ((targets.Count > 0 ? targets[0].Record : null) is not { } first || first.Id != dc.Id)
            return;
        await using var db = await contexts.CreateDbContextAsync(ct);
        var withdrawn = await db.AppPackages.AsNoTracking().Where(p => p.Withdrawn).OrderBy(p => p.Name).ThenBy(p => p.Version)
            .Select(p => new { p.Name, p.Version, p.Url }).ToListAsync(ct);
        if (withdrawn.Count == 0)
            return;
        add(new HealthService.AlertId(HealthCheckIds.AppPackageWithdrawn), HealthSeverity.Warning, () => Messages.Sante_Category_Security,
            () => string.Format(CultureInfo.CurrentCulture, Words.Of(withdrawn.Count, Messages.Health_AppPackageWithdrawn_One, Messages.Health_AppPackageWithdrawn_Many),
                withdrawn.Count), () => Messages.Health_AppPackageWithdrawn_Detail, _Link,
            () => [.. withdrawn.Select(p => new HealthItemDto { Label = $"{p.Name} {p.Version}", Link = _Link, Note = TextRules.ShownAddress(p.Url) })]);
    }
}
