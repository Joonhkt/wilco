using Entities.Settings;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>Actions on the node: restart, shutdown, awaited return, offered console, noout and audited writes.</summary>
internal sealed partial class MaintenanceService
{
    private async Task<string?> RebootAsync(MaintenanceRun run, JobStepContext context, CancellationToken ct)
    {
        var before = await NodeAsync(run, ct) ?? throw ApiException.InvalidState(F(Messages.Maintenance_NodeUnreadable, run.Node));
        run.UptimeBefore = Math.Max(1, before.UptimeSeconds);
        run.StopConfirmed = false;
        run.Watch = await waiter.WatchAsync(before.Ip is { Length: > 0 } ip ? ip : run.Node, ct);
        var details = F(Messages.Maintenance_Audit_Reboot, DisplayFormat.Uptime(before.UptimeSeconds));
        // Token without Sys.PowerMgmt (role advised on /): restart by hand; the following steps still check the stop and the return.
        if (await NodeWriteAsync(run, AuditActions.NodeReboot, details, writer =>
                writer.PostAsync($"nodes/{run.Node}/status", new Dictionary<string, string?> { ["command"] = "reboot" }, ct), "Sys.PowerMgmt") is { } missing)
            throw new JobManualActionRequiredException(new JobManualAction(missing, "reboot", CanSkip: false));
        await context.ReportAsync(F(Messages.Maintenance_RebootRequested, run.Node, DisplayFormat.Uptime(before.UptimeSeconds)));
        return null;
    }

    /// <summary>
    ///     POST nodes/{node}/status command=shutdown, like the restart: under the arming veto, audited (success and failure); without
    ///     Sys.PowerMgmt, the shutdown is done by hand (the wait for the stop checks it anyway).
    /// </summary>
    private async Task<string?> ShutdownAsync(MaintenanceRun run, JobStepContext context, CancellationToken ct)
    {
        var before = await NodeAsync(run, ct) ?? throw ApiException.InvalidState(F(Messages.Maintenance_NodeUnreadable, run.Node));
        run.UptimeBefore = Math.Max(1, before.UptimeSeconds);
        run.StopConfirmed = false;
        run.Watch = await waiter.WatchAsync(before.Ip is { Length: > 0 } ip ? ip : run.Node, ct);
        var details = F(Messages.Maintenance_Audit_Shutdown, DisplayFormat.Uptime(before.UptimeSeconds));
        if (await NodeWriteAsync(run, AuditActions.NodeShutdown, details, writer =>
                writer.PostAsync($"nodes/{run.Node}/status", new Dictionary<string, string?> { ["command"] = "shutdown" }, ct), "Sys.PowerMgmt") is { } missing)
            throw new JobManualActionRequiredException(new JobManualAction(missing, "shutdown -h now", CanSkip: false));
        await context.ReportAsync(F(Messages.Maintenance_ShutdownRequested, run.Node, DisplayFormat.Uptime(before.UptimeSeconds)));
        return null;
    }

    /// <summary>
    ///     Wait for the return of a node: its hardware console (iDRAC, iLO…, entered on its page) offered on the step, to open if it does not come
    ///     back; nothing without an address.
    /// </summary>
    private async Task OfferConsoleAsync(MaintenanceRun run, JobStepContext context, CancellationToken ct)
    {
        if (await consoles.GetAsync(run.Datacenter.Id, run.Node, ct) is { } url)
            await context.LinkAsync(new JobLinkDto(Messages.NodeConsole_Link, url));
    }

    private async Task<string?> SetNooutAsync(MaintenanceRun run, JobStepContext context, CancellationToken ct)
    {
        var ceph = await CephReader.ReadAsync(clients.CreateReader(run.Datacenter), await inventory.GetNodesAsync(run.Datacenter, ct), CephParts.Flags, ct);
        if (NooutSet(ceph))
        {
            // Step replayed by a resume: noout set by this maintenance before its interruption remains its own (removed at the check);
            // saying it is "already set" would leave it on Ceph at the end.
            await context.ReportAsync(MaintenanceResume.NooutFoundMessage(run.NooutSetByUs));
            return null;
        }

        run.NooutByHand = false;
        if (!await CephFlagAsync(run, true, ct))
        {
            run.NooutByHand = true;
            throw new JobManualActionRequiredException(new JobManualAction(
                F(Messages.Maintenance_Manual_Noout, run.Datacenter.Name, Messages.Maintenance_Manual_NooutSet), "ceph osd set noout"));
        }

        run.NooutSetByUs = true;
        await context.ReportAsync(Messages.Maintenance_NooutSet);
        return null;
    }

    private async Task<string?> UnsetNooutAsync(MaintenanceRun run, JobStepContext context, CancellationToken ct)
    {
        if (!run.NooutSetByUs)
        {
            await context.ReportAsync(Messages.Maintenance_NooutKept);
            return null;
        }

        if (!await UnsetNooutRetriedAsync(run, context, ct))
        {
            throw new JobManualActionRequiredException(new JobManualAction(
                F(Messages.Maintenance_Manual_Noout, run.Datacenter.Name, Messages.Maintenance_Manual_NooutUnset),
                "ceph osd unset noout"));
        }

        run.NooutSetByUs = false;
        await context.ReportAsync(Messages.Maintenance_NooutUnset);
        return null;
    }

    /// <summary>
    ///     noout removal retried: refusal or error from Proxmox (Ceph busy when the node comes back), new attempt spaced further and
    ///     further apart, said on the step; false after the last attempt (the caller goes to a manual action).
    /// </summary>
    private async Task<bool> UnsetNooutRetriedAsync(MaintenanceRun run, JobStepContext context, CancellationToken ct)
    {
        var attempts = (int)Math.Max(1, settings.GetInteger(MaintenanceSettings.NooutUnsetAttempts));
        var first = TimeSpan.FromSeconds(settings.GetInteger(MaintenanceSettings.NooutUnsetRetrySeconds));
        for (var attempt = 1;; attempt++)
        {
            string reason;
            try
            {
                if (await CephFlagAsync(run, false, ct))
                    return true;
                reason = Messages.Maintenance_NooutRefused;
            }
            catch (ApiException ex)
            {
                // Last attempt in error (Ceph busy, 500): false, the caller goes to a manual action.
                reason = ex.Message;
            }

            if (MaintenanceFrictionRules.RetryGap(attempt, attempts, first) is not { } gap)
                return false;
            await context.ReportAsync(F(Messages.Maintenance_NooutUnsetRetry, reason, attempt + 1, attempts, (int)gap.TotalSeconds));
            await Task.Delay(gap, time, ct);
        }
    }

    /// <summary>
    ///     PUT /cluster/ceph/flags/noout (value=1 or 0), under the arming veto, audited. False if the token lacks the privilege (Proxmox
    ///     requires Sys.Modify on /, which the advised role does not grant): the step then goes to a manual action.
    /// </summary>
    private async Task<bool> CephFlagAsync(MaintenanceRun run, bool set, CancellationToken ct)
    {
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        var context = new AuditContext { EntityName = "noout", Datacenter = run.Datacenter, Detail = AuditDetail.Of(nameof(Messages.AuditText_Maint_Noout), set ? 1 : 0, run.Node) };
        try
        {
            await clients.CreateWriter(run.Datacenter, run.User).PutAsync("cluster/ceph/flags/noout",
                new Dictionary<string, string?> { ["value"] = set ? "1" : "0" }, ct);
            // noout set by wilco: noted as its own (the Ceph Pause never says it is "set by someone else" after the maintenance
            // is stopped); removed: the mark is forgotten.
            if (pauseMarks is not null)
            {
                if (set)
                    await pauseMarks.RecordAsync(run.Datacenter.Id, wasSet: false, CancellationToken.None);
                else
                    await pauseMarks.ClearAsync(run.Datacenter.Id, CancellationToken.None);
            }

            await audit.LogAsync(run.User, AuditActions.CephFlag, AuditEntityTypes.Datacenter, run.Datacenter.Id, context with { Duration = stopwatch.Elapsed });
            return true;
        }
        catch (ApiException ex)
        {
            await audit.LogAsync(run.User, AuditActions.CephFlag, AuditEntityTypes.Datacenter, run.Datacenter.Id,
                context.Failed(ex.Message, stopwatch.Elapsed));
            if (ex is ProxmoxApiException { ProxmoxStatus: 403 })
                return false;
            throw;
        }
    }

    /// <summary>
    ///     Write on a node (restart, shutdown), under the arming veto, audited. Returns null if it succeeded; if the token lacks the
    ///     privilege, the explanation (shown in the fallback manual action); any other error is thrown.
    /// </summary>
    private async Task<string?> NodeWriteAsync(MaintenanceRun run, string action, string details, Func<ProxmoxClient, Task<string?>> write, string privilege)
    {
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        var context = new AuditContext { EntityName = run.Node, Datacenter = run.Datacenter, Details = details };
        try
        {
            var upid = await write(clients.CreateWriter(run.Datacenter, run.User));
            await audit.LogAsync(run.User, action, AuditEntityTypes.Node, run.Node, context with { Duration = stopwatch.Elapsed, Upid = upid });
            return null;
        }
        catch (ApiException ex)
        {
            await audit.LogAsync(run.User, action, AuditEntityTypes.Node, run.Node,
                context.Failed(ex.Message, stopwatch.Elapsed));
            if (ex is ProxmoxApiException { ProxmoxStatus: 403 })
                return F(Messages.Maintenance_MissingPrivilege, run.Datacenter.Name, privilege, run.Node, ex.Message);
            throw;
        }
    }
}
