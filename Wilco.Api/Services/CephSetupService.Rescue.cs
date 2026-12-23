using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Entities.Validation;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>
///     First-level troubleshooting of a stopped Ceph service (no. 32·61): cause read through the SSH key ("ceph-diag", read only),
///     classified by <see cref="CephRescueRules" />, then "Unblock and restart" (reset-failed and restart, armed and audited by
///     <see cref="NodeSshService" />) followed by the rebuild up to HEALTH_OK. The "Reboot" action of an OSD lifts the block first.
/// </summary>
internal sealed partial class CephSetupService
{
    /// <summary>Readings of a node made together at most: nodes are read in parallel, the services of a node one after the other.</summary>
    private static readonly TimeSpan _DiagLimit = TimeSpan.FromSeconds(25);

    public async Task<CephFailuresDto> FailuresAsync(string datacenterId, CancellationToken ct)
    {
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var overview = await ceph.GetOverviewAsync(datacenter.Id, true, ct);
        var running = Running(datacenter.Id);
        var failing = CephRescueRules.Failing(overview);
        if (failing.Count == 0)
            return new CephFailuresDto { Datacenter = datacenter.ToRef(), RunningJobId = running?.Id, RunningJobTitle = running?.Title };
        // Node in application maintenance (it is rebooting): its "down" OSDs are expected, neither diagnosis nor troubleshooting button.
        var titles = maintenances?.TitlesIn(datacenter.Id) ?? new Dictionary<string, string>(StringComparer.Ordinal);
        var (expected, others) = CephRescueRules.SplitByMaintenance(failing, [.. titles.Keys]);
        var ready = await RescueBySshAsync(datacenter, ct);
        var byNode = await Task.WhenAll(others.GroupBy(f => f.Node, StringComparer.Ordinal).Select(g => DiagnoseNodeAsync(datacenter, g.Key, [.. g], ready, ct)));
        var items = byNode.SelectMany(n => n).Concat(expected.Select(f => new CephFailureDto
            {
                Service = f.Service, Kind = f.Kind, Node = f.Node, InMaintenance = true, Note = F(Messages.CephRescue_InMaintenance, titles[f.Node])
            })).OrderBy(i => i.Kind, StringComparer.Ordinal).ThenBy(i => i.Node, StringComparer.Ordinal).ThenBy(i => i.Service, StringComparer.Ordinal).ToList();
        return new CephFailuresDto { Datacenter = datacenter.ToRef(), Items = items, RunningJobId = running?.Id, RunningJobTitle = running?.Title };
    }

    public async Task<JobDto> UnblockAsync(string datacenterId, string service, AppUser user, bool ignoreConsistency = false, CancellationToken ct = default)
    {
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var kind = CephRescueRules.KindOf(service);
        // Only an OSD and a monitor are restarted from here: never a name typed by hand that is not down in the Ceph view.
        if (kind is not ("osd" or "mon"))
            throw await RefuseAsync(datacenter, user, service, ApiException.Validation(F(Messages.CephRescue_NotService, service)));
        var title = F(kind == "mon" ? Messages.CephRescue_Title_Monitor : Messages.CephRescue_Title_Unblock, service, "?");
        await EnsureConsistentAsync(datacenter, CephGesture.Unblock, ignoreConsistency, user, title, ct);
        var overview = await ceph.GetOverviewAsync(datacenter.Id, true, ct);
        if (overview is { Available: false, Error: { } error })
            throw await RefuseAsync(datacenter, user, title, ApiException.InvalidState(error));
        var target = CephRescueRules.Failing(overview).FirstOrDefault(f => f.Service == service);
        if (target is null)
            throw await RefuseAsync(datacenter, user, title, ApiException.InvalidState(F(Messages.CephRescue_NotFailing, service)));
        title = F(kind == "mon" ? Messages.CephRescue_Title_Monitor : Messages.CephRescue_Title_Unblock, service, target.Node);
        var nodes = (await inventory.GetNodesAsync(datacenter, ct)).Select(n => n.Name).ToHashSet(StringComparer.Ordinal);
        if (ProxmoxValidator.NodeName(target.Node) is not null || !nodes.Contains(target.Node))
            throw await RefuseAsync(datacenter, user, title, ApiException.NotFound(F(Messages.CephRescue_NotFailing, service)));
        if (!(await RescueBySshAsync(datacenter, ct))(target.Node))
            throw await RefuseAsync(datacenter, user, title, ApiException.InvalidState(F(Messages.CephRescue_SshNotReady, target.Node)));

        // The cause is read again now: a missing disk or a rejected key are not fixed by unblocking.
        var (state, unread) = await ReadStateAsync(datacenter, target.Node, service, ct);
        if (state is null)
            throw await RefuseAsync(datacenter, user, title, ApiException.InvalidState(F(Messages.CephRescue_Unreadable, target.Node, unread)));
        var failure = CephRescueRules.Classify(state);
        if (!CephRescueRules.CanUnblock(failure.Cause))
            throw await RefuseAsync(datacenter, user, title, ApiException.InvalidState(F(Messages.CephRescue_NotFixable, service,
                CephRescueRules.CauseText(kind, failure), CephRescueRules.AdviceText(failure.Cause))));

        var wasIn = overview.Hosts.SelectMany(h => h.Osds).FirstOrDefault(o => CephSetupRules.OsdName(o.Id) == service)?.In ?? true;
        var steps = new List<JobStep>();
        if (kind == "osd")
            steps.Add(QuorumStep(datacenter, service) with { Guard = true });
        steps.Add(UnblockStep(datacenter, user, target, wasIn) with { Guard = true });
        steps.Add(RebuildStep(datacenter));
        return await LaunchAsync(datacenter.Id,
            () => jobs.StartAsync(ToolIds.CephOsd, title, datacenter, user, steps, 1, OriginPath(datacenter)), ct);
    }

    // ------------------------------------------------------------------ lecture

    /// <summary>
    ///     Nodes whose SSH key can troubleshoot Ceph: key created, node reached, script recent enough
    ///     (<see cref="NodeSshRules.CephRescueSince" />).
    /// </summary>
    private async Task<Func<string, bool>> RescueBySshAsync(DatacenterRecord datacenter, CancellationToken ct)
    {
        var key = await ssh.IsReadyAsync(ct);
        IReadOnlyDictionary<string, int?> joined = key ? await ssh.JoinedAsync(datacenter.Id, ct) : new Dictionary<string, int?>(StringComparer.Ordinal);
        return node => key && joined.TryGetValue(node, out var version) && version >= NodeSshRules.CephRescueSince;
    }

    /// <summary>"ceph-diag" (read only, neither arming nor audit): state of the service, or null and the reason.</summary>
    private async Task<(CephServiceState? State, string? Error)> ReadStateAsync(DatacenterRecord datacenter, string node, string service, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(_DiagLimit);
        try
        {
            var run = await ssh.RunAsync(datacenter, node, NodeSshCommand.CephDiag, AppUser.System, static _ => Task.CompletedTask, limit.Token, service);
            return run.Success ? (CephRescueRules.Parse(service, run.Output), null) : (null, run.Error ?? run.Tail);
        }
        catch (ApiException ex)
        {
            return (null, ex.Message);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return (null, "timeout");
        }
    }

    /// <summary>Stopped services of a node read one after the other; unreachable node: the following ones do not try again.</summary>
    private async Task<IReadOnlyList<CephFailureDto>> DiagnoseNodeAsync(DatacenterRecord datacenter, string node, IReadOnlyList<CephFailingService> services,
        Func<string, bool> ready, CancellationToken ct)
    {
        var items = new List<CephFailureDto>();
        string? unread = ready(node) ? null : F(Messages.CephRescue_SshNotReady, node);
        foreach (var service in services)
        {
            if (unread is null)
            {
                var (state, error) = await ReadStateAsync(datacenter, node, service.Service, ct);
                if (state is not null)
                {
                    var failure = CephRescueRules.Classify(state);
                    items.Add(new CephFailureDto
                    {
                        Service = service.Service, Kind = service.Kind, Node = node, Cause = failure.Cause, BeforeQuorum = failure.BeforeQuorum, Diagnosed = true,
                        State = StateText(state), Journal = state.Journal, CanFix = CephRescueRules.CanUnblock(failure.Cause)
                    });
                    continue;
                }

                unread = F(Messages.CephRescue_Unreadable, node, error);
            }

            items.Add(new CephFailureDto { Service = service.Service, Kind = service.Kind, Node = node, Note = unread });
        }

        return items;
    }

    private static string? StateText(CephServiceState state) =>
        state.ActiveState is null ? null : state.Result is { Length: > 0 } result && result != "success" ? $"{state.ActiveState} ({result})" : state.ActiveState;

    // ------------------------------------------------------------------ steps

    /// <summary>OSD: the monitors must have their quorum before restarting (otherwise it would fall back to "failed to fetch mon config").</summary>
    private JobStep QuorumStep(DatacenterRecord datacenter, string service)
    {
        var seconds = Math.Max(1, settings.GetInteger(CephSettings.QuorumWaitSeconds));
        return new JobStep(Messages.CephRescue_Step_Quorum, async (context, token) =>
        {
            var deadline = time.GetUtcNow() + TimeSpan.FromSeconds(seconds);
            var poll = settings.PollInterval();
            using var wait = CancellationTokenSource.CreateLinkedTokenSource(token, context.Interrupted);
            while (true)
            {
                var overview = await ceph.GetOverviewAsync(datacenter.Id, true, wait.Token);
                if (CephRescueRules.HasQuorum(overview))
                {
                    await context.ReportAsync(F(Messages.CephRescue_Quorum_Ok, CephRescueRules.QuorumText(overview)));
                    return null;
                }

                if (time.GetUtcNow() >= deadline)
                    throw ApiException.InvalidState(F(Messages.CephRescue_Quorum_Timeout, seconds, CephRescueRules.QuorumText(overview), service,
                        ObjectList.Block(CephRescueRules.MonitorsOut(overview))));
                await context.ReportAsync(F(Messages.CephRescue_Quorum_Waiting, CephRescueRules.QuorumText(overview)));
                await Task.Delay(poll, time, wait.Token);
            }
        }) { MaxDuration = TimeSpan.FromSeconds(seconds + 60) };
    }

    /// <summary>"ceph-unblock" (reset-failed, then restart) and the service awaited back; on failure, the classified cause replaces "exit code
    /// 1".</summary>
    private JobStep UnblockStep(DatacenterRecord datacenter, AppUser user, CephFailingService target, bool wasIn)
    {
        var label = F(target.Kind == "mon" ? Messages.CephRescue_Step_Monitor : Messages.CephRescue_Step_Unblock, target.Service);
        return new JobStep(label, async (context, token) =>
        {
            var run = await ssh.RunAsync(datacenter, target.Node, NodeSshCommand.CephUnblock, user, lines => context.AppendOutputAsync(lines), token, target.Service);
            if (run.Success)
                return null;
            var text = F(Messages.CephOsd_Ssh_Failed, NodeSshRules.Wire(NodeSshCommand.CephUnblock, target.Service), target.Node, LastLine(run) ?? run.Error);
            throw await CauseFailureAsync(datacenter, target, text, token);
        }, async token =>
        {
            try
            {
                if (target.Kind == "mon")
                    await WaitMonitorBackAsync(datacenter, target, token);
                else
                    await WaitBackAsync(datacenter, int.Parse(target.Service[4..], System.Globalization.CultureInfo.InvariantCulture), wasIn, token);
            }
            catch (ApiException ex)
            {
                throw await CauseFailureAsync(datacenter, target, ex.Message, token, ex);
            }
        });
    }

    /// <summary>Monitor read again (Ceph view) until it is back in the quorum, at most for the delay of the "ceph.osd.retour" parameter.</summary>
    private async Task WaitMonitorBackAsync(DatacenterRecord datacenter, CephFailingService target, CancellationToken ct)
    {
        var deadline = time.GetUtcNow() + TimeSpan.FromSeconds(settings.GetInteger(CephSettings.OsdBackSeconds));
        var poll = settings.PollInterval();
        while (true)
        {
            var overview = await ceph.GetOverviewAsync(datacenter.Id, true, ct);
            if (overview.Monitors.Any(m => $"mon.{m.Name}" == target.Service && m.InQuorum))
                return;
            if (time.GetUtcNow() >= deadline)
                throw ApiException.InvalidState(F(Messages.CephAlign_NotBack, target.Service));
            await Task.Delay(poll, time, ct);
        }
    }

    /// <summary>
    ///     Failure of an unblock or a restart: the cause is read again and classified; if recognized (other than "other"), it replaces the Proxmox
    ///     message ("exit code 1"); otherwise the original error stays.
    /// </summary>
    private async Task<ApiException> CauseFailureAsync(DatacenterRecord datacenter, CephFailingService target, string original, CancellationToken ct,
        ApiException? inner = null) =>
        await CauseTextAsync(datacenter, target, ct) is { } text ? ApiException.InvalidState(text) : inner ?? ApiException.InvalidState(original);

    /// <summary>Cause of a failed service, in one sentence ("osd.4 does not restart: …"); null: key not ready, unreadable or cause not
    /// recognized.</summary>
    private async Task<string?> CauseTextAsync(DatacenterRecord datacenter, CephFailingService target, CancellationToken ct)
    {
        if (!(await RescueBySshAsync(datacenter, ct))(target.Node)
            || (await ReadStateAsync(datacenter, target.Node, target.Service, ct)).State is not { } state
            || CephRescueRules.Classify(state) is not { Cause: not CephFailureCause.Other } failure)
            return null;
        var cause = $"{CephRescueRules.CauseText(target.Kind, failure)} {CephRescueRules.AdviceText(failure.Cause)}".TrimEnd();
        return F(Messages.CephRescue_RestartFailed, target.Service, cause);
    }

    /// <summary>Rebuild tracked in the job: % degraded and misplaced at each new reading, until HEALTH_OK or the parameter's timeout.</summary>
    private JobStep RebuildStep(DatacenterRecord datacenter)
    {
        var minutes = Math.Max(1, settings.GetInteger(CephSettings.RebuildMinutes));
        return new JobStep(Messages.CephRescue_Step_Rebuild, async (context, token) =>
        {
            var deadline = time.GetUtcNow() + TimeSpan.FromMinutes(minutes);
            var poll = settings.PollInterval();
            using var wait = CancellationTokenSource.CreateLinkedTokenSource(token, context.Interrupted);
            while (true)
            {
                var overview = await ceph.GetOverviewAsync(datacenter.Id, true, wait.Token);
                if (CephRescueRules.IsRecovered(overview))
                {
                    await context.ReportAsync(Messages.CephRescue_Rebuild_Done);
                    return null;
                }

                // Nothing to rebuild but another service stays stopped (osd.4 while a monitor is being restarted): no point waiting for HEALTH_OK.
                if (CephRescueRules.NothingToRebuild(overview) && CephRescueRules.Failing(overview) is { Count: > 0 } others)
                {
                    context.Warn(F(Messages.CephRescue_Rebuild_Others, ObjectList.Block(others.Select(o => o.Service))));
                    return null;
                }

                await context.ReportAsync(CephRescueRules.RebuildText(overview));
                if (time.GetUtcNow() >= deadline)
                {
                    context.Warn(F(Messages.CephRescue_Rebuild_Late, minutes));
                    return null;
                }

                await Task.Delay(poll, time, wait.Token);
            }
        }) { MaxDuration = TimeSpan.FromMinutes(minutes + 1) };
    }

    /// <summary>
    ///     "Reboot" an OSD: the systemd block is lifted first ("ceph-reset"). Without a ready key on the node, the step is
    ///     skipped; a key failure stops nothing (the restart will tell what remains).
    /// </summary>
    private JobStep ResetFailedStep(OsdStepArgs step) =>
        new(F(Messages.CephRescue_Step_Reset, step.Name), async (context, token) =>
        {
            if (!(await RescueBySshAsync(step.Datacenter, token))(step.Node))
            {
                await context.ReportAsync(F(Messages.CephRescue_Reset_Skipped, step.Name, F(Messages.CephRescue_SshNotReady, step.Node)));
                return null;
            }

            // Service active: nothing is blocked, the action (reset-failed) has nothing to lift and is not run.
            if (CephRescueRules.NothingToUnblock((await ReadStateAsync(step.Datacenter, step.Node, step.Name, token)).State))
            {
                await context.ReportAsync(F(Messages.CephRescue_Reset_Nothing, step.Name));
                return null;
            }

            try
            {
                var run = await ssh.RunAsync(step.Datacenter, step.Node, NodeSshCommand.CephReset, step.User, lines => context.AppendOutputAsync(lines), token, step.Name);
                if (!run.Success)
                    context.Warn(F(Messages.CephRescue_Reset_Skipped, step.Name, run.Error ?? run.Tail));
            }
            catch (ApiException ex)
            {
                context.Warn(F(Messages.CephRescue_Reset_Skipped, step.Name, ex.Message));
            }

            return null;
        });
}
