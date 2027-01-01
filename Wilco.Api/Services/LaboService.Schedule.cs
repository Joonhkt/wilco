using System.Globalization;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Data;
using Wilco.Connecteur.Zone.Passkeys;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>Lab: scheduler (evening shutdown, return for the night, expiry, deletion, reminders) and resumption after a restart.</summary>
internal sealed partial class LaboService
{
    public async Task RunScheduleAsync(DateTimeOffset now, CancellationToken ct)
    {
        var settings = await GetSettingsAsync(ct);
        if (settings.DatacenterId is null)
            return;

        await using (var db = await contexts.CreateDbContextAsync(ct))
        {
            var envs = await db.LaboEnvironments.AsNoTracking().ToListAsync(ct);
            if (envs.Count == 0)
                return;
            var vms = await db.LaboVms.AsNoTracking().ToListAsync(ct);
            // Each environment is read, stopped and deleted on the datacenter of its creation (not necessarily that of the lab today):
            // otherwise its VMs, absent from the datacenter read, would be left orphaned by the deletion.
            var sites = await SitesAsync(envs.Select(e => e.DatacenterId), ct, onlyRead: true);

            foreach (var env in envs)
            {
                if (sites[env.DatacenterId] is not { Datacenter: { } datacenter, Live: var live })
                    continue;
                var envVms = vms.Where(v => v.EnvironmentId == env.Id).ToList();
                var running = Ours(envVms, live).Where(v => live[v.VmId].IsRunning).ToList();
                var decision = LaboRules.Decide(now, settings, new LaboScheduleState(env.State, env.AutoShutdown, env.NightlyReset, env.ExpiresAt,
                    env.LastAutoShutdownAt, env.LastNightlyResetAt, running.Count > 0, env.ExpiredNoticeAt));
                if (decision == LaboScheduledAction.None || (env.JobId is not null && jobs.Get(env.JobId) is { IsFinished: false }))
                    continue;

                try
                {
                    // Opened only at the moment of acting, on the environment's datacenter and VMs alone.
                    if (decision.HasFlag(LaboScheduledAction.Delete))
                    {
                        // Deletion already tried and failed: no new job (and its audit lines) on every pass, nor any arming.
                        var retry = TimeSpan.FromHours(appSettings.GetInteger(Entities.Settings.LaboSettings.DeletionRetryHours));
                        if (!LaboRules.DeletionDue(_ScheduledDeletions.TryGetValue(env.Id, out var last) ? last : null, now, retry))
                            continue;
                        using var deletion = arming.EnterJob(await OpenPassAsync(env, envVms, datacenter, ct));
                        foreach (var gone in _ScheduledDeletions.Keys.Where(id => envs.All(e => e.Id != id)).ToList())
                            _ScheduledDeletions.TryRemove(gone, out _);
                        await StartDeletionAsync(env, envVms, datacenter, SchedulerUser, ct);
                        _ScheduledDeletions[env.Id] = now;
                        continue;
                    }

                    if (decision.HasFlag(LaboScheduledAction.MissNightlyReset))
                    {
                        await UpdateEnvironmentAsync(env.Id, e => e.LastNightlyResetAt = now.ToUniversalTime(), ct);
                        logger.LogWarning("Labo : retour de la nuit de {Environment} ({Owner}) prévu à {Hour} h, trop tard pour le faire : noté passé, rien n'est effacé",
                            env.Name, env.OwnerName, settings.NightlyResetHour);
                        if (decision == LaboScheduledAction.MissNightlyReset)
                            continue;
                    }

                    using var pass = arming.EnterJob(await OpenPassAsync(env, envVms, datacenter, ct));
                    OperationScope.Direct = new DirectNumbers();
                    if (decision.HasFlag(LaboScheduledAction.Expire))
                    {
                        await ExpireAsync(env, running, datacenter, settings, now, ct);
                        continue;
                    }

                    if (decision.HasFlag(LaboScheduledAction.Shutdown))
                    {
                        // Reserved while shutting down: no shutdown in the middle of an operation started since the reading of the pass.
                        using (await ClaimAsync(env.Id, ct))
                        {
                            // A refusal for one VM does not prevent shutting down the others, nor recording the evening shutdown (otherwise: one attempt per pass).
                            await ShutdownEachAsync(running, vm => guests.PowerAsync(datacenter.Id, vm.VmId, PowerAction.Shutdown, SchedulerUser, ct));
                            await UpdateEnvironmentAsync(env.Id, e => e.LastAutoShutdownAt = now.ToUniversalTime(), ct);
                        }
                    }

                    if (decision.HasFlag(LaboScheduledAction.NightlyReset))
                    {
                        await UpdateEnvironmentAsync(env.Id, e => e.LastNightlyResetAt = now.ToUniversalTime(), ct);
                        // A clean state taken with the RAM brings back Windows powered on: each VM is then shut down cleanly, for a quiet night.
                        var shutdowns = Ours(envVms, live).Select(vm => new JobStep(F(Messages.Labo_Step_Shutdown, vm.Name),
                            async token => (await guests.GetDetailAsync(datacenter.Id, vm.VmId, false, token)).Summary.IsRunning
                                ? (await guests.PowerAsync(datacenter.Id, vm.VmId, PowerAction.Shutdown, SchedulerUser, token)).Upid
                                : null)).ToList();
                        await RunSnapshotJobAsync(env, envVms, datacenter, SchedulerUser, F(Messages.Labo_Job_NightlyReset, env.Name), OperationCodes.LaboGestures.Rollback,
                            (vm, _) => new JobStep(F(Messages.Labo_Step_Clean, vm.Name),
                                token => RollbackAsync(datacenter, vm, LaboRules.CleanSnapshot, false, SchedulerUser, token)), ct, shutdowns);
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // An environment in error does not block the following ones.
                    logger.LogWarning(ex, "Planificateur du labo, {Environment} ({Owner}) : {Message}", env.Name, env.OwnerName, ex.Message);
                }
            }
        }

        // After the state changes of the pass: an environment that has just expired receives its email in the same pass.
        await SendRemindersAsync(now, settings, ct);
    }

    /// <summary>What a pass of the scheduler does by itself: shut down, put the clean state back, delete, write the date in the notes.</summary>
    private static readonly IReadOnlyList<string> _PassGestures =
    [
        new OperationCode(OperationObjects.Vm, 12).ToString(), OperationCodes.LaboGestures.Configure.ToString(), OperationCodes.LaboGestures.Rollback.ToString(),
        OperationCodes.LaboGestures.Delete.ToString()
    ];

    /// <summary>
    ///     Opens one pass on one environment, for the flow returned (<see cref="IArmingService.EnterJob" />) and the jobs that it starts: the technical account
    ///     is not armed. Under "Production arming by passkey", its VMs alone, where the core judges; behind a connector outside the stack, the writes are refused.
    /// </summary>
    private async Task<string> OpenPassAsync(LaboEnvironmentRow env, IReadOnlyList<LaboVmRow> vms, DatacenterRecord datacenter, CancellationToken ct)
    {
        var flow = $"labo-pass:{env.Id}:{Guid.NewGuid():N}";
        if (passkeys is not null && vms.Count > 0 && PasskeyScheduling.Required(datacenter, appSettings)
            && await passkeys.OpenApprovedAsync(SchedulerUser.Id, [datacenter], _PassGestures, [.. vms.Select(v => $"qemu/{v.VmId.ToString(CultureInfo.InvariantCulture)}")],
                flow, time.GetUtcNow() + TimeSpan.FromHours(Math.Max(1, appSettings.GetInteger(Entities.Settings.SecuritySettings.JobArmingMaxHours))), ct,
                PorteePasskey.NombreLimite) is { Length: > 0 } refusal)
            logger.LogWarning("Labo : passage sur {Environment} ({Owner}) non couvert en production sous passkey ({Code})", env.Name, env.OwnerName, refusal);
        arming.HoldForScheduledJob(flow, SchedulerUser.Id, datacenter);
        return flow;
    }

    /// <summary>Requests the shutdown of each VM; returns the names of those whose request was refused by Proxmox, without stopping the loop.</summary>
    internal static async Task<IReadOnlyList<string>> ShutdownEachAsync(IReadOnlyList<LaboVmRow> running, Func<LaboVmRow, Task> shutdown)
    {
        var refused = new List<string>();
        foreach (var vm in running)
        {
            try
            {
                await shutdown(vm);
            }
            catch (Wilco.Api.Exceptions.ApiException)
            {
                refused.Add(vm.Name);
            }
        }

        return refused;
    }

    /// <summary>
    ///     Expiry: VMs stopped, then "expired" only if the environment has not been extended in the meantime (otherwise it would stay expired
    ///     with a new date, with no way to power it on again).
    /// </summary>
    private async Task ExpireAsync(LaboEnvironmentRow env, IReadOnlyList<LaboVmRow> running, DatacenterRecord datacenter, LaboSettingsDto settings,
        DateTimeOffset now, CancellationToken ct)
    {
        using var claim = await ClaimAsync(env.Id, ct);
        // A VM whose shutdown is refused (lock, HA in error) prevents neither the shutdown of the others nor the expiry: otherwise the environment
        // would stay "ready" past its date, never expired nor deleted, with a new attempt (and its audit lines) on every pass.
        var refused = await ShutdownEachAsync(running, vm => guests.PowerAsync(datacenter.Id, vm.VmId, PowerAction.Shutdown, SchedulerUser, ct));
        await using var db = await contexts.CreateDbContextAsync(ct);
        // The grace period starts now, not at a date long past (wilco stopped meanwhile, older database): the owner always has it in full.
        var expiredAt = LaboLifetime.ExpiredAt(env.ExpiresAt, now);
        var expired = await db.LaboEnvironments.Where(e => e.Id == env.Id && e.State == LaboState.Ready && e.ExpiresAt == env.ExpiresAt)
            .ExecuteUpdateAsync(set => set.SetProperty(e => e.State, LaboState.Expired).SetProperty(e => e.ExpiresAt, expiredAt), ct);
        if (expired == 0)
        {
            logger.LogInformation("Labo : {Environment} ({Owner}) prolongé pendant son expiration, laissé tel quel", env.Name, env.OwnerName);
            return;
        }

        if (refused.Count > 0)
        {
            var left = F(Messages.Labo_Expire_StillRunning, ObjectList.Block(refused));
            logger.LogWarning("Labo : {Environment} ({Owner}) expiré, {Left}", env.Name, env.OwnerName, left);
            await UpdateEnvironmentAsync(env.Id, e => e.Notice = left, ct);
        }

        // The note of each VM goes from "Expire le …" to "Expiré depuis le …".
        await RefreshNotesAsync(env, await db.LaboVms.AsNoTracking().Where(v => v.EnvironmentId == env.Id).ToListAsync(ct), datacenter, expiredAt, settings,
            SchedulerUser, ct, expired: true);
        await AuditEnvironmentAsync(SchedulerUser, datacenter, env,
            AuditDetail.Of(nameof(Messages.AuditText_Labo_Expired), LaboLifetime.DeleteAt(expiredAt, settings.GraceDays).ToLocalTime().ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture)), code: OperationCodes.LaboGestures.Shutdown);
    }

    public async Task<int> RecoverInterruptedAsync(DateTimeOffset processStartedAt, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var envs = await db.LaboEnvironments.Where(e => e.State == LaboState.Creating || e.State == LaboState.Deleting).ToListAsync(ct);
        var recovered = envs.Where(e => LaboRules.Interrupted(e.State, e.JobId is not null && jobs.Get(e.JobId) is { IsFinished: false }, e.CreatedAt,
            processStartedAt)).ToList();
        foreach (var env in recovered)
        {
            // Nothing is destroyed blindly: the environment goes to failed, the person (or an admin) restarts the deletion.
            env.LastError = env.State == LaboState.Creating ? Messages.Labo_Error_Interrupted_Creating : Messages.Labo_Error_Interrupted_Deleting;
            logger.LogWarning("Labo : {Environment} ({Owner}) resté « {State} » après un redémarrage, passé en échec", env.Name, env.OwnerName, env.State);
            env.State = LaboState.Failed;
        }

        if (recovered.Count == 0)
            return 0;
        await db.SaveChangesAsync(ct);
        foreach (var env in recovered)
        {
            await audit.LogAsync(SchedulerUser, AuditActions.LaboEnvironment, AuditEntityTypes.LaboEnvironment, env.Id, new AuditContext
            {
                EntityName = $"{env.Name} ({env.OwnerName})", Success = false, Detail = AuditDetail.Of(nameof(Messages.AuditText_Labo_Interrupted), env.LastError)
            });
        }

        return recovered.Count;
    }
}
