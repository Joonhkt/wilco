using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Entities.Validation;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>Quorum / Ceph guard before the update and the restart: wait, re-read and alert.</summary>
internal sealed partial class MaintenanceService
{
    /// <summary>
    ///     Guard just before the update and the restart: quorum and Ceph re-read right now, the node counted as stopped. An OSD out of
    ///     service or degraded PGs since the initial checks: the step waits (re-read at the interval "maintenance.garde.intervalle"),
    ///     comparing each measure to the previous one (<see cref="GuardWatch" />); as soon as the conditions are good, it succeeds and the
    ///     maintenance continues on its own. Too many worsenings ("maintenance.garde.aggravations"), the maximum wait exceeded
    ///     ("maintenance.garde.attente-max") or a quorum that would not hold (without waiting): it warns (administrators, Teams, requester), then
    ///     fails; the rest of the subtask is not started and the job waits for a decision (nothing is updated or restarted).
    ///     A job interruption stops the wait right away.
    /// </summary>
    /// <param name="run">Node maintenance.</param>
    /// <param name="stops">
    ///     The node stops right after (restart, shutdown, version upgrade): Ceph is also queried ("ok-to-stop" of its OSDs and its
    ///     monitor); a refusal makes it wait like a degraded PG. False before a package update: the earlier guard.
    /// </param>
    private JobStep DownGuardStep(MaintenanceRun run, bool stops = false) =>
        new(F(run.Request.UpdateInPlace ? Messages.Maintenance_Step_GuardInPlace : Messages.Maintenance_Step_Guard, run.Node), (context, token) => GuardAsync(run, stops, context, token))
        {
            Guard = true
        };

    /// <summary>
    ///     Refuses to start when the script of the node, which a job signed with a passkey never replaces on the way, is too old for a later step: found out
    ///     then, the node would stay emptied or in HA maintenance.
    /// </summary>
    private async Task EnsureScriptAsync(DatacenterRecord datacenter, string node, MaintenanceOperations operations, MaintenanceUpdateMode mode, bool major,
        bool packages, CancellationToken ct)
    {
        List<NodeSshCommand> commands = [];
        if (operations.HasFlag(MaintenanceOperations.HaMaintenance))
            commands.AddRange([NodeSshCommand.HaEnable, NodeSshCommand.HaDisable]);
        if (operations.HasFlag(MaintenanceOperations.BackupHost))
            commands.Add(NodeSshCommand.HostBackup);
        if (operations.HasFlag(MaintenanceOperations.Update) && mode == MaintenanceUpdateMode.Ssh)
            commands.Add(major ? NodeSshCommand.PveUpgrade : packages ? NodeSshCommand.UpgradeOnly : NodeSshCommand.Upgrade);
        if (commands.Count > 0 && await ssh.ScriptRefusalAsync(datacenter, node, commands, ct) is { } refusal)
            throw ApiException.InvalidState(refusal);
    }

    private Task<string?> GuardAsync(MaintenanceRun run, bool stops, JobStepContext context, CancellationToken stepToken) =>
        GuardLoopAsync(run, run.Node, token => ReadGuardAsync(run, stops, token), context, stepToken);

    /// <summary>
    ///     The guard's wait, the same for a node and for a "Zone by zone" group: <paramref name="read" /> re-reads the
    ///     cluster, <paramref name="name" /> names what is going to stop (the node, or the group) in the log and the notification.
    /// </summary>
    private async Task<string?> GuardLoopAsync(MaintenanceRun run, string name, Func<CancellationToken, Task<GuardCheck>> read, JobStepContext context,
        CancellationToken stepToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(stepToken, context.Interrupted);
        var ct = linked.Token;
        var check = await read(ct);
        var interval = TimeSpan.FromSeconds(Math.Max(1, settings.GetInteger(MaintenanceSettings.GuardPollSeconds)));
        var maxWorsened = (int)Math.Max(1, settings.GetInteger(MaintenanceSettings.GuardMaxWorsened));
        var watch = GuardWatch.Start(time.GetUtcNow(), TimeSpan.FromSeconds(Math.Max(0, settings.GetInteger(MaintenanceSettings.GuardMaxWaitSeconds))));
        var waited = false;
        var shown = "";
        while (true)
        {
            var now = time.GetUtcNow();
            (watch, var verdict) = GuardWatch.Observe(watch, check.Reading, now, maxWorsened);
            var elapsed = JobRules.Elapsed(watch.StartedAt, now, now);
            var measure = watch.Last is { } last ? GuardWatch.Describe(last) : check.Message;
            switch (verdict)
            {
                case GuardVerdict.Passed:
                {
                    if (waited)
                    {
                        await context.WatchAsync(null);
                        logger.LogInformation("Maintenance de {Node} : garde quorum / Ceph passée après {Elapsed} d'attente", name, elapsed);
                    }

                    var message = waited ? F(Messages.Maintenance_Guard_Recovered, elapsed, check.Message) : check.Message;
                    if (check.Status == MaintenanceCheckStatus.Warning)
                        context.Warn(message);
                    else
                        await context.ReportAsync(message);
                    return null;
                }
                case GuardVerdict.Wait:
                {
                    if (!waited)
                        logger.LogInformation("Maintenance de {Node} : garde quorum / Ceph en attente ({Reason})", name, check.Message);
                    waited = true;
                    await context.WatchAsync(new JobWatchDto
                    {
                        Reason = check.Message, Measure = measure, Trend = watch.Trend, Worsened = watch.Worsened, MaxWorsened = maxWorsened,
                        StartedAt = watch.StartedAt, MeasuredAt = now, NextCheckAt = now + interval, Deadline = watch.Deadline
                    });
                    if (check.Message != shown)
                    {
                        shown = check.Message;
                        await context.ReportAsync(F(Messages.Maintenance_Guard_Waiting, check.Message));
                    }

                    await Task.Delay(interval, time, ct);
                    check = await read(ct);
                    continue;
                }
                default:
                {
                    // Reason and text computed on demand: the notification writes them in each recipient's language.
                    string Reason() => verdict switch
                    {
                        GuardVerdict.AskWorsened => Messages.Maintenance_Guard_Reason_Worsened,
                        GuardVerdict.AskTimeout => Messages.Maintenance_Guard_Reason_TimedOut,
                        _ => Messages.Maintenance_Guard_Reason_QuorumLost
                    };
                    var (worsened, worsenings, message) = (watch.Worsened, string.Join(" | ", watch.Worsenings), check.Message);
                    string Text() => verdict switch
                    {
                        GuardVerdict.AskWorsened => F(Messages.Maintenance_Guard_Worsened, worsened, elapsed, worsenings, measure, message),
                        GuardVerdict.AskTimeout => F(Messages.Maintenance_Guard_TimedOut, elapsed, measure, message),
                        _ => F(Messages.Maintenance_Guard_QuorumLost, message)
                    };
                    var text = Text();
                    await context.WatchAsync(null);
                    logger.LogWarning("Maintenance de {Node} : garde quorum / Ceph, décision demandée ({Verdict}) : {Text}", name, verdict, text);
                    await NotifyGuardAsync(run, name, context.JobId, Reason, Text);
                    throw ApiException.InvalidState(text);
                }
            }
        }
    }

    public async Task<string?> NodeStopRefusalAsync(DatacenterRecord datacenter, string node, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(datacenter);
        inventory.Invalidate(datacenter.Id);
        var nodes = await inventory.GetNodesAsync(datacenter, ct);
        if (!nodes.Any(n => n.Name == node && n.Online))
            return null;
        var reader = clients.CreateReader(datacenter);
        var quorum = await ClusterFacts.ReadQuorumAsync(reader, maintenances.ForQuorum(datacenter.Id, nodes, node), ct);
        if (MaintenancePlanner.QuorumStopCheck(node, quorum) is (MaintenanceCheckStatus.Blocking, var lost))
            return lost;
        var ceph = await CephReader.ReadAsync(reader, nodes, CephParts.Status, ct);
        if (ceph.Installed)
        {
            if (MaintenancePlanner.CephPrecheck(CephStatusParser.Health(ceph.Status), CephStatusParser.Checks(ceph.Status), CephStatusParser.Pgs(ceph.Status),
                    CephStatusParser.Osds(ceph.Status), nodeGoesDown: true) is (MaintenanceCheckStatus.Blocking, var degraded))
                return degraded;
            if (await CephStopAsync(datacenter, [node, .. maintenances.GoingDown(datacenter.Id, nodes, node)], ct) is { } stop
                && MaintenancePlanner.CephStopCheck(node, stop) is (MaintenanceCheckStatus.Blocking, var refused))
                return refused;
        }
        else if (ceph.Error is { } unread)
        {
            // Like the guard of a maintenance: never blind. "Shut down" of a maintenance can still go on without Ceph, on request.
            return F(Messages.Maintenance_Check_CephUnreadable, unread);
        }

        return await PackagesRefusalAsync(datacenter, node, ct) ?? await PendingNetwork.RefusalAsync(reader, node, ct);
    }

    /// <summary>Reading of the guard: verdict of <see cref="MaintenancePlanner.DownGuard" /> and measured severity; a failed reading does not
    /// pass.</summary>
    private async Task<GuardCheck> ReadGuardAsync(MaintenanceRun run, bool stops, CancellationToken ct)
    {
        try
        {
            run.CephStop = null;
            inventory.Invalidate(run.Datacenter.Id);
            var nodes = await inventory.GetNodesAsync(run.Datacenter, ct);
            var reader = clients.CreateReader(run.Datacenter);
            var quorum = await ClusterFacts.ReadQuorumAsync(reader, maintenances.ForQuorum(run.Datacenter.Id, nodes, run.Node), ct);
            var quorumLost = quorum.NodeLossBreaksQuorum == true;
            (MaintenanceCheckStatus Status, string Message)? ceph = null;
            string? cephError = null;
            ClusterSeverity? severity = null;
            CephStopReading? stop = null;
            // Unreadable Ceph: the guard blocks like an unhealthy Ceph, except "Continue without the Ceph guards".
            if (run.CephGuarded)
            {
                var snapshot = await CephReader.ReadAsync(reader, nodes, CephParts.Status, ct);
                run.SeeCeph(snapshot);
                if (snapshot.Installed)
                {
                    var (health, osds, pgs) = (CephStatusParser.Health(snapshot.Status), CephStatusParser.Osds(snapshot.Status), CephStatusParser.Pgs(snapshot.Status));
                    ceph = MaintenancePlanner.CephPrecheck(health, CephStatusParser.Checks(snapshot.Status), pgs, osds, nodeGoesDown: true);
                    severity = GuardWatch.Measure(quorumLost, health, osds, pgs);
                    // "ok-to-stop": only where the node stops, and when the rest passes (one more refusal would teach nothing).
                    if (stops && !quorumLost && ceph.Value.Status != MaintenanceCheckStatus.Blocking)
                        run.CephStop = stop = await CephStopAsync(run.Datacenter, [run.Node, .. maintenances.GoingDown(run.Datacenter.Id, nodes, run.Node)], ct);
                }
                else
                    cephError = snapshot.Error;
            }

            // Without Ceph (proven missing, or guards set aside on request), only quorum counts.
            if (!run.CephGuarded)
                severity = GuardWatch.Measure(quorumLost, "HEALTH_OK", new CephOsdCountsDto(), new CephPgSummaryDto());
            var (status, message) = MaintenancePlanner.DownGuard(run.Node, quorum, run.CephGuarded, ceph, cephError, stop, stays: run.Request.UpdateInPlace);
            return new GuardCheck(status, message, new GuardReading(status != MaintenanceCheckStatus.Blocking, quorumLost, severity));
        }
        catch (ApiException ex)
        {
            // Cluster unreadable for a moment: no measure, the wait continues (only the deadline applies).
            var message = F(Messages.Maintenance_Check_CephUnreadable, ex.Message);
            return new GuardCheck(MaintenanceCheckStatus.Blocking, message, new GuardReading(false, false, null));
        }
    }

    /// <summary>
    ///     Ceph queried for the daemons of these nodes, together ("ok-to-stop", through the SSH key); null: not asked (setting
    ///     "maintenance.ceph.arret-sur" off, unless <paramref name="always" />). A failed reading is never a "yes" or a refusal:
    ///     answer "not read", with the reason. <paramref name="reuse" />: wizard preview, the answer is kept for the duration of the preview
    ///     readings ("maintenance.apercu.garde"); the start, the job and the guard always re-read.
    /// </summary>
    private async Task<CephStopReading?> CephStopAsync(DatacenterRecord datacenter, IReadOnlyCollection<string> nodes, CancellationToken ct, bool always = false,
        bool reuse = false)
    {
        if (cephStop is null || (!always && !settings.GetBoolean(MaintenanceCephStopSettings.AskCeph)))
            return null;
        try
        {
            var key = $"{datacenter.Id}|{string.Join(',', nodes)}";
            if (!reuse)
            {
                // Re-read for real (start, job, guard): the answer kept from a preview is forgotten, the next preview will re-read too.
                _CephStops.Invalidate(key);
                return await cephStop.ReadAsync(datacenter, nodes, ct);
            }

            var keep = TimeSpan.FromSeconds(Math.Max(0, settings.GetInteger(MaintenanceSettings.PreviewReuseSeconds)));
            return await _CephStops.GetOrAddAsync(key, keep, token => cephStop.ReadAsync(datacenter, nodes, token), ct);
        }
        catch (ApiException ex)
        {
            var unread = new CephStopVerdict(CephStopAnswer.Unknown, ex.Message);
            return new CephStopReading(unread, unread, unread, [], [], [], false);
        }
    }

    /// <summary>Ceph answers kept between two wizard previews (never for the job).</summary>
    private readonly AsyncTtlCache<CephStopReading> _CephStops = new(TimeProvider.System);

    /// <summary>
    ///     The guard stops waiting: email to the mail recipients and Teams card (requester named), email to the requester if they have an address, with the
    ///     link to the operation page. A failed send never stops the job (the notification log keeps it).
    /// </summary>
    private async Task NotifyGuardAsync(MaintenanceRun run, string name, string jobId, Func<string> reason, Func<string> text)
    {
        // Written in each recipient's language.
        NotificationText Compose() => new(
            F(Messages.Maintenance_Guard_NotifySubject, name, reason()),
            F(Messages.Maintenance_Guard_NotifyBody, MaintenancePlanner.Title(name, run.Operations),
                run.Datacenter.Name, text(), name));
        var link = new NotificationLink(AuditEntityTypes.Job, jobId, JobRules.PagePath(jobId));
        try
        {
            await notifications.NotifyItAsync(Compose, new NotificationPerson(run.User.Email, run.User.Email), createTicket: false, link, AppUser.System);
            if (IntegrationValidator.Email(run.User.Email) is null)
                await notifications.SendToUserAsync(run.User.Email, Compose, link, AppUser.System);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Maintenance de {Node} : notification de la garde quorum / Ceph impossible", name);
        }
    }
}
