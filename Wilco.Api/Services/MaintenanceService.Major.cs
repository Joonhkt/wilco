using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Entities.Validation;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Services;

/// <summary>
///     "Upgrade to 9" (Proxmox VE 8 → 9): a node maintenance whose update is the version upgrade.
///     Cluster prerequisites read (all nodes on 8.4 or already on 9, all online, Ceph Squid, no other maintenance), pve8to9 on the node
///     (no FAIL), node repositories (mixed file: blocking); "Confirm" (maintenance reads, nothing is written) mandatory before
///     "Start", valid for the configured delay; only one node at a time (datacenter reservation). Job: checks, evacuation,
///     pve8to9 re-read, repositories and dist-upgrade ("pve-upgrade", detached unit), restart always, return of the node, version 9 re-read,
///     accepted third-party repositories restored, Ceph, VMs brought back. First failure: everything stops, what remains is said.
/// </summary>
internal sealed partial class MaintenanceService
{
    /// <summary>"Confirm" succeeded by (datacenter, node, person): its time. A start consumes it.</summary>
    private static readonly ConcurrentDictionary<string, DateTimeOffset> _MajorValidated = new(StringComparer.Ordinal);

    private static string MajorKey(string datacenterId, string node, AppUser user) => $"{datacenterId}|{node}|{user.Id}";

    /// <summary>Upgrade started on this node: the rule followed and the accepted third-party repositories.</summary>
    internal sealed record MajorLaunch(DistUpgradeRule Rule, IReadOnlyList<string> Keep);

    /// <summary>Operations of an upgrade: all except the host copy, restart always, through the SSH key.</summary>
    private static MaintenanceRequest MajorRequest(NodeMajorUpgradeRequest request) => new()
    {
        Operations = MaintenanceOperations.All & ~MaintenanceOperations.BackupHost, Reboot = MaintenanceRebootMode.Always, UpdateMode = MaintenanceUpdateMode.Ssh,
        ArrivalStorages = new Dictionary<string, string>(request.ArrivalStorages, StringComparer.Ordinal)
    };

    public async Task<NodeMajorUpgradeDto> GetMajorAsync(string datacenterId, string node, AppUser user, CancellationToken ct)
    {
        CheckNode(node);
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        return (await MajorStateAsync(datacenter, node, user, ct)).Dto;
    }

    public async Task<NodeMajorUpgradeDto> ValidateMajorAsync(string datacenterId, string node, NodeMajorUpgradeRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        CheckNode(node);
        var key = MajorKey(datacenterId, node, user);
        _MajorValidated.TryRemove(key, out _);
        var simulation = await SimulateAsync(datacenterId, node, MajorRequest(request), user, ct);
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var (dto, _) = await MajorStateAsync(datacenter, node, user, ct);
        if (dto.Blocked is null && simulation.Passes)
        {
            var now = time.GetUtcNow();
            _MajorValidated[key] = now;
            dto = dto with { ValidatedAt = now, ValidUntil = now + TimeSpan.FromMinutes(settings.GetInteger(MaintenanceSettings.MajorValidateMinutes)) };
        }

        logger.LogInformation("Montée de version de {Node} sur {Datacenter} validée par {User} : {Verdict}", node, datacenter.Name, user.Email,
            dto.ValidatedAt is null ? "refusée" : "bonne");
        return dto with { Simulation = simulation };
    }

    public async Task<JobDto> StartMajorAsync(string datacenterId, string node, NodeMajorUpgradeRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        CheckNode(node);
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        if (!string.Equals(request.Confirm?.Trim(), datacenter.Name, StringComparison.Ordinal))
            throw ApiException.Validation(string.Format(CultureInfo.CurrentCulture, Messages.Dist_Invalid_Confirm, datacenter.Name));
        var key = MajorKey(datacenterId, node, user);
        var window = TimeSpan.FromMinutes(settings.GetInteger(MaintenanceSettings.MajorValidateMinutes));
        if (!_MajorValidated.TryGetValue(key, out var validated) || time.GetUtcNow() - validated > window)
            throw ApiException.Validation(string.Format(CultureInfo.CurrentCulture, Messages.Dist_Node_ValidateFirst, (int)window.TotalMinutes));
        var (state, rule) = await MajorStateAsync(datacenter, node, user, ct);
        if (state.Blocked is { } blocked || rule is null)
            throw ApiException.Validation(state.Blocked ?? Messages.Dist_Node_NoRule);
        var keep = DistUpgradeRules.Keep(request.KeepRepos, state.Repos) ?? throw ApiException.Validation(Messages.Dist_Invalid_Repos);
        // One "Confirm", one start: the next one validates again.
        _MajorValidated.TryRemove(key, out _);
        await clients.EnsureNodeCommandArmedAsync(datacenter, user, NodeSshCommand.PveUpgrade, ct);
        return await StartReservedAsync(datacenter, node, MajorRequest(request), user, fromCluster: false, ct, major: new MajorLaunch(rule, keep));
    }

    private static void CheckNode(string node)
    {
        if (ProxmoxValidator.NodeName(node) is { } invalid)
            throw ApiException.Validation(invalid);
    }

    /// <summary>Prerequisites, pve8to9 and node repositories, read (nothing is written); the rule followed (null: no upgrade for this node).</summary>
    private async Task<(NodeMajorUpgradeDto Dto, DistUpgradeRule? Rule)> MajorStateAsync(DatacenterRecord datacenter, string node, AppUser user, CancellationToken ct)
    {
        var updates = await tools.UpdatesAsync(datacenter.Id, ct);
        var me = updates.FirstOrDefault(u => u.Node == node) ?? throw ApiException.NotFound(string.Format(CultureInfo.CurrentCulture, Messages.Dist_Node_Unknown, node));
        var dto = new NodeMajorUpgradeDto { Node = node };
        if (DistUpgradeRules.ForNode(me.PveVersion) is not { } rule)
            return (dto with { Blocked = Messages.Dist_Node_NoRule }, null);

        var prerequisites = new List<DistCheckLineDto>();
        // All nodes online, on the latest 8 (8.4) or already on 9: a cluster with mixed versions works for the duration of the upgrade.
        var behind = updates.Where(u => !u.Online || !(DistUpgradeRules.IsLatestMinor(u.PveVersion, rule) || DistUpgradeRules.PveRelease(u.PveVersion)?.StartsWith(
            rule.To.ToString(CultureInfo.InvariantCulture) + ".", StringComparison.Ordinal) == true)).Select(u => $"{u.Node} {u.PveVersion}".Trim()).ToList();
        prerequisites.Add(behind.Count == 0
            ? Ok(Messages.Dist_Node_Versions, string.Format(CultureInfo.CurrentCulture, Messages.Dist_Node_VersionsOk, rule.From, DistUpgradeRules.LatestMinor(rule)))
            : Bad(Messages.Dist_Node_Versions, string.Format(CultureInfo.CurrentCulture, Messages.Dist_Node_VersionsBehind, ObjectList.Block(behind),
                rule.From, DistUpgradeRules.LatestMinor(rule))));

        // Ceph: Squid required (Reef blocking), its upgrade stays outside wilco; unreadable while it is there: blocking.
        var ceph = await CephReader.ReadAsync(clients.CreateReader(datacenter), await inventory.GetNodesAsync(datacenter, ct), CephParts.Status, ct);
        var release = ceph.Installed ? CephStatusParser.Release(ceph.Status) : null;
        prerequisites.Add(ceph.Unreachable || CephPresenceRules.Of(ceph.Installed, ceph.Error, seenPresent: false) == CephPresence.Unreadable
            ? Bad(Messages.Dist_Node_Ceph, ceph.Error is null ? Messages.Dist_Check_Unread : CephPresenceRules.Line(ceph.Error))
            : DistUpgradeRules.CephReady(ceph.Installed, release, rule)
                ? Ok(Messages.Dist_Node_Ceph, ceph.Installed ? release : Messages.Dist_Node_CephAbsent)
                : Bad(Messages.Dist_Node_Ceph, string.Format(CultureInfo.CurrentCulture, Messages.Dist_Node_CephOld, release ?? "?", DistUpgradeRules.CephMajorRequired(rule))));

        // No other maintenance on the cluster: only one node at a time (the reservation checks it again at start).
        var others = maintenances.TitlesIn(datacenter.Id).ToList();
        prerequisites.Add(others.Count == 0 && maintenances.ActiveCluster(datacenter.Id) is null
            ? Ok(Messages.Dist_Node_Alone, Messages.Dist_Node_AloneOk)
            : Bad(Messages.Dist_Node_Alone, ObjectList.Lines(others.Select(o => o.Value))));

        // pve8to9 and node repositories (read only, neither armed nor audited).
        var (report, sources) = await Pve8to9Async(datacenter, node, user, ct);
        prerequisites.Add(Pve8to9Rules.Passes(report)
            ? report.Warnings > 0
                ? new DistCheckLineDto { Label = "pve8to9", Status = DistCheckStatus.Warning, Detail = string.Format(CultureInfo.CurrentCulture, Messages.Dist_Node_Pve8to9Warn, report.Passed, report.Warnings) }
                : Ok("pve8to9", string.Format(CultureInfo.CurrentCulture, Messages.Dist_Node_Pve8to9Ok, report.Passed))
            : Bad("pve8to9", report.Error ?? string.Format(CultureInfo.CurrentCulture, Messages.Dist_Node_Pve8to9Fail, report.Failures)));
        // Boot (pve8to9 is not enough): space for the 9 kernel blocking, EFI partitions and UEFI entry as a warning.
        prerequisites.Add(await BootLineAsync(datacenter, node, ct));
        prerequisites.Add(sources is null ? Bad(Messages.Dist_Check_Repos, Messages.Dist_Check_Unread) : DistUpgradeRules.SourcesLine(sources, onNode: true));

        var window = TimeSpan.FromMinutes(settings.GetInteger(MaintenanceSettings.MajorValidateMinutes));
        DateTimeOffset? validated = _MajorValidated.TryGetValue(MajorKey(datacenter.Id, node, user), out var at) && time.GetUtcNow() - at <= window ? at : null;
        return (dto with
        {
            From = rule.FromLabel, To = rule.ToLabel, Prerequisites = prerequisites, Pve8to9 = report, ValidatedAt = validated, ValidUntil = validated + window,
            Repos = sources is null ? [] : DistUpgradeRules.ThirdParty(sources, rule), Blocked = DistUpgradeRules.Blocked(prerequisites)
        }, rule);

        static DistCheckLineDto Ok(string label, string? detail) => new() { Label = label, Status = DistCheckStatus.Ok, Detail = detail };
        static DistCheckLineDto Bad(string label, string? detail) => new() { Label = label, Status = DistCheckStatus.Blocking, Detail = detail };
    }

    /// <summary>
    ///     "Boot" row of "Upgrade to 9": unreadable, warning (pve8to9 already went through the same key); space for a kernel
    ///     lacking, blocking; EFI partition not kept up to date or UEFI entry out of order, warning (the first flaw).
    /// </summary>
    private async Task<DistCheckLineDto> BootLineAsync(DatacenterRecord datacenter, string node, CancellationToken ct)
    {
        var (facts, error) = await NodeBootService.ReadAsync(ssh, datacenter, node, ct);
        var minMb = settings.GetInteger(BootSettings.MinFreeMb);
        if (facts is null)
            return Line(DistCheckStatus.Warning, string.Format(CultureInfo.CurrentCulture, Messages.Dist_Node_BootUnread, error?.ToString()));
        if (NodeBootRules.Short(facts, minMb).Count > 0)
            return Line(DistCheckStatus.Blocking, NodeBootRules.SpaceDetail(facts, minMb));
        if (NodeBootRules.EspProblems(facts) is { Count: > 0 } problems)
            return Line(DistCheckStatus.Warning, NodeBootRules.Text(facts, problems[0]));
        return Line(DistCheckStatus.Ok, string.Format(CultureInfo.CurrentCulture, Messages.Dist_Node_BootOk, InventoryFigures.Size((facts.BootFreeKb ?? 0) * 1024),
            NodeBootRules.KernelCount(facts)));

        static DistCheckLineDto Line(DistCheckStatus status, string detail) => new() { Label = Messages.Dist_Node_Boot, Status = status, Detail = detail };
    }

    /// <summary>"pve8to9" through the SSH key: its result, then the node repositories (after the separator line); a failed reading says so.</summary>
    private async Task<(Pve8to9ReportDto Report, DistCheckRead? Sources)> Pve8to9Async(DatacenterRecord datacenter, string node, AppUser user, CancellationToken ct)
    {
        var read = await ssh.RunAsync(datacenter, node, NodeSshCommand.Pve8to9, user, static _ => Task.CompletedTask, ct);
        if (!read.Success)
            return (new Pve8to9ReportDto { Node = node, Error = string.IsNullOrWhiteSpace(read.Stderr) ? read.Error ?? Messages.Dist_Check_Unread : read.Stderr }, null);
        var lines = read.Output.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var marker = Array.IndexOf(lines, NodeSshRules.SourcesMarker);
        var report = Pve8to9Rules.Parse(node, marker < 0 ? lines : lines[..marker]);
        return (report, marker < 0 ? null : DistUpgradeRules.ParseCheck(lines[(marker + 1)..]));
    }

    /// <summary>Update of an upgrade: empty node, pve8to9 re-read (no FAIL), VM guard, then repositories and dist-upgrade.</summary>
    private List<JobStep> PlanMajor(MaintenanceRun run, MajorLaunch major) =>
    [
        EmptyNodeStep(run, beforeUpdate: true),
        new JobStep(Messages.Dist_NodeStep_Pve8to9, async (context, token) =>
        {
            var (report, _) = await Pve8to9Async(run.Datacenter, run.Node, run.User, token);
            await context.AppendOutputAsync(report.Raw);
            if (!Pve8to9Rules.Passes(report))
                throw MajorStop(NodeUpgradeStep.Pve8to9, report.Error ?? string.Format(CultureInfo.CurrentCulture, Messages.Dist_Node_Pve8to9Fail, report.Failures));
            await context.ReportAsync(string.Format(CultureInfo.CurrentCulture, Messages.Dist_Node_Pve8to9Warn, report.Passed, report.Warnings));
            return null;
        }) { Guard = true },
        DownGuardStep(run, stops: true),
        new JobStep(string.Format(CultureInfo.CurrentCulture, Messages.Dist_NodeStep_Upgrade, run.Node, major.Rule.FromLabel, major.Rule.ToLabel),
            (context, token) => MajorUpgradeAsync(run, major, context, token)) { Guard = true }
    ];

    /// <summary>
    ///     "pve-upgrade": output copied into the step; apt is never cut (neither on timeout nor on job cancellation): on timeout, a manual
    ///     action. Code 3: refused before any write; 4: apt-get update failed, repositories restored; other: packages partly changed.
    /// </summary>
    private async Task<string?> MajorUpgradeAsync(MaintenanceRun run, MajorLaunch major, JobStepContext context, CancellationToken ct)
    {
        var argument = DistUpgradeRules.ReposArgument(major.Rule, []) ?? throw ApiException.Validation(Messages.Dist_Invalid_Repos);
        await EnsureCanStopAsync(run, ct);
        var forward = 1;
        var upgrade = ssh.RunAsync(run.Datacenter, run.Node, NodeSshCommand.PveUpgrade, run.User,
            lines => Volatile.Read(ref forward) == 1 ? context.AppendOutputAsync(lines) : Task.CompletedTask, CancellationToken.None, argument,
            auditDetails: string.Format(CultureInfo.CurrentCulture, Messages.Dist_Node_Audit, run.Node, major.Rule.FromLabel, major.Rule.ToLabel));
        var minutes = settings.GetInteger(MaintenanceSettings.MajorUpgradeMinutes);
        if (!await BoundedWait.FinishedWithinAsync(upgrade, TimeSpan.FromMinutes(minutes), time, ct))
        {
            Interlocked.Exchange(ref forward, 0);
            _ = NoteLateUpgradeAsync(run, context, upgrade);
            throw new JobManualActionRequiredException(new JobManualAction(
                string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_Ssh_UpgradeTimeout, run.Node, minutes), $"journalctl -u {NodeSshRules.MajorUpgradeUnit}", CanSkip: false)
            {
                NotYet = () => AptStillRuns(upgrade, run.Node)
            });
        }

        var result = await upgrade;
        if (result.Success)
        {
            await context.ReportAsync(string.Format(CultureInfo.CurrentCulture, Messages.Dist_Node_UpgradeDone, run.Node, major.Rule.ToLabel));
            return null;
        }

        var detail = string.IsNullOrWhiteSpace(result.Stderr) ? result.Error ?? "" : result.Stderr;
        throw result.ExitCode switch
        {
            3 => MajorStop(NodeUpgradeStep.Pve8to9, detail),
            4 when await ReposPendingAsync(run) => new InvalidOperationException($"{detail} {Messages.Dist_NodeNext_ReposPending}".Trim()),
            4 => MajorStop(NodeUpgradeStep.Repos, detail),
            _ => MajorStop(NodeUpgradeStep.DistUpgrade, detail)
        };
    }

    /// <summary>The node still has the repositories of the upgrade; not said (older script): they are back.</summary>
    private async Task<bool> ReposPendingAsync(MaintenanceRun run)
    {
        var facts = await ssh.RunAsync(run.Datacenter, run.Node, NodeSshCommand.Facts, run.User, _ => Task.CompletedTask, CancellationToken.None);
        return facts.Success && NodeTuningRules.ParseFacts(facts.Output) is { ReposPending: true };
    }

    /// <summary>After the node is back: version re-read (the target, otherwise stop), then accepted third-party repositories restored (an apt
    /// refusal is said, not blocking).</summary>
    private JobStep MajorCheckStep(MaintenanceRun run, MajorLaunch major) =>
        new(string.Format(CultureInfo.CurrentCulture, Messages.Dist_NodeStep_Version, run.Node, major.Rule.ToLabel), async (context, token) =>
        {
            JsonElement version;
            try
            {
                version = await clients.CreateReader(run.Datacenter).GetAsync<JsonElement>($"nodes/{Uri.EscapeDataString(run.Node)}/version", ct: token);
            }
            catch (ApiException ex)
            {
                throw MajorStop(NodeUpgradeStep.Checks, ex.Message);
            }

            if (NicPinningRules.PveMajor(version) != major.Rule.To)
                throw MajorStop(NodeUpgradeStep.Checks, string.Format(CultureInfo.CurrentCulture, Messages.Dist_Node_StillOld, run.Node,
                    NicPinningRules.PveMajor(version)?.ToString(CultureInfo.InvariantCulture) ?? "?", major.Rule.ToLabel));

            var back = await ssh.RunAsync(run.Datacenter, run.Node, NodeSshCommand.RepoBack, run.User, lines => context.AppendOutputAsync(lines), token,
                DistUpgradeRules.ReposArgument(major.Rule, major.Keep));
            if (DistUpgradeRules.RepoWarning(back.Output.Split('\n')) is { } off)
                context.Warn(off);
            if (!back.Success)
                context.Warn(string.Format(CultureInfo.CurrentCulture, Messages.Dist_Node_RepoBackFailed, back.Error ?? back.Stderr));
            await context.ReportAsync(string.Format(CultureInfo.CurrentCulture, Messages.Dist_Node_VersionOk, run.Node, major.Rule.ToLabel));
            return null;
        }) { Guard = true };

    private static InvalidOperationException MajorStop(NodeUpgradeStep step, string reason) =>
        new($"{reason} {DistUpgradeSequence.NextSteps(step)}".Trim());
}
