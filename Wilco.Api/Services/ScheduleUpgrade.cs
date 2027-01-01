using System.Text.Json;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Auth;
using Wilco.Api.Data;

namespace Wilco.Api.Services;

/// <summary>
///     Once, at the startup that adds the arming of schedules: on production, those whose last run left, or whose passkey signature is still good, get their
///     own arming and go on; the others wait to be saved, with one notice per author. Interrupted, it leaves schedules without arming: they wait too.
/// </summary>
internal sealed class ScheduleUpgrade(
    IDbContextFactory<WilcoDbContext> contexts,
    IPasskeyJobScopeStore proofs,
    ScheduleSeals seals,
    ScheduleNotices notices,
    TimeProvider time,
    ILogger<ScheduleUpgrade> logger)
{
    private static readonly JsonSerializerOptions _Json = new(JsonSerializerDefaults.Web);

    public async Task RunAsync(CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var waiting = new List<(string UserId, string UserEmail, string Name, string DatacenterId)>();
        await using (var db = await contexts.CreateDbContextAsync(ct))
        {
            await ForgetRefusalsAsync(db, ct);
            var production = (await db.Endpoints.Where(e => e.Protection == DatacenterProtection.Production).Select(e => e.Id).ToListAsync(ct)).ToHashSet(StringComparer.Ordinal);
            // Test servers need no arming, and a key keeps its own rule: untouched.
            foreach (var row in (await db.ActionSchedules.Where(s => s.Active).OrderBy(s => s.Id).ToListAsync(ct)).Where(r => !IsByKey(r.AccessJson)
                         && (production.Contains(r.DatacenterId) || (r.TargetKind == PlanTargetKind.Pbs && production.Contains(r.TargetId ?? "")))))
            {
                var (signed, revoked) = await SignedAsync(PasskeyScheduling.Owner("plan", row.Id), now, ct);
                var next = row.NextRunAt > now ? row.NextRunAt
                    : ActionScheduleRules.Next(JsonSerializer.Deserialize<ActionScheduleWhen>(row.WhenJson, _Json) ?? new ActionScheduleWhen(), now, time.LocalTimeZone)
                        ?.ToUniversalTime();
                if (next is not null && (signed || (!revoked && row.LastOutcome == ActionRunOutcome.Started)))
                {
                    // A time already passed goes to the next one: nothing starts because wilco was updated.
                    row.NextRunAt = next;
                    seals.Seal(row, signed ? ScheduleArmedBy.Passkey : ScheduleArmedBy.Code);
                    continue;
                }

                (row.Active, row.NextRunAt, row.LastOutcome, row.LastMessage) = (false, null, ActionRunOutcome.Refused, Messages.ActionPlanner_Refused_ToSave);
                waiting.Add((row.UserId, row.UserEmail, row.Name, row.DatacenterId));
            }

            // Armed when scheduled, and never changed since: they go on, except one whose time passed meanwhile.
            foreach (var row in (await db.ScheduledMaintenances.Where(m => m.State == ScheduledMaintenanceState.Pending).OrderBy(m => m.Id).ToListAsync(ct))
                     .Where(m => !IsByKey(m.AccessJson) && production.Contains(m.DatacenterId)))
            {
                var (signed, revoked) = await SignedAsync(PasskeyScheduling.Owner("maintenance", row.Id), now, ct);
                if (row.RunAt > now && !revoked)
                {
                    seals.Seal(row, signed ? ScheduleArmedBy.Passkey : ScheduleArmedBy.Code);
                    continue;
                }

                (row.State, row.Message) = (ScheduledMaintenanceState.Failed, Messages.Maintenance_Schedule_ToSave);
                waiting.Add((row.UserId, row.UserEmail, row.Title, row.DatacenterId));
            }

            // Same for the snapshots to delete; one whose time passed meanwhile is kept.
            foreach (var row in (await db.SnapshotExpiries.Where(s => s.State == SnapshotAutoState.Planned && (s.DueAt == null || s.DueAt > now)).ToListAsync(ct))
                     .Where(s => !IsByKey(s.AccessJson) && production.Contains(s.DatacenterId)))
                seals.Seal(row);

            await db.SaveChangesAsync(ct);
        }

        foreach (var author in waiting.GroupBy(w => w.UserId, StringComparer.Ordinal))
            await notices.WaitingAsync(author.Key, author.First().UserEmail, [.. author.Select(w => (w.Name, w.DatacenterId))], true, ct);
        if (waiting.Count > 0)
            logger.LogWarning("Mise à jour : {Count} programmation(s) en production attendent d'être enregistrées de nouveau", waiting.Count);
    }

    /// <summary>
    ///     A repeated schedule off since an earlier version, or brought by another database, may have been switched off by a person after a refused run: it stays
    ///     off when it is saved. One without any VM left asks for others first, one that runs once for another time.
    /// </summary>
    internal static async Task ForgetRefusalsAsync(WilcoDbContext db, CancellationToken ct)
    {
        foreach (var row in await db.ActionSchedules.Where(s => !s.Active && s.LastOutcome == ActionRunOutcome.Refused).ToListAsync(ct))
            if ((row.TargetKind != PlanTargetKind.Vm || (JsonSerializer.Deserialize<List<int>>(row.VmIdsJson, _Json) ?? []).Count > 0)
                && JsonSerializer.Deserialize<ActionScheduleWhen>(row.WhenJson, _Json)?.Repeat != ActionRepeat.Once)
                row.ForgetRefusal();
        await db.SaveChangesAsync(ct);
    }

    private async Task<(bool Signed, bool Revoked)> SignedAsync(string owner, DateTimeOffset now, CancellationToken ct) =>
        await proofs.GetAsync(owner, ct) is { } kept
            ? (kept.Preuve.Portee.Fin > now && kept.Runs < kept.Preuve.Portee.NombreMax, false)
            : (false, await proofs.RevokedAsync(owner, ct));

    private static bool IsByKey(string accessJson) => JsonSerializer.Deserialize<AccessInputs>(accessJson, _Json)?.KeyId is not null;
}
