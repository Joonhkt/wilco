using Entities.Models;
using Entities.Resources;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Data;
using Wilco.Connecteur.Coffre;

namespace Wilco.Api.Services;

/// <summary>
///     Database brought by a file, made safe before it is in force (transaction of the replacement): nothing it had planned starts by itself, and no
///     secret of the vault is left beside another address. The backup put back after a failure does not go through here.
/// </summary>
internal static class DatabaseReplacement
{
    /// <summary>
    ///     Schedules switched off, automatic snapshot deletions "kept", scheduled maintenances cancelled, and the expiry of each lab environment at
    ///     least the grace period away: their dates are those of the day of the file, the loops would act on them at once.
    /// </summary>
    public static async Task HoldPlannedAsync(WilcoDbContext db, DateTimeOffset now, CancellationToken ct)
    {
        await db.ActionSchedules.Where(s => s.Active)
            .ExecuteUpdateAsync(set => set.SetProperty(s => s.Active, false).SetProperty(s => s.NextRunAt, (DateTimeOffset?)null).SetProperty(s => s.UpdatedAt, now), ct);
        // Approved on the previous database, maybe another machine: to approve again here.
        await db.ActionSchedules.Where(s => s.Arming != null).ExecuteUpdateAsync(set => set.SetProperty(s => s.Arming, (string?)null), ct);
        await ScheduleUpgrade.ForgetRefusalsAsync(db, ct);
        var kept = Messages.Configuration_DatabaseReplaced_SnapshotKept;
        await db.SnapshotExpiries.Where(s => s.State == SnapshotAutoState.Planned || s.State == SnapshotAutoState.Running)
            .ExecuteUpdateAsync(set => set.SetProperty(s => s.Arming, (string?)null).SetProperty(s => s.State, SnapshotAutoState.Kept).SetProperty(s => s.Detail, kept).SetProperty(s => s.FinishedAt, now), ct);
        var cancelled = Messages.Configuration_DatabaseReplaced_Maintenance;
        await db.ScheduledMaintenances.Where(m => m.State == ScheduledMaintenanceState.Pending || m.State == ScheduledMaintenanceState.Running)
            .ExecuteUpdateAsync(set => set.SetProperty(m => m.State, ScheduledMaintenanceState.Failed).SetProperty(m => m.Message, cancelled), ct);
        var grace = await db.LaboSettings.Select(s => (int?)s.GraceDays).FirstOrDefaultAsync(ct) ?? new LaboSettingsRow().GraceDays;
        var earliest = now.AddDays(Math.Max(0, grace));
        // Reminders asked again: those of the file were about another date.
        await db.LaboEnvironments.Where(e => e.ExpiresAt < earliest).ExecuteUpdateAsync(set => set.SetProperty(e => e.ExpiresAt, earliest)
            .SetProperty(e => e.ReminderSentAt, (DateTimeOffset?)null).SetProperty(e => e.ExpiredNoticeAt, (DateTimeOffset?)null)
            .SetProperty(e => e.DeletionNoticeAt, (DateTimeOffset?)null), ct);
    }

    /// <summary>
    ///     Secrets of the vault given for another destination than the one the new database says (<paramref name="before" />: those of the previous one):
    ///     taken out, to type again. A datacenter known until now whose address changes also loses the encrypted token of the file.
    /// </summary>
    public static async Task EraseMovedSecretsAsync(WilcoDbContext db, Dictionary<CleSecret, SecretDestination> before, ICoffreSecrets vault, VaultErasure erasure,
        CancellationToken ct)
    {
        var moved = SecretDestinations.Moved(before, await SecretDestinations.ReadAsync(db, ct), vault).ToList();
        var servers = moved.Where(k => k.Sorte == SorteSecret.PointAcces && before.ContainsKey(k)).Select(k => k.PointAcces).ToList();
        await db.Endpoints.Where(e => servers.Contains(e.Id) && e.TokenSecret != "").ExecuteUpdateAsync(set => set.SetProperty(e => e.TokenSecret, ""), ct);
        erasure.Erase(moved);
    }
}
