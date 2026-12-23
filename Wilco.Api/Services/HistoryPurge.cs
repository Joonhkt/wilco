using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Data;

namespace Wilco.Api.Services;

/// <summary>
///     Histories that had no purge: integration sends, evacuations returned, restore tests cleaned up,
///     finished arming requests, report mail sends; each with its own duration (<see cref="RetentionSettings" />, 0: keep everything). A row still
///     useful is never erased. The audit log is not concerned (append only).
/// </summary>
internal sealed class HistoryPurge(IDbContextFactory<WilcoDbContext> contexts, ISettingsService settings, TimeProvider time, ILogger<HistoryPurge> logger)
{
    /// <summary>Rows erased per table; a database error is logged, never propagated.</summary>
    internal async Task<IReadOnlyDictionary<string, int>> PurgeAsync(CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var erased = new Dictionary<string, int>(StringComparer.Ordinal);
        try
        {
            await using var db = await contexts.CreateDbContextAsync(ct);
            if (Cutoff(now, RetentionSettings.NotificationsDays) is { } sent)
                erased["notifications"] = await db.Notifications.Where(n => n.CreatedAt < sent).ExecuteDeleteAsync(ct);
            if (Cutoff(now, RetentionSettings.EvacuationsDays) is { } returned)
                // Evacuated disks erased by the database (cascading foreign key).
                erased["evacuations"] = await db.Evacuations.Where(e => e.ReturnedAt != null && e.ReturnedAt < returned).ExecuteDeleteAsync(ct);
            if (Cutoff(now, RetentionSettings.RestoreTestsDays) is { } tested)
                erased["pbs_restore_tests"] = await db.PbsRestoreTests
                    .Where(r => r.Cleaned && r.Status != PbsRestoreTestStatus.Running && r.StartedAt < tested).ExecuteDeleteAsync(ct);
            if (Cutoff(now, RetentionSettings.TokenArmingDays) is { } ended)
                erased["token_arming_requests"] = await db.TokenArmingRequests
                    .Where(r => r.State != TokenArmingState.Pending && r.ExpiresAt < ended && (r.GrantedUntil == null || r.GrantedUntil < ended))
                    .ExecuteDeleteAsync(ct);
            if (Cutoff(now, RetentionSettings.ReportMailDays) is { } mailed)
            {
                // The last send (minimum gap, first send) and the last successful send ("What changed") remain.
                var last = await db.ReportMailSends.OrderByDescending(s => s.SentAt).Select(s => (long?)s.Id).FirstOrDefaultAsync(ct);
                var lastSent = await db.ReportMailSends.Where(s => ReportMailOutcome.SentValues.Contains(s.Outcome)).OrderByDescending(s => s.SentAt)
                    .Select(s => (long?)s.Id).FirstOrDefaultAsync(ct);
                var kept = new[] { last, lastSent }.OfType<long>().ToList();
                erased["report_mail_sends"] = await db.ReportMailSends.Where(s => s.SentAt < mailed && !kept.Contains(s.Id)).ExecuteDeleteAsync(ct);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Purge des historiques impossible");
        }

        if (erased.Values.Any(n => n > 0))
            logger.LogInformation("Purge des historiques : {Erased}", string.Join(", ", erased.Where(e => e.Value > 0).Select(e => $"{e.Key} {e.Value}")));
        return erased;
    }

    private DateTimeOffset? Cutoff(DateTimeOffset now, SettingDefinition retention) =>
        JobRules.RetentionCutoff(now, (int)settings.GetInteger(retention))?.ToUniversalTime();
}
