using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>
///     Ceph consistency check before any action (no. 32·71): the monmap and ceph.conf read through the Proxmox API, the folders of
///     /var/lib/ceph and the services read through the SSH key read only ("ceph-layout"), compared by <see cref="CephConsistencyRules" />
///     (pure core). Nothing is written to produce it. Discrepancies that block the action refuse it (audited) unless explicitly decided
///     otherwise; the
///     repair of a discrepancy is an armed job: ceph.conf rewritten without the rest (old one kept on the node), folder set aside, monitor
///     removed from the monmap then recreated (quorum checked before), manager restarted.
/// </summary>
internal sealed partial class CephSetupService
{
    private static readonly TimeSpan _LayoutLimit = TimeSpan.FromSeconds(25);

    /// <summary>What the check read: the returned state, Ceph read again, and the nodes where the SSH key can act.</summary>
    private sealed record ConsistencyRead(CephConsistencyDto Dto, CephOverviewDto? Overview, Func<string, bool> Ready)
    {
        public IReadOnlyList<CephConsistencyIssue> Issues => Dto.Issues;
    }

    public async Task<CephConsistencyDto> ConsistencyAsync(string datacenterId, CancellationToken ct) =>
        (await ReadConsistencyAsync(await inventory.GetDatacenterAsync(datacenterId, ct), ct)).Dto;

    private async Task<ConsistencyRead> ReadConsistencyAsync(DatacenterRecord datacenter, CancellationToken ct)
    {
        var running = Running(datacenter.Id);
        var dto = new CephConsistencyDto { Datacenter = datacenter.ToRef(), RunningJobId = running?.Id, RunningJobTitle = running?.Title };
        CephOverviewDto overview;
        try
        {
            overview = await ceph.GetOverviewAsync(datacenter.Id, true, ct);
        }
        catch (ApiException)
        {
            return new ConsistencyRead(dto with { Note = Messages.CephCheck_Unavailable }, null, _ => false);
        }

        // No Ceph (or unreadable, the page already says so): nothing to compare.
        if (!overview.Available || overview.Monitors.Count == 0)
            return new ConsistencyRead(dto, overview, _ => false);

        var online = (await inventory.GetNodesAsync(datacenter, ct)).Where(n => n.Online).Select(n => n.Name).Order(StringComparer.Ordinal).ToList();
        var ready = await RescueBySshAsync(datacenter, ct);
        var conf = await ReadConfAsync(datacenter, overview, online, ct);
        var layouts = await Task.WhenAll(online.Select(n => ready(n) ? ReadLayoutAsync(datacenter, n, ct) : Task.FromResult(new CephNodeLayout(n, false, [], new HashSet<string>()))));
        var input = new CephConsistencyInput
        {
            Monmap = Monmap(overview), Managers = Managers(overview), Conf = conf, Layouts = layouts,
            Osds = overview.Hosts.SelectMany(h => h.Osds).Select(o => o.Id).ToHashSet()
        };
        var unread = layouts.Where(l => !l.Read).Select(l => l.Node).ToList();
        var note = conf is null ? Messages.CephCheck_Unavailable
            : unread.Count > 0 ? string.Join(' ', unread.Select(n => F(Messages.CephCheck_Unread, n))) : null;
        return new ConsistencyRead(dto with { Checked = true, Issues = CephConsistencyRules.Check(input), Note = note, CanRepair = online.Any(ready) }, overview, ready);
    }

    private static IReadOnlyList<CephMonmapEntry> Monmap(CephOverviewDto overview) =>
        [.. overview.Monitors.Select(m => new CephMonmapEntry(m.Name, CephConsistencyRules.HostOf(m.Address), m.InQuorum))];

    private static IReadOnlyList<string> Managers(CephOverviewDto overview) =>
        [.. (overview.Managers.Active is { } active ? [active] : Enumerable.Empty<string>()).Concat(overview.Managers.Standbys).Distinct(StringComparer.Ordinal)];

    /// <summary>ceph.conf (GET ceph/cfg/raw) read by the node that answered for Ceph, otherwise by another; null if unreadable.</summary>
    private async Task<string?> ReadConfAsync(DatacenterRecord datacenter, CephOverviewDto overview, IReadOnlyList<string> online, CancellationToken ct)
    {
        var reader = clients.CreateReader(datacenter);
        foreach (var node in (overview.Node is { } first ? [first] : Enumerable.Empty<string>()).Concat(online).Distinct(StringComparer.Ordinal).Take(3))
        {
            try
            {
                return await reader.GetAsync<string>($"nodes/{node}/ceph/cfg/raw", ct: ct);
            }
            catch (ApiException)
            {
                // This node does not answer for Ceph: another one.
            }
        }

        return null;
    }

    /// <summary>"ceph-layout" (read only, neither arming nor audit): folders and services of the node; not read if the key does not answer.</summary>
    private async Task<CephNodeLayout> ReadLayoutAsync(DatacenterRecord datacenter, string node, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(_LayoutLimit);
        try
        {
            var run = await ssh.RunAsync(datacenter, node, NodeSshCommand.CephLayout, AppUser.System, static _ => Task.CompletedTask, limit.Token);
            return run.Success ? CephConsistencyRules.ParseLayout(node, run.Output) : new CephNodeLayout(node, false, [], new HashSet<string>());
        }
        catch (ApiException)
        {
            return new CephNodeLayout(node, false, [], new HashSet<string>());
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return new CephNodeLayout(node, false, [], new HashSet<string>());
        }
    }

    /// <summary>
    ///     Before a Ceph action: the discrepancies that block it refuse it (409, audited, with the sentence that states them), unless explicitly
    ///     decided otherwise
    ///     (<paramref name="ignore" />), recorded too. Ceph or ceph.conf unreadable: the action proceeds (its own checks will speak).
    /// </summary>
    private async Task EnsureConsistentAsync(DatacenterRecord datacenter, CephGesture gesture, bool ignore, AppUser user, string asked, CancellationToken ct)
    {
        var blocking = CephConsistencyRules.Blocking((await ReadConsistencyAsync(datacenter, ct)).Issues, gesture);
        if (blocking.Count == 0)
            return;
        if (!ignore)
            throw await RefuseAsync(datacenter, user, asked, ApiException.InvalidState(CephConsistencyRules.RefusalText(blocking)));
        await audit.LogAsync(user, AuditActions.CephSetup, AuditEntityTypes.Datacenter, datacenter.Id,
            new AuditContext { EntityName = datacenter.Name, Datacenter = datacenter, Detail = Entities.Localization.AuditDetail.Of(nameof(Messages.CephCheck_Ignored), string.Join(Words.Semicolon, blocking.Select(i => i.Text.TrimEnd('.')))) });
    }

    // ------------------------------------------------------------------ repair

    public async Task<JobDto> RepairAsync(string datacenterId, CephRepairRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        EnsureIdle(datacenterId);
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var read = await ReadConsistencyAsync(datacenter, ct);
        var issue = read.Issues.FirstOrDefault(i => i.Id == request.IssueId);
        if (issue is null)
            throw await RefuseAsync(datacenter, user, request.IssueId ?? "?", ApiException.InvalidState(Messages.CephCheck_Repair_Unknown));
        var asked = Words.Labeled(issue.Text.TrimEnd('.'), issue.Node);
        if (issue.Repair == CephRepairKind.None)
            throw await RefuseAsync(datacenter, user, asked, ApiException.InvalidState(F(Messages.CephCheck_Repair_Refused, issue.Detail ?? issue.Text.TrimEnd('.'))));

        // The SSH key acts on the node of the discrepancy; ceph.conf (shared by the cluster) on a node that can read it, preferably that of Ceph.
        var node = issue.Node ?? (read.Overview?.Node is { } preferred && read.Ready(preferred) ? preferred : (await inventory.GetNodesAsync(datacenter, ct)).Where(n => n.Online).Select(n => n.Name).Order(StringComparer.Ordinal).FirstOrDefault(read.Ready));
        var needsKey = issue.Repair != CephRepairKind.RecreateMonitor;
        if (node is null || (needsKey && !read.Ready(node)))
            throw await RefuseAsync(datacenter, user, asked, ApiException.InvalidState(F(Messages.CephCheck_Repair_NoKey, node ?? datacenter.Name)));

        var steps = RepairSteps(datacenter, user, issue, node, read.Ready);
        var title = Words.Labeled(issue.RepairText, issue.Node ?? "ceph.conf");
        return await LaunchAsync(datacenter.Id, () => jobs.StartAsync(ToolIds.CephSetup, title, datacenter, user, steps, 1,
            $"/tools?dc={Uri.EscapeDataString(datacenter.Id)}&tool={ToolIds.CephSetup}"), ct);
    }

    private List<JobStep> RepairSteps(DatacenterRecord datacenter, AppUser user, CephConsistencyIssue issue, string node, Func<string, bool> ready)
    {
        var name = issue.Service is { } service && service.Contains('.', StringComparison.Ordinal) ? service[(service.IndexOf('.', StringComparison.Ordinal) + 1)..] : node;
        switch (issue.Repair)
        {
            case CephRepairKind.ConfWrite:
                return [ConfStep(datacenter, user, node)];
            case CephRepairKind.CleanDir:
                return [new JobStep(F(Messages.CephCheck_Step_Clean, issue.Service, node), async (context, token) =>
                {
                    // Checked again: the monitor is still not in the monmap (otherwise its folder is in use).
                    if ((await SureOverviewAsync(datacenter, token)).Monitors.Any(m => m.Name == name))
                        throw ApiException.InvalidState(Messages.CephCheck_Repair_Unknown);
                    await RunSshAsync(datacenter, user, node, NodeSshCommand.CephDirClean, issue.Service, null, context, token);
                    return null;
                }) { Guard = true }];
            case CephRepairKind.RestartService:
                return [new JobStep(F(Messages.CephCheck_Step_Restart, issue.Service, node), async (context, token) =>
                {
                    await RunSshAsync(datacenter, user, node, NodeSshCommand.CephUnblock, issue.Service, null, context, token);
                    return null;
                }, token => WaitManagerAsync(datacenter, name, token)) { Guard = true }];
            default:
                return RecreateMonitorSteps(datacenter, user, name, node, ready);
        }
    }

    /// <summary>
    ///     Ceph read again in a repair step: unreadable, or without a single monitor, refused. An empty list never means "no longer in the monmap".
    /// </summary>
    private async Task<CephOverviewDto> SureOverviewAsync(DatacenterRecord datacenter, CancellationToken ct)
    {
        var overview = await ceph.GetOverviewAsync(datacenter.Id, true, ct);
        return overview.Available && overview.Monitors.Count > 0
            ? overview
            : throw ApiException.InvalidState(overview.Error ?? Messages.CephCheck_Unavailable);
    }

    /// <summary>ceph.conf rewritten without the leftovers of a removed monitor (read just before: the discrepancy may have changed), the old one
    /// kept on the node.</summary>
    private JobStep ConfStep(DatacenterRecord datacenter, AppUser user, string node) =>
        new(Messages.CephCheck_Step_Backup, async (context, token) =>
        {
            var overview = await SureOverviewAsync(datacenter, token);
            var conf = await ReadConfAsync(datacenter, overview, [node], token) ?? throw ApiException.InvalidState(Messages.CephCheck_Unavailable);
            var (sections, hosts) = CephConsistencyRules.StaleInConf(conf, Monmap(overview));
            if (sections.Count + hosts.Count == 0)
            {
                await context.ReportAsync(Messages.CephCheck_ConfAlready);
                return null;
            }

            await RunSshAsync(datacenter, user, node, NodeSshCommand.CephConfWrite, null, CephConsistencyRules.WithoutMonitors(conf, sections, hosts), context, token,
                F(Messages.CephCheck_Audit_Conf, ObjectList.Block(sections.Select(s => $"[mon.{s}]").Concat(hosts))));
            // Read again: ceph.conf no longer keeps anything extra.
            var after = await ReadConfAsync(datacenter, overview, [node], token) ?? "";
            var (left, leftHosts) = CephConsistencyRules.StaleInConf(after, Monmap(overview));
            if (left.Count + leftHosts.Count > 0)
                throw ApiException.InvalidState(F(Messages.CephCheck_ConfStill, ObjectList.Block(left.Select(s => $"[mon.{s}]").Concat(leftHosts))));
            return null;
        }) { Guard = true };

    /// <summary>
    ///     Monitor in the monmap but stopped: quorum checked (more than half answers, two at least), removed from the monmap (DELETE ceph/mon),
    ///     remaining folder set aside, consistent ceph.conf, recreated (POST ceph/mon), then awaited in the quorum.
    /// </summary>
    private List<JobStep> RecreateMonitorSteps(DatacenterRecord datacenter, AppUser user, string name, string node, Func<string, bool> ready)
    {
        var steps = new List<JobStep>
        {
            new JobStep(F(Messages.CephCheck_Step_Quorum, name), async (context, token) =>
            {
                var overview = await SureOverviewAsync(datacenter, token);
                var count = overview.Monitors.Count;
                var inQuorum = overview.Monitors.Count(m => m.InQuorum);
                if (overview.Monitors.Any(m => m.Name == name && m.InQuorum))
                    throw ApiException.InvalidState(Messages.CephCheck_Repair_Unknown);
                if (overview.Monitors.Any(m => m.Name == name) && !CephConsistencyRules.CanRemoveMonitor(count, inQuorum))
                    throw ApiException.InvalidState(F(Messages.CephCheck_Quorum_Lost, name, inQuorum, count));
                await context.ReportAsync(CephRescueRules.QuorumText(overview));
                return null;
            }) { Guard = true },
            new JobStep(F(Messages.CephCheck_Step_Remove, name), async token =>
            {
                if ((await SureOverviewAsync(datacenter, token)).Monitors.All(m => m.Name != name))
                    return null;
                return await WriteAsync(datacenter, user, AuditActions.CephSetup, node, F(Messages.CephCheck_Audit_Remove, name),
                    writer => writer.DeleteAsync($"nodes/{node}/ceph/mon/{Uri.EscapeDataString(name)}", null, token));
            }) { Guard = true }
        };
        if (ready(node))
        {
            steps.Add(new JobStep(F(Messages.CephCheck_Step_Clean, $"mon.{name}", node), async (context, token) =>
            {
                await RunSshAsync(datacenter, user, node, NodeSshCommand.CephDirClean, $"mon.{name}", null, context, token);
                return null;
            }) { Guard = true });
            steps.Add(ConfStep(datacenter, user, node));
        }

        steps.Add(new JobStep(F(Messages.CephCheck_Step_Create, name), token =>
            WriteAsync(datacenter, user, AuditActions.CephSetup, node, F(Messages.CephCheck_Audit_Recreate, name),
                writer => writer.PostAsync($"nodes/{node}/ceph/mon/{Uri.EscapeDataString(name)}", null, token)),
            token => WaitMonitorBackAsync(datacenter, new CephFailingService($"mon.{name}", "mon", node), token)) { Guard = true });
        return steps;
    }

    /// <summary>SSH key command run in a job (armed and audited by the SSH service); on failure, the step fails with the last line.</summary>
    private async Task RunSshAsync(DatacenterRecord datacenter, AppUser user, string node, NodeSshCommand command, string? argument, string? input, JobStepContext context,
        CancellationToken ct, string? details = null)
    {
        var run = await ssh.RunAsync(datacenter, node, command, user, lines => context.AppendOutputAsync(lines), ct, argument, input: input, auditDetails: details);
        if (run.Success)
            return;
        throw ApiException.InvalidState(F(Messages.CephOsd_Ssh_Failed, NodeSshRules.Wire(command, argument), node, LastLine(run) ?? run.Error));
    }

    /// <summary>Manager read again (Ceph view) until it is registered, at most for the delay of the "ceph.osd.retour" parameter.</summary>
    private async Task WaitManagerAsync(DatacenterRecord datacenter, string name, CancellationToken ct)
    {
        var deadline = time.GetUtcNow() + TimeSpan.FromSeconds(settings.GetInteger(CephSettings.OsdBackSeconds));
        var poll = settings.PollInterval();
        while (true)
        {
            if (Managers(await ceph.GetOverviewAsync(datacenter.Id, true, ct)).Contains(name, StringComparer.Ordinal))
                return;
            if (time.GetUtcNow() >= deadline)
                throw ApiException.InvalidState(F(Messages.CephCheck_NotBack, $"mgr.{name}"));
            await Task.Delay(poll, time, ct);
        }
    }
}
