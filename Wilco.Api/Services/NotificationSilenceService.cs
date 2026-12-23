using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;

namespace Wilco.Api.Services;

/// <summary>
///     "Silence notifications" of a datacenter: end of the silence kept in the database (1 h, 4 h or until the next 8 a.m., at most the
///     duration
///     in Settings); the notification engine skips this datacenter until then. Audited.
/// </summary>
public interface INotificationSilenceService
{
    Task<NotificationSilenceDto> GetAsync(string datacenterId, CancellationToken ct);
    Task<NotificationSilenceDto> SetAsync(string datacenterId, NotificationSilenceRequest request, AppUser user, CancellationToken ct);
    Task<NotificationSilenceDto> ClearAsync(string datacenterId, AppUser user, CancellationToken ct);

    /// <summary>
    ///     Names of the datacenters whose notifications are silenced at this moment: the single control point of the engine and of one-off sends.
    ///     Database unreadable: none (the send goes out, the silence is a convenience).
    /// </summary>
    Task<IReadOnlySet<string>> SilencedNamesAsync(CancellationToken ct);

    /// <summary>
    ///     Among the silenced datacenters, those whose silence lets critical events through (box checked when silencing); database
    ///     unreadable: none.
    /// </summary>
    Task<IReadOnlySet<string>> CriticalPassNamesAsync(CancellationToken ct);
}

internal sealed class NotificationSilenceService(
    IInventoryService inventory,
    IDatacenterRepository datacenters,
    IDbContextFactory<WilcoDbContext> contexts,
    IAuditService audit,
    ISettingsService settings,
    TimeProvider time,
    ILogger<NotificationSilenceService> logger) : INotificationSilenceService
{
    public async Task<NotificationSilenceDto> GetAsync(string datacenterId, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = await db.NotificationSilences.AsNoTracking().FirstOrDefaultAsync(r => r.DatacenterId == datacenterId, ct);
        return row is null || row.Until <= time.GetUtcNow() ? new NotificationSilenceDto() : new NotificationSilenceDto { Until = row.Until, SetBy = row.SetBy, AllowCritical = row.AllowCritical };
    }

    public Task<IReadOnlySet<string>> SilencedNamesAsync(CancellationToken ct) => NamesAsync(false, ct);

    public Task<IReadOnlySet<string>> CriticalPassNamesAsync(CancellationToken ct) => NamesAsync(true, ct);

    private async Task<IReadOnlySet<string>> NamesAsync(bool criticalPassOnly, CancellationToken ct)
    {
        try
        {
            await using var db = await contexts.CreateDbContextAsync(ct);
            var rows = await db.NotificationSilences.AsNoTracking().Where(r => r.Until > time.GetUtcNow() && (!criticalPassOnly || r.AllowCritical)).ToListAsync(ct);
            if (rows.Count == 0)
                return new HashSet<string>(StringComparer.Ordinal);
            var names = (await datacenters.GetAllAsync(ct)).ToDictionary(d => d.Id, d => d.Name, StringComparer.Ordinal);
            return NotificationEngineRules.Silenced(rows.Where(r => names.ContainsKey(r.DatacenterId)).Select(r => (names[r.DatacenterId], r.Until)), time.GetUtcNow());
        }
        // Any read failure (Npgsql included), except the caller's cancellation: no silence, the send goes out.
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Notifications : coupures des datacenters illisibles");
            return new HashSet<string>(StringComparer.Ordinal);
        }
    }

    public async Task<NotificationSilenceDto> SetAsync(string datacenterId, NotificationSilenceRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!Enum.IsDefined(request.Choice))
            throw ApiException.Validation(Messages.Validation_NotificationSilenceChoice);
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var now = time.GetUtcNow();
        var until = NotificationEngineRules.SilenceEnd(request.Choice, time.GetLocalNow(), (int)settings.GetInteger(NotificationsSettings.SilenceMaxHours), time.LocalTimeZone)
            .ToUniversalTime();
        await using (var db = await contexts.CreateDbContextAsync(ct))
        {
            var row = await db.NotificationSilences.FirstOrDefaultAsync(r => r.DatacenterId == datacenter.Id, ct);
            if (row is null)
                db.NotificationSilences.Add(row = new NotificationSilenceRow { DatacenterId = datacenter.Id });
            (row.Until, row.SetBy, row.SetAt, row.AllowCritical) = (until, user.Email, now, request.AllowCritical);
            await db.SaveChangesAsync(ct);
        }

        await audit.LogAsync(user, AuditActions.NotificationSilence, AuditEntityTypes.Datacenter, datacenter.Id, new AuditContext
        {
            EntityName = datacenter.Name, Datacenter = datacenter,
            Detail = AuditDetail.Of(nameof(Messages.AuditText_NotificationSilence_Until), DisplayFormat.ShortDateTime(until))
        });
        return new NotificationSilenceDto { Until = until, SetBy = user.Email, AllowCritical = request.AllowCritical };
    }

    public async Task<NotificationSilenceDto> ClearAsync(string datacenterId, AppUser user, CancellationToken ct)
    {
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        await using (var db = await contexts.CreateDbContextAsync(ct))
            await db.NotificationSilences.Where(r => r.DatacenterId == datacenter.Id).ExecuteDeleteAsync(ct);
        await audit.LogAsync(user, AuditActions.NotificationSilenceEnd, AuditEntityTypes.Datacenter, datacenter.Id, new AuditContext
        {
            EntityName = datacenter.Name, Datacenter = datacenter, Detail = AuditDetail.Of(nameof(Messages.AuditText_NotificationSilence_Ended))
        });
        return new NotificationSilenceDto();
    }
}
