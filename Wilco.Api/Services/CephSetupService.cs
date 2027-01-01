using System.Diagnostics;
using System.Globalization;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

public interface ICephSetupService
{
    /// <summary>Deep scrub of a PG or a pool (no. 32·55) through the SSH key: refused if noscrub or nodeep-scrub is set; armed and audited.</summary>
    Task<OperationResult> ScrubAsync(string datacenterId, CephScrubRequest request, AppUser user, CancellationToken ct);

    /// <summary>Repair of a damaged PG (no. 32·56) through the SSH key: only a PG that Ceph reports as damaged; armed and audited.</summary>
    Task<OperationResult> RepairPgAsync(string datacenterId, CephPgRepairRequest request, AppUser user, CancellationToken ct);

    /// <summary>Size quota of a pool (no. 32·54, 0: removed) through the SSH key; armed and audited.</summary>
    Task<OperationResult> SetQuotaAsync(string datacenterId, string pool, CephQuotaRequest request, AppUser user, CancellationToken ct);

    /// <summary>Nodes of the datacenter, state of Ceph on each, roles in place, free disks and choices proposed by default (nothing is
    /// modified).</summary>
    Task<CephSetupPlanDto> PlanAsync(string datacenterId, CancellationToken ct);

    /// <summary>"Configure Ceph": request validated again against the plan read again, then a job in sub-tasks (install, initialize, MON, MGR, OSD,
    /// pool).</summary>
    Task<JobDto> StartAsync(string datacenterId, CephSetupRequest request, AppUser user, CancellationToken ct);

    /// <summary>Window of an action on an OSD: disk the API will use, Ceph health, reason for a refusal (nothing is modified).</summary>
    Task<CephOsdActionInfoDto> OsdInfoAsync(string datacenterId, int osdId, CancellationToken ct);

    /// <summary>"Reboot" an OSD: safe stop according to Ceph (except an OSD already out of service), noout set, restart, noout removed (always
    /// attempted).</summary>
    Task<JobDto> RestartOsdAsync(string datacenterId, int osdId, AppUser user, bool ignoreConsistency = false, CancellationToken ct = default);

    /// <summary>"Stop" a running OSD (icon of the Ceph page): refused if Ceph says stopping is not safe (cmd-safety).</summary>
    Task<JobDto> StopOsdAsync(string datacenterId, int osdId, AppUser user, bool ignoreConsistency = false, CancellationToken ct = default);

    /// <summary>"Start" a stopped OSD (icon of the Ceph page): systemd block lifted, start, return awaited.</summary>
    Task<JobDto> StartOsdAsync(string datacenterId, int osdId, AppUser user, bool ignoreConsistency = false, CancellationToken ct = default);

    /// <summary>"Take out" an OSD (out, it keeps running): refused if a pool would keep fewer OSDs running and in the cluster than its
    /// min_size.</summary>
    Task<JobDto> OutOsdAsync(string datacenterId, int osdId, AppUser user, bool ignoreConsistency = false, CancellationToken ct = default);

    /// <summary>"Put back" an OSD that was taken out of the cluster (in).</summary>
    Task<JobDto> InOsdAsync(string datacenterId, int osdId, AppUser user, bool ignoreConsistency = false, CancellationToken ct = default);

    /// <summary>"Make room": space alerts, what takes the space, proposed actions (read only; <paramref name="node" />: its monitor first).</summary>
    Task<CephCleanupDto> CleanupAsync(string datacenterId, string? node, CancellationToken ct);

    /// <summary>"Clean up": checked actions validated again, armed, then a job (one step per action, Ceph read again at the end).</summary>
    Task<JobDto> StartCleanupAsync(string datacenterId, CephCleanupRequest request, AppUser user, CancellationToken ct);

    /// <summary>"Recreate" an OSD: name typed again, healthy Ceph, room, safe disk, then out, wait for "drained", stop, deletion and creation, in,
    /// start.</summary>
    Task<JobDto> RecreateOsdAsync(string datacenterId, int osdId, CephOsdRecreateRequest request, AppUser user, CancellationToken ct);

    /// <summary>"Remove" an OSD: name typed again, healthy Ceph and room, then out, wait for "drained", stop, deletion (disk wiped).</summary>
    Task<JobDto> RemoveOsdAsync(string datacenterId, int osdId, CephOsdRemoveRequest request, AppUser user, CancellationToken ct);

    /// <summary>"Wipe" window of an orphan OSD (node page): LVM group to delete and reasons for a refusal (nothing is modified).</summary>
    Task<CephOrphanInfoDto> OrphanInfoAsync(string datacenterId, string node, string disk, CancellationToken ct);

    /// <summary>"Wipe" the disk of an orphan OSD: name typed again, safe wipe checked again, then its LVM group deleted (one-step job).</summary>
    Task<JobDto> WipeOrphanAsync(string datacenterId, string node, string disk, CephOrphanWipeRequest request, AppUser user, CancellationToken ct);

    /// <summary>
    ///     "Ceph sites": request validated again against Ceph read again (<see cref="CephSiteRules" />), then a job: nodes filed in their site,
    ///     spread rule created, rule and copies of each pool. CRUSH map through the maintenance SSH key (no Proxmox API endpoint).
    /// </summary>
    Task<JobDto> SitesAsync(string datacenterId, CephSitesRequest request, AppUser user, CancellationToken ct);

    /// <summary>
    ///     "Add disks": healthy Ceph and not paused, request validated again against the plan read again (<see cref="CephOsdBatchRules" />), then a
    ///     job: one OSD at a time (SSH key or manual step), awaited up and in before the next; the first failure stops what follows.
    /// </summary>
    Task<JobDto> AddOsdsAsync(string datacenterId, CephOsdBatchRequest request, AppUser user, CancellationToken ct);

    /// <summary>
    ///     "Align" a node whose Ceph is behind (no. 32·81): healthy Ceph and monitors in quorum, then a job: noout, Ceph packages of the node
    ///     (SSH key), monitor, manager and OSDs restarted one by one (each awaited back, healthy PGs), noout removed, version check.
    /// </summary>
    Task<JobDto> AlignAsync(string datacenterId, CephAlignRequest request, AppUser user, CancellationToken ct);

    /// <summary>
    ///     API startup: noout set by an "Align" or a "Restart Ceph" that the restart interrupted (<see cref="CephAlignRules.LeftNoout" />)
    ///     removed (audited, in its launcher's name), unless another Ceph job or a maintenance is running on the datacenter. Ceph unreadable or removal
    ///     refused (production not armed): left, Health shows it ("noout set", "Remove" button). Never throws.
    /// </summary>
    Task ClearLeftNooutAsync(IReadOnlyList<JobDto> interrupted, CancellationToken ct);

    /// <summary>Nodes whose Ceph packages are behind, read just now (scheduler).</summary>
    Task<IReadOnlyList<string>> BehindNodesAsync(string datacenterId, CancellationToken ct);

    /// <summary>
    ///     "Clean up the alerts" (no. 32·91), read only: the recent daemon crashes that Ceph has not archived (SSH key, "ceph-crash-list"),
    ///     and the alerts that will remain (never masked), with the reason for a refusal.
    /// </summary>
    Task<CephAlertsDto> AlertsAsync(string datacenterId, CancellationToken ct);

    /// <summary>
    ///     "Clean up the alerts": archives the crashes the window showed and that are still there ("ceph-crash-archive", armed, audited); returns what
    ///     was archived and the remaining alerts, read again.
    /// </summary>
    Task<CephAlertsCleanDto> CleanAlertsAsync(string datacenterId, CephAlertsCleanRequest request, AppUser user, CancellationToken ct);

    /// <summary>Stopped Ceph services (OSD "down", monitor out of quorum) and their cause, read through the SSH key read only.</summary>
    Task<CephFailuresDto> FailuresAsync(string datacenterId, CancellationToken ct);

    /// <summary>"Unblock and restart" an OSD (or "Restart the monitor"): wait for the quorum, reset-failed and restart, return, rebuild
    /// tracked.</summary>
    Task<JobDto> UnblockAsync(string datacenterId, string service, AppUser user, bool ignoreConsistency = false, CancellationToken ct = default);

    /// <summary>
    ///     Consistency check (no. 32·71), read only: the monmap against ceph.conf, the folders and services of the nodes (SSH key), each
    ///     discrepancy with its proposed repair. Ceph actions run it first and refuse the discrepancies that block them.
    /// </summary>
    Task<CephConsistencyDto> ConsistencyAsync(string datacenterId, CancellationToken ct);

    /// <summary>
    ///     Health, "Take the OSD out": redundancy checked again (size and min_size of the pools), take out, wait for the recovery, then "you can remove
    ///     the disk"; never a destruction (action checked separately); recovery failed: the OSD put back "in".
    /// </summary>
    Task<JobDto> TakeOutOsdAsync(string datacenterId, int osdId, AppUser user, CancellationToken ct);

    /// <summary>Health, "Bring the OSD back": a running but out OSD put back "in".</summary>
    Task<JobDto> BackInOsdAsync(string datacenterId, int osdId, AppUser user, CancellationToken ct);

    /// <summary>
    ///     Health, "Spread the pools across sites": each pool that does not spread gets a rule that spreads (created if needed),
    ///     one pool at a time (the next one when Ceph is clean) or all at once; refused with its reason when it is not safe.
    /// </summary>
    Task<JobDto> SpreadPoolsAsync(string datacenterId, bool oneByOne, AppUser user, CancellationToken ct);

    /// <summary>Pools without a spare copy moved to size 3 / min_size 2 (POOL_NO_REDUNDANCY alert), one step per pool; refused if there are fewer
    /// than three nodes with OSDs.</summary>
    Task<JobDto> SetRedundancyAsync(string datacenterId, IReadOnlyList<string> pools, AppUser user, CancellationToken ct);

    /// <summary>Repair a consistency discrepancy (an armed job): ceph.conf without the rest, folder set aside, monitor recreated, manager
    /// restarted.</summary>
    Task<JobDto> RepairAsync(string datacenterId, CephRepairRequest request, AppUser user, CancellationToken ct);

    /// <summary>"Restart Ceph on a node": daemons in order, Ceph's answer to "can it stop?" per family, standby MDS, refusals; nothing is
    /// modified.</summary>
    Task<CephRestartPlanDto> RestartPlanAsync(string datacenterId, string node, CancellationToken ct);

    /// <summary>"Restart Ceph on a node" (no. 32·13): one daemon at a time, each on Ceph's approval, active MDS handed over to a standby first (an
    /// armed job).</summary>
    Task<JobDto> RestartNodeAsync(string datacenterId, CephRestartRequest request, AppUser user, CancellationToken ct);

    /// <summary>"New pool" and "New CephFS": Ceph read again (nodes, pools, storages, rules, MDS, CephFS), nothing is modified.</summary>
    Task<CephCreatePlanDto> CreatePlanAsync(string datacenterId, CancellationToken ct);

    /// <summary>"New pool" (no. 32·57): request validated again against Ceph read again, then a one-step job through the API (armed, audited, task
    /// tracked).</summary>
    Task<JobDto> CreatePoolAsync(string datacenterId, CephPoolCreateRequest request, AppUser user, CancellationToken ct);

    /// <summary>"New CRUSH rule" (no. 32·76): validated again against Ceph read again, created through the SSH key (one job).</summary>
    Task<JobDto> CreateCrushRuleAsync(string datacenterId, CephCrushRuleRequest request, AppUser user, CancellationToken ct);

    /// <summary>"Edit" a simple replicated CRUSH rule (no. 32·77): rebuilt, pools switched one by one, renamed (one job).</summary>
    Task<JobDto> EditCrushRuleAsync(string datacenterId, string rule, CephCrushRuleRequest request, AppUser user, CancellationToken ct);

    /// <summary>"Delete" a CRUSH rule that no pool uses (no. 32·78, one job).</summary>
    Task<JobDto> DeleteCrushRuleAsync(string datacenterId, string rule, AppUser user, CancellationToken ct);

    /// <summary>"New CephFS" (no. 32·58, 32·59): missing MDS created, awaited until ready, then the CephFS and its storage; one job through the
    /// API.</summary>
    Task<JobDto> CreateFsAsync(string datacenterId, CephFsCreateRequest request, AppUser user, CancellationToken ct);
}

/// <summary>
///     Ceph setup and actions on an OSD. Every write goes through the armed client (<see cref="ProxmoxClientFactory.CreateWriter" />)
///     and is audited (success and failure); each operation is a job step, the Proxmox task it launches being tracked by the job. Only
///     one Ceph operation at a time per datacenter (Configure Ceph, action on an OSD, maintenance of a node). Rules (default choices,
///     validation, order, health):
///     <see cref="CephSetupRules" />. Creating and deleting an OSD are reserved to root@pam by the Proxmox API (a token gets 403): through the
///     maintenance SSH key when it is installed on the node (arming, audit), otherwise a manual step with the exact command, validated
///     by itself as soon as the OSD appears (or disappears). An orphan OSD (ceph-… LVM group left on the disk) is wiped through the API
///     (<see cref="CephOrphanRules" />).
/// </summary>
internal sealed partial class CephSetupService(
    IInventoryService inventory,
    IProxmoxClientFactory clients,
    ICephService ceph,
    IJobRunner jobs,
    ITaskTracker tracker,
    IAuditService audit,
    ISettingsService settings,
    CephInstallRunner installer,
    NodeSshService ssh,
    TimeProvider time,
    CephPoolQuotaReader? quotaReader = null,
    MaintenanceRegistry? maintenances = null,
    IDiskEncryptionService? diskEncryption = null,
    ICephStopReader? cephStop = null,
    ILogger<CephSetupService>? log = null,
    ICephPauseMarks? pauseMarks = null) : ICephSetupService
{
    private readonly ILogger _Logger = log ?? (ILogger)Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;

    /// <summary>
    ///     "Already running" check and launch of a Ceph job, in one piece (two simultaneous requests do not both get through);
    ///     shared with <see cref="CephManageService" /> (editing or destroying a pool).
    /// </summary>
    internal static readonly SemaphoreSlim LaunchGate = new(1, 1);

    /// <summary>Base data read for the Ceph page, kept a few seconds; a launch always validates it on a new reading.</summary>
    private readonly AsyncTtlCache<CephSetupPlanDto> _Plans = new(time);

    /// <remarks>Taken from the short cache according to <see cref="CephSetupRules.PlanCacheKey" />.</remarks>
    public async Task<CephSetupPlanDto> PlanAsync(string datacenterId, CancellationToken ct)
    {
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var seconds = settings.GetInteger(CephSettings.SetupPlanCacheSeconds);
        return seconds <= 0 || CephSetupRules.PlanCacheKey(jobs.GetRecent(), datacenter.Id) is not { } key
            ? await PlanAsync(datacenter, ct)
            : await _Plans.GetOrAddAsync(key, TimeSpan.FromSeconds(seconds), token => PlanAsync(datacenter, token), ct);
    }

    public async Task<JobDto> StartAsync(string datacenterId, CephSetupRequest request, AppUser user, CancellationToken ct)
    {
        EnsureIdle(datacenterId);
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var plan = await PlanAsync(datacenter, ct);
        if (CephSetupRules.Validate(request, plan) is { } error)
            throw ApiException.Validation(error);
        // Before any action: ceph.conf, monmap, folders and services in agreement (otherwise the discrepancy is stated, with its repair).
        await EnsureConsistentAsync(datacenter, CephGesture.Setup, request.IgnoreConsistency, user, Messages.CephSetup_Title, ct);
        var network = plan.Initialized || string.IsNullOrWhiteSpace(request.Network) ? null : request.Network.Trim();
        var actions = CephSetupRules.Actions(request, plan);
        if (actions.Count == 0)
            throw ApiException.Validation(Messages.CephSetup_Nothing);
        var poolSize = CephSetupRules.PoolSize(request, plan);

        // Disks chosen now, checked again right before each creation (installations and monitors go first, "/dev" names can move).
        var chosen = await ChosenDisksAsync(datacenter, actions.Where(a => a is { Kind: CephSetupActionKind.Osd, Device: not null }).Select(a => (a.Node, a.Device!)), ct);

        var phases = new List<JobPhase>();
        void Phase(CephSetupActionKind kind, string label, bool parallel, bool blocking)
        {
            var steps = actions.Where(a => a.Kind == kind).Select(a => Step(datacenter, user, a, network, poolSize, chosen)).ToList();
            if (steps.Count > 0)
                phases.Add(JobPhase.Of(label, steps, parallel ? steps.Count : 1, blocking));
        }

        // Installations in parallel (one node does not wait for the other); the rest one by one, in Proxmox order.
        Phase(CephSetupActionKind.Install, Messages.CephSetup_Phase_Install, parallel: true, blocking: true);
        Phase(CephSetupActionKind.Init, Messages.CephSetup_Phase_Init, parallel: false, blocking: true);
        Phase(CephSetupActionKind.Monitor, Messages.CephSetup_Phase_Monitors, parallel: false, blocking: true);
        Phase(CephSetupActionKind.Manager, Messages.CephSetup_Phase_Managers, parallel: false, blocking: false);
        Phase(CephSetupActionKind.Osd, Messages.CephSetup_Phase_Osds, parallel: false, blocking: false);
        Phase(CephSetupActionKind.Pool, Messages.CephSetup_Phase_Pool, parallel: false, blocking: false);
        return await LaunchAsync(datacenter.Id, () => jobs.StartPhasesAsync(ToolIds.CephSetup,
            Messages.CephSetup_Title, datacenter, user, phases, $"/tools?dc={Uri.EscapeDataString(datacenter.Id)}&tool={ToolIds.CephSetup}"), ct);
    }

    public async Task<JobDto> SitesAsync(string datacenterId, CephSitesRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        EnsureIdle(datacenterId);
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var overview = await ceph.GetOverviewAsync(datacenter.Id, true, ct);
        if (!overview.Available)
            throw ApiException.InvalidState(overview.Error ?? Messages.CephSites_Unreadable);
        if (CephSiteRules.Validate(request, overview.Hosts, overview.Pools) is { } error)
            throw ApiException.Validation(error);
        var plan = CephSiteRules.Plan(request, overview.Hosts, overview.Pools);
        if (plan.IsEmpty)
            throw ApiException.Validation(Messages.CephSites_Nothing);
        // As for recreating an OSD: healthy Ceph and rebuild possible, otherwise the data would not follow the nodes.
        if (CephSiteRules.HealthReasons(overview) is { Count: > 0 } reasons)
            throw ApiException.InvalidState(F(Messages.CephSites_Refused, string.Join(Words.Semicolon, reasons)));

        // CRUSH map through the SSH key (root): each node to be filed carries it; the rules are created from the first node that has it.
        var nodes = CephSiteRules.Nodes(overview.Hosts).Select(h => h.Name).Order(StringComparer.Ordinal).ToList();
        var bySsh = await OsdBySshAsync(datacenter, ct);
        if (plan.Moves.FirstOrDefault(m => !bySsh(m.Node)) is { } missing)
            throw ApiException.InvalidState(F(Messages.CephOsd_Ssh_NotReady, ObjectList.Block(missing.Node)));
        if (CephHealthFixRules.MinAboveCopies(plan.Pools, overview.Pools) is { } single)
            throw ApiException.InvalidState(single);
        var rules = plan.Pools.Select(p => p.Rule).Distinct(StringComparer.Ordinal).Where(r => CephSiteRules.RuleArgument(r) is not null).ToList();
        var ruleNode = nodes.FirstOrDefault(bySsh);
        if (rules.Count > 0 && ruleNode is null)
            throw ApiException.InvalidState(F(Messages.CephOsd_Ssh_NotReady, ObjectList.Block(nodes)));
        var poolNode = ruleNode ?? overview.Node ?? nodes.FirstOrDefault() ?? throw ApiException.InvalidState(Messages.CephSites_Unreadable);

        var phases = new List<JobPhase>();
        var moves = plan.Moves.Select(m => new JobStep(
            m switch
            {
                { To: { } to, ToZone: { } zone } => F(Messages.CephSites_Step_MoveZone, m.Node, to, zone),
                { To: { } to } => F(Messages.CephSites_Step_Move, m.Node, to),
                _ => F(Messages.CephSites_Step_Unsite, m.Node)
            },
            (context, token) => SiteShellAsync(datacenter, user, m.Node, NodeSshCommand.CrushSite, NodeSshRules.CrushSiteArgument(m.To, m.ToZone)!, context, token)))
            .ToList();
        if (moves.Count > 0)
            phases.Add(JobPhase.Of(Messages.CephSites_Phase_Nodes, moves, 1, blocking: true));
        if (plan.Pools.Count > 0)
        {
            // One rule per disk class (and per node when going back out of sites), created if missing, then rule and copies of each pool.
            var steps = rules.Select(rule => new JobStep(F(Messages.CephSites_Step_Rule, rule),
                (context, token) => SiteShellAsync(datacenter, user, ruleNode!, NodeSshCommand.CrushRule, NodeSshRules.CrushRuleArgument(rule)!, context, token))).ToList();
            steps.AddRange(plan.Pools.Select(p =>
            {
                var label = F(Messages.CephSites_Step_Pool, p.Pool, p.Rule, p.Size, p.MinSize);
                return new JobStep(label, token => WriteAsync(datacenter, user, AuditActions.CephSites, poolNode, label,
                    w => w.PutAsync($"nodes/{poolNode}/ceph/pool/{Uri.EscapeDataString(p.Pool)}",
                    [
                        new("crush_rule", p.Rule), new("size", p.Size.ToString(CultureInfo.InvariantCulture)),
                        new("min_size", p.MinSize.ToString(CultureInfo.InvariantCulture))
                    ], token)));
            }));
            // Going back to fewer than 2 sites: the pools first, otherwise their PGs would have nowhere to go once the nodes are out of the sites.
            var pools = JobPhase.Of(plan.PoolsFirst ? Messages.CephSites_Phase_Back : Messages.CephSites_Phase_Pools, steps, 1, blocking: true);
            if (plan.PoolsFirst)
                phases.Insert(0, pools);
            else
                phases.Add(pools);
        }

        // Last, the wilco_* rules without a pool are removed (never another one, nor a rule still in use): at every run when the
        // node's script knows how, and always when a pool leaves a rule of the application (going back to fewer than 2 sites…).
        if (ruleNode is not null && (CephSiteRules.LeavesOwnRule(plan, overview.Pools) || await CanPruneAsync(datacenter, ruleNode, ct)))
            phases.Add(JobPhase.Of(Messages.CephSites_Phase_Prune,
            [
                new JobStep(Messages.CephSites_Step_Prune,
                    (context, token) => SiteShellAsync(datacenter, user, ruleNode, NodeSshCommand.CrushRulePrune, null, context, token))
            ], 1, blocking: true));

        return await LaunchAsync(datacenter.Id, () => jobs.StartPhasesAsync(ToolIds.CephSites, Messages.CephSites_Title, datacenter, user, phases,
            OriginPath(datacenter)), ct);
    }

    public async Task<JobDto> AddOsdsAsync(string datacenterId, CephOsdBatchRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        EnsureIdle(datacenterId);
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var disks = string.Join(", ", request.Disks.Select(d => $"{d.Node} {d.DevPath}"));
        await EnsureConsistentAsync(datacenter, CephGesture.Setup, request.IgnoreConsistency, user, disks, ct);
        // A new OSD rebalances the data: Ceph must be healthy and not paused. Refusal audited, with the requested disks.
        if (CephOsdBatchRules.Refusals(await ceph.GetOverviewAsync(datacenter.Id, true, ct)) is { Count: > 0 } reasons)
            throw await RefuseAsync(datacenter, user, disks, ApiException.InvalidState(F(Messages.CephOsdBatch_Refused, string.Join(Words.Semicolon, reasons))));
        var plan = await PlanAsync(datacenter, ct);
        if (CephOsdBatchRules.Validate(request, plan) is { } error)
            throw await RefuseAsync(datacenter, user, disks, ApiException.Validation(error));
        // "Hardware (SED)": each disk read again on its node, it must already encrypt by itself; otherwise refusal audited.
        if (request.Hardware && await HardwareBlockersAsync(datacenter, request.Disks, ct) is { Count: > 0 } blockers)
            throw await RefuseAsync(datacenter, user, disks, ApiException.Validation(F(Messages.CephOsdBatch_HardwareNotReady, ObjectList.Block(blockers))));
        var deviceClass = TextRules.NullIfBlank(request.DeviceClass);
        // Disks chosen now (data, DB and WAL), checked again right before each creation: minutes to hours later, "/dev" names can have moved.
        string[] shared = [.. new[] { TextRules.NullIfBlank(request.DbDevice), TextRules.NullIfBlank(request.WalDevice) }.OfType<string>().Distinct(StringComparer.Ordinal)];
        var chosen = await ChosenDisksAsync(datacenter, request.Disks.SelectMany(d => shared.Prepend(d.DevPath).Select(p => (d.Node, p))), ct);

        // norebalance during the batch (a single rebalancing at the end, not one per disk), removed even after a failure if it was set here.
        // Guard: a failed step (creation, or OSD not up and in in time) stops the following ones.
        var held = new BatchHold();
        var count = request.Disks.Count;
        var steps = new List<JobStep> { HoldStep(datacenter, user, held) with { Guard = true } };
        steps.AddRange(CephOsdBatchRules.Order(request.Disks).Select(d => new JobStep(F(Messages.CephOsdBatch_Step, d.Node, NodePlanRules.ShortDevice(d.DevPath)),
            async (context, token) =>
            {
                await EnsureSameDisksAsync(datacenter, d.Node, shared.Prepend(d.DevPath).ToDictionary(p => p, p => chosen.GetValueOrDefault((d.Node, p)), StringComparer.Ordinal), token);
                return await OsdShellAsync(datacenter, user, d.Node, NodeSshCommand.OsdCreate, d.DevPath, canSkip: true, context, token,
                    deviceClass: deviceClass, encrypted: request.Encrypted, dbDev: request.DbDevice, walDev: request.WalDevice);
            },
            token => WaitCreatedAsync(datacenter, d.Node, d.DevPath, token)) { Guard = true }));
        steps.Add(ReleaseStep(datacenter, user, held) with { Closing = true, Always = true });
        var phase = JobPhase.Of(Messages.CephOsdBatch_Phase, steps, 1, blocking: false, Messages.CephOsdBatch_PhaseDescription);
        return await LaunchAsync(datacenter.Id, () => jobs.StartPhasesAsync(ToolIds.CephOsd, F(Messages.CephOsdBatch_Title, count), datacenter, user,
            [phase], OriginPath(datacenter)), ct);
    }

    /// <summary>Identity now of disks about to be given to Ceph, by node and "/dev" name; a disk not read is absent (its creation is refused).</summary>
    private async Task<IReadOnlyDictionary<(string Node, string Device), DiskIdentity>> ChosenDisksAsync(DatacenterRecord datacenter,
        IEnumerable<(string Node, string Device)> disks, CancellationToken ct)
    {
        var chosen = new Dictionary<(string, string), DiskIdentity>();
        foreach (var node in disks.Distinct().GroupBy(d => d.Node, StringComparer.Ordinal))
        {
            var now = await DiskIdentitiesAsync(datacenter, node.Key, ct);
            foreach (var (_, device) in node)
                if (now.TryGetValue(device, out var disk))
                    chosen[(node.Key, device)] = disk;
        }

        return chosen;
    }

    /// <summary>
    ///     Disks that do not already encrypt by themselves (SED read again through the SSH key at creation time, never the cache: a disk may have
    ///     been replaced or
    ///     reset in the meantime); without a reading service, all of them.
    /// </summary>
    private async Task<IReadOnlyList<string>> HardwareBlockersAsync(DatacenterRecord datacenter, IReadOnlyList<CephDiskRef> disks, CancellationToken ct)
    {
        var seds = new Dictionary<string, NodeDiskSedDto>(StringComparer.Ordinal);
        foreach (var node in disks.Select(d => d.Node).Distinct(StringComparer.Ordinal))
            seds[node] = diskEncryption is null ? new NodeDiskSedDto { Node = node } : await diskEncryption.NodeAsync(datacenter, node, ct, fresh: true);
        return DiskSedRules.HardwareBlockers(disks.Select(d => (d.Node, d.DevPath)),
            (node, dev) => seds.GetValueOrDefault(node)?.Disks.FirstOrDefault(s => s.DevPath == dev));
    }

    /// <summary>Action on OSDs refused before launch: audited (what was requested and the reason), then the error.</summary>
    private async Task<ApiException> RefuseAsync(DatacenterRecord datacenter, AppUser user, string asked, ApiException refusal)
    {
        await audit.LogAsync(user, AuditActions.CephOsd, AuditEntityTypes.Datacenter, datacenter.Id,
            new AuditContext { EntityName = datacenter.Name, Datacenter = datacenter, Success = false, Detail = AuditDetail.Failure(asked, refusal.Message) });
        return refusal;
    }

    /// <summary>norebalance set by the batch (and so to be removed at its end); already set or unreadable: left as is.</summary>
    private sealed class BatchHold
    {
        public bool Owned { get; set; }
    }

    private const string Norebalance = "norebalance";

    private JobStep HoldStep(DatacenterRecord datacenter, AppUser user, BatchHold held) => new(Messages.CephOsdBatch_Step_Hold, async (context, token) =>
    {
        if (await FlagSetAsync(datacenter, Norebalance, token) != false)
        {
            await context.ReportAsync(Messages.CephOsdBatch_HoldAlready);
            return null;
        }

        held.Owned = true;
        return await WriteAsync(datacenter, user, AuditActions.CephFlag, datacenter.Name, $"{Norebalance} = 1",
            w => w.PutAsync($"cluster/ceph/flags/{Norebalance}", [new("value", "1")], token));
    });

    private JobStep ReleaseStep(DatacenterRecord datacenter, AppUser user, BatchHold held) => new(Messages.CephOsdBatch_Step_Release, async (context, token) =>
    {
        if (!held.Owned)
        {
            await context.ReportAsync(Messages.CephOsdBatch_HoldAlready);
            return null;
        }

        return await WriteAsync(datacenter, user, AuditActions.CephFlag, datacenter.Name, $"{Norebalance} = 0",
            w => w.PutAsync($"cluster/ceph/flags/{Norebalance}", [new("value", "0")], token));
    });

    /// <summary>
    ///     Wait for the new OSD of a disk: carried by the disk (disks/list read again) and up and in in Ceph read again, at the check
    ///     interval, at most for the "ceph.osd.retour" delay; beyond it the step fails (and what follows stops).
    /// </summary>
    private async Task WaitCreatedAsync(DatacenterRecord datacenter, string node, string device, CancellationToken ct)
    {
        var deadline = time.GetUtcNow() + TimeSpan.FromSeconds(settings.GetInteger(CephSettings.OsdBackSeconds));
        var poll = settings.PollInterval();
        string? last = null;
        while (true)
        {
            // A reading in error (pvedaemon busy just after creation) counts as "not yet": read again until the timeout.
            try
            {
                var disks = await clients.CreateReader(datacenter).GetAsync<List<PveDisk>>($"nodes/{node}/disks/list", ct: ct);
                var on = disks.FirstOrDefault(d => d.DevPath == device) is { } disk ? CephSetupRules.OsdsOn(disk.OsdId, disk.OsdIds) : [];
                if (on.Count > 0)
                {
                    var overview = await ceph.GetOverviewAsync(datacenter.Id, true, ct);
                    if (overview.Hosts.SelectMany(h => h.Osds).Any(o => on.Contains(o.Id) && CephSetupRules.IsBack(o, true)))
                        return;
                }

                last = null;
            }
            catch (ApiException ex)
            {
                last = ex.Message;
            }

            if (time.GetUtcNow() >= deadline)
            {
                var notUp = F(Messages.CephOsdBatch_NotUp, NodePlanRules.ShortDevice(device), node);
                throw ApiException.InvalidState(last is null ? notUp : $"{notUp} {last}");
            }
            await Task.Delay(poll, time, ct);
        }
    }

    /// <summary>
    ///     CRUSH map command through the SSH key (arming and audit: <see cref="NodeSshService" />; audit action given: that of the action,
    ///     otherwise that of the command); on failure on the node, the step fails.
    /// </summary>
    private async Task<string?> SiteShellAsync(DatacenterRecord datacenter, AppUser user, string node, NodeSshCommand command, string? argument,
        JobStepContext context, CancellationToken ct, string? auditAction = null)
    {
        var run = await ssh.RunAsync(datacenter, node, command, user, lines => context.AppendOutputAsync(lines), ct, argument, auditAction: auditAction);
        if (run.Success)
            return null;
        throw ApiException.InvalidState(F(Messages.CephOsd_Ssh_Failed, NodeSshRules.Wire(command, argument), node, LastLine(run) ?? run.Error));
    }

    /// <summary>SSH script of the node recent enough for "crush-rule-prune".</summary>
    private async Task<bool> CanPruneAsync(DatacenterRecord datacenter, string node, CancellationToken ct) =>
        (await ssh.JoinedAsync(datacenter.Id, ct)).GetValueOrDefault(node) >= NodeSshRules.MinVersion(NodeSshCommand.CrushRulePrune);

    // ------------------------------------------------------------------ only one Ceph operation at a time

    /// <summary>Page a Ceph action starts from (origin of its job): the datacenter's Ceph page.</summary>
    /// <summary>Last non-empty line of the output of an SSH command (the reason of its failure).</summary>
    private static string? LastLine(NodeSshRun run) => run.Tail?.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault();

    private static string OriginPath(DatacenterRecord datacenter) => $"/datacenters/{Uri.EscapeDataString(datacenter.Id)}/ceph";

    /// <summary>Operation touching Ceph in progress on the datacenter (action on an OSD, Configure Ceph, maintenance of a node).</summary>
    private JobDto? Running(string datacenterId) => CephSetupRules.RunningCephJob(jobs.GetRecent(), datacenterId);

    private void EnsureIdle(string datacenterId)
    {
        if (Running(datacenterId) is { } running)
            throw ApiException.Conflict(F(Messages.Ceph_Busy, running.Title), JobRules.PagePath(running.Id));
    }

    private async Task<JobDto> LaunchAsync(string datacenterId, Func<Task<JobDto>> start, CancellationToken ct)
    {
        await LaunchGate.WaitAsync(ct);
        try
        {
            EnsureIdle(datacenterId);
            return await start();
        }
        finally
        {
            LaunchGate.Release();
        }
    }

    // ------------------------------------------------------------------ plan

    private async Task<CephSetupPlanDto> PlanAsync(DatacenterRecord datacenter, CancellationToken ct)
    {
        var reader = clients.CreateReader(datacenter);
        var nodes = (await inventory.GetNodesAsync(datacenter, ct)).OrderBy(n => n.Name, StringComparer.Ordinal).ToList();
        var read = await Task.WhenAll(nodes.Select(n => ReadNodeAsync(reader, n, ct)));
        var initialized = CephSetupRules.IsInitialized(read.Select(n => n.Node.State));

        // Roles in place: read from the Ceph view when Ceph answers (monitors, managers, OSDs per host, pools).
        var monitors = new HashSet<string>(StringComparer.Ordinal);
        var managers = new HashSet<string>(StringComparer.Ordinal);
        var osds = new Dictionary<string, int>(StringComparer.Ordinal);
        // OSDs of the cluster: empty if it is not initialized (any disk marked osd.N is then orphaned), null if unreadable.
        IReadOnlySet<int>? clusterOsds = initialized ? null : new HashSet<int>();
        var hasDataPool = false;
        if (read.Any(n => n.Node.State == CephNodeState.Ready) && await ceph.GetOverviewAsync(datacenter.Id, true, ct) is { Available: true } overview)
        {
            monitors.UnionWith(overview.Monitors.Select(m => m.Name));
            managers.UnionWith(overview.Managers.Standbys);
            if (overview.Managers.Active is { } active)
                managers.Add(active);
            foreach (var host in overview.Hosts)
                osds[host.Name] = host.Osds.Count;
            clusterOsds = CephOrphanRules.ClusterOsds(true, null, overview.Osds.Total, overview.Hosts.SelectMany(h => h.Osds).Select(o => o.Id));
            hasDataPool = overview.Pools.Any(p => !p.System);
        }

        // A disk seen on several nodes (same serial no. or WWN: shared LUN) is never offered.
        var shared = CephSetupRules.SharedDiskIds(read.SelectMany(r => (r.Disks ?? []).Select(d => (r.Node.Name, d.Serial, d.Wwn))));
        var running = Running(datacenter.Id);
        var bySsh = await OsdBySshAsync(datacenter, ct);
        // Orphan OSDs: wipeable ("to wipe, then OSD") if the disk's LVM group is safe; groups read only where there are some.
        var orphans = await Task.WhenAll(read.Select(async r =>
        {
            var found = (r.Disks ?? [])
                .Select(d => (Disk: d, Orphan: CephSetupRules.OrphanOsd(d.OsdId, d.OsdIds, clusterOsds)))
                .Where(d => d.Orphan is not null && !string.IsNullOrEmpty(d.Disk.DevPath))
                .OrderBy(d => d.Disk.DevPath, StringComparer.Ordinal)
                .ToList();
            IReadOnlyList<LvmGroup>? groups = found.Count == 0 ? [] : await ReadGroupsAsync(reader, r.Node.Name, ct);
            return found.Select(d =>
            {
                var check = CephOrphanRules.Check(d.Disk.DevPath, CephSetupRules.OsdsOn(d.Disk.OsdId, d.Disk.OsdIds), clusterOsds, groups);
                return new CephOrphanDiskDto { DevPath = d.Disk.DevPath, OsdId = d.Orphan!.Value, VolumeGroup = check.Group, Reasons = check.Reasons };
            }).ToList();
        }));
        var plan = new CephSetupPlanDto
        {
            Datacenter = datacenter.ToRef(),
            Initialized = initialized,
            Repository = settings.GetText(CephSettings.Repository).Trim(),
            HasDataPool = hasDataPool,
            PoolName = settings.GetText(CephSettings.PoolName).Trim(),
            RunningJobId = running?.Id,
            RunningJobTitle = running?.Title,
            RunningIsSetup = running?.Tool == ToolIds.CephSetup,
            Nodes = read.Select((r, i) => r.Node with
            {
                Monitor = monitors.Contains(r.Node.Name), Manager = managers.Contains(r.Node.Name), Osds = osds.GetValueOrDefault(r.Node.Name),
                FreeDisks = (r.Disks ?? [])
                    .Where(d => CephSetupRules.IsFreeDisk(d.Used, d.OsdId) && d.OsdIds is null && !string.IsNullOrEmpty(d.DevPath)
                                && !CephSetupRules.IsShared(d.Serial, d.Wwn, shared))
                    .OrderBy(d => d.DevPath, StringComparer.Ordinal)
                    .Select(d => new CephFreeDiskDto { DevPath = d.DevPath, Size = d.Size, Type = d.Type, Model = d.Model, Serial = d.Serial })
                    .ToList(),
                OrphanDisks = orphans[i],
                OsdBySsh = bySsh(r.Node.Name)
            }).ToList()
        };
        return CephSetupRules.WithProposals(plan, (int)settings.GetInteger(CephSettings.Monitors));
    }

    /// <summary>State of Ceph on the node (its status) and its disks; an offline node is not queried.</summary>
    private static async Task<(CephSetupNodeDto Node, List<PveDisk>? Disks)> ReadNodeAsync(ProxmoxClient reader, NodeSummary node, CancellationToken ct)
    {
        if (!node.Online)
            return (new CephSetupNodeDto { Name = node.Name, State = CephNodeState.Offline }, null);
        var statusError = await CephReader.StatusErrorAsync(reader, node.Name, ct);
        var state = CephSetupRules.StateOf(statusError);
        var usable = state is not (CephNodeState.Offline or CephNodeState.Unknown);
        try
        {
            var disks = await reader.GetAsync<List<PveDisk>>($"nodes/{node.Name}/disks/list", ct: ct);
            return (new CephSetupNodeDto { Name = node.Name, State = state, Error = usable ? null : statusError }, usable ? disks : null);
        }
        catch (ApiException ex)
        {
            return (new CephSetupNodeDto { Name = node.Name, State = state, Error = usable ? ex.Message : statusError }, null);
        }
    }

    private Task<CephNodeState> NodeStateAsync(DatacenterRecord datacenter, string node, CancellationToken ct) =>
        CephReader.NodeStateAsync(clients.CreateReader(datacenter), node, ct);

    // ------------------------------------------------------------------ steps of "Configure Ceph"

    private JobStep Step(DatacenterRecord datacenter, AppUser user, CephSetupAction action, string? network, (int Size, int MinSize) poolSize,
        IReadOnlyDictionary<(string Node, string Device), DiskIdentity> chosen)
    {
        var node = action.Node;
        switch (action.Kind)
        {
            case CephSetupActionKind.Install:
                return new JobStep(F(Messages.CephSetup_Step_Install, node), (context, token) => installer.InstallAsync(datacenter, node, user, context, token));
            case CephSetupActionKind.Init:
            {
                var shown = network ?? Messages.CephSetup_NodesNetwork;
                return new JobStep(F(Messages.CephSetup_Step_Init, shown), async (context, token) =>
                {
                    // Initialized in the meantime (another person, another tool): nothing to redo, ceph.conf is shared by the cluster.
                    if (await NodeStateAsync(datacenter, node, token) is CephNodeState.Initialized or CephNodeState.Ready)
                    {
                        await context.ReportAsync(Messages.CephSetup_AlreadyInitialized);
                        return null;
                    }

                    KeyValuePair<string, string?>[] form = network is null ? [] : [new("network", network)];
                    return await WriteAsync(datacenter, user, AuditActions.CephSetup, node, F(Messages.CephSetup_Audit_Init, shown),
                        writer => writer.PostAsync($"nodes/{node}/ceph/init", form, token));
                });
            }
            case CephSetupActionKind.Monitor:
                return new JobStep(F(Messages.CephSetup_Step_Monitor, node), async (context, token) =>
                {
                    // What exists first: a monitor already in the monmap is not recreated (Proxmox would refuse). Its leftovers were seen before the launch.
                    if (await HasMonitorAsync(datacenter, node, token))
                    {
                        await context.ReportAsync(F(Messages.CephSetup_MonitorInPlace, node));
                        return null;
                    }

                    return await WriteAsync(datacenter, user, AuditActions.CephSetup, node, Messages.CephSetup_Audit_Monitor,
                        writer => writer.PostAsync($"nodes/{node}/ceph/mon/{Uri.EscapeDataString(node)}", null, token));
                });
            case CephSetupActionKind.Manager:
                return new JobStep(F(Messages.CephSetup_Step_Manager, node), async (context, token) =>
                {
                    // The first monitor also creates a manager on its node (Proxmox): read again here, never recreated (Proxmox would refuse).
                    if (await HasManagerAsync(datacenter, node, token))
                    {
                        await context.ReportAsync(F(Messages.CephSetup_ManagerInPlace, node));
                        return null;
                    }

                    try
                    {
                        return await WriteAsync(datacenter, user, AuditActions.CephSetup, node, Messages.CephSetup_Audit_Manager,
                            writer => writer.PostAsync($"nodes/{node}/ceph/mgr/{Uri.EscapeDataString(node)}", null, token));
                    }
                    catch (ApiException ex)
                    {
                        // "ceph manager directory … already exists": if it is running, the step is done; otherwise the error says what to do (restart it).
                        if (CephPveErrors.Classify(ex.Message)?.Error != CephKnownError.ManagerDirExists || !await ManagerRunsAsync(datacenter, node, token))
                            throw;
                        await context.ReportAsync(F(Messages.CephSetup_ManagerRunning, node));
                        return null;
                    }
                });
            case CephSetupActionKind.Pool:
            {
                // Copies according to the hosts that carry OSDs (3 at most): no permanent warning on a small cluster.
                var pool = action.Device!;
                var (size, minSize) = (poolSize.Size.ToString(CultureInfo.InvariantCulture), poolSize.MinSize.ToString(CultureInfo.InvariantCulture));
                return new JobStep(F(Messages.CephSetup_Step_Pool, pool), async (context, token) =>
                {
                    // What exists first: a pool of this name (created in the meantime) is not recreated.
                    if (await HasPoolAsync(datacenter, pool, token))
                    {
                        await context.ReportAsync(F(Messages.CephSetup_PoolInPlace, pool));
                        return null;
                    }

                    return await WriteAsync(datacenter, user, AuditActions.CephSetup, node, $"{F(Messages.CephSetup_Audit_Pool, pool)} (size {size}, min_size {minSize})",
                        writer => writer.PostAsync($"nodes/{node}/ceph/pool",
                            [new("name", pool), new("size", size), new("min_size", minSize), new("add_storages", "1")], token));
                });
            }
            default:
            {
                // Disk of an orphan OSD: its LVM group deleted first (checked again), then the OSD created (SSH key or manual step).
                var device = action.Device!;
                var wipe = action.Wipe;
                return new JobStep(F(wipe ? Messages.CephSetup_Step_OsdWipe : Messages.CephSetup_Step_Osd, node, device), async (context, token) =>
                {
                    await EnsureSameDisksAsync(datacenter, node, new Dictionary<string, DiskIdentity?> { [device] = chosen.GetValueOrDefault((node, device)) }, token);
                    if (wipe)
                        await WipeOrphanNowAsync(datacenter, user, AuditActions.CephSetup, node, device, true, context, token);
                    return await OsdShellAsync(datacenter, user, node, NodeSshCommand.OsdCreate, device, canSkip: true, context, token);
                });
            }
        }
    }

    /// <summary>Monitor already in the monmap for this node, according to Ceph read again; unreadable: no.</summary>
    private async Task<bool> HasMonitorAsync(DatacenterRecord datacenter, string node, CancellationToken ct)
    {
        try
        {
            return (await ceph.GetOverviewAsync(datacenter.Id, true, ct)).Monitors.Any(m => m.Name == node);
        }
        catch (ApiException)
        {
            return false;
        }
    }

    /// <summary>Data pool of this name already there, according to Ceph read again; unreadable: no.</summary>
    private async Task<bool> HasPoolAsync(DatacenterRecord datacenter, string pool, CancellationToken ct)
    {
        try
        {
            return (await ceph.GetOverviewAsync(datacenter.Id, true, ct)).Pools.Any(p => p.Name == pool);
        }
        catch (ApiException)
        {
            return false;
        }
    }

    /// <summary>The manager service runs on the node ("ceph-layout", SSH key ready) even if Ceph has not registered it yet; otherwise no.</summary>
    private async Task<bool> ManagerRunsAsync(DatacenterRecord datacenter, string node, CancellationToken ct) =>
        (await RescueBySshAsync(datacenter, ct))(node) && (await ReadLayoutAsync(datacenter, node, ct)) is { Read: true } layout && layout.Active.Contains($"mgr.{node}");

    /// <summary>Manager already in place on the node (active or standby), according to Ceph read again; unreadable: no.</summary>
    private async Task<bool> HasManagerAsync(DatacenterRecord datacenter, string node, CancellationToken ct)
    {
        try
        {
            var managers = (await ceph.GetOverviewAsync(datacenter.Id, true, ct)).Managers;
            return managers.Active == node || managers.Standbys.Contains(node, StringComparer.Ordinal);
        }
        catch (ApiException)
        {
            return false;
        }
    }

    /// <summary>Write by the armed client (arming veto), audited on success as on failure; returns the UPID of the launched task.</summary>
    private async Task<string?> WriteAsync(DatacenterRecord datacenter, AppUser user, string action, string node, string details,
        Func<ProxmoxClient, Task<string?>> write)
    {
        var stopwatch = Stopwatch.StartNew();
        var context = new AuditContext { EntityName = node, Datacenter = datacenter, Details = details };
        try
        {
            var upid = await write(clients.CreateWriter(datacenter, user));
            await audit.LogAsync(user, action, AuditEntityTypes.Node, node, context with { Duration = stopwatch.Elapsed, Upid = upid });
            // Task tracked (tasks banner): the job waits for it to end.
            if (upid is not null)
                await tracker.TrackAsync(datacenter, upid, $"{node} : {details}", user);
            return upid;
        }
        catch (ApiException ex)
        {
            await audit.LogAsync(user, action, AuditEntityTypes.Node, node, context.Failed(ex.Message));
            // Known Proxmox error for Ceph: its cause and solution follow the message (CephPveErrors).
            if (action == AuditActions.CephSetup && CephPveErrors.Classify(ex.Message) is not null)
                throw ApiException.InvalidState(CephPveErrors.Explain(ex.Message));
            throw;
        }
    }
}
