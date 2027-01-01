using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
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

/// <summary>
///     "Free host RAM" (Tools › VMs in bulk): read-only analysis (without arming), then a job with one step per VM
///     (cache dropped, balloon inflated then given back), followed VM by VM.
/// </summary>
public interface IRamReclaimService
{
    /// <summary>Analysis of the datacenter (or of a single node): RAM counted by Proxmox, used in the VMs, reclaimable; nothing is
    /// written.</summary>
    /// <remarks><paramref name="fresh" /> false: the last kept analysis served at once (read again in the background past the set delay); true: the
    /// up-to-date analysis.</remarks>
    Task<RamReclaimAnalysisDto> AnalyseAsync(string datacenterId, string? node, bool fresh, CancellationToken ct);

    /// <summary>Reclaimable amount of a node for its RAM tile, and "Free" above the set threshold.</summary>
    Task<RamReclaimNodeSummaryDto> NodeSummaryAsync(string datacenterId, string node, CancellationToken ct);

    /// <summary>Launches the job: each VM read again at its step, a few at a time per node, balloon always given back.</summary>
    Task<JobDto> ApplyAsync(string datacenterId, RamReclaimRequest request, AppUser user, CancellationToken ct);

    /// <summary>Tracking of a launch: VM by VM, then nodes before and after once the job is finished.</summary>
    Task<RamReclaimProgressDto> ProgressAsync(string datacenterId, string jobId, CancellationToken ct);
}

/// <summary>Tracking of launches in memory (the job keeps its steps; this keeps the figures per VM), the oldest forgotten.</summary>
internal sealed class RamReclaimProgressStore
{
    private const int MaxJobs = 50;

    private readonly ConcurrentDictionary<string, Entry> _Jobs = new(StringComparer.Ordinal);

    internal sealed class Entry
    {
        public string? DatacenterId { get; set; }
        public DateTimeOffset Created { get; } = DateTimeOffset.UtcNow;
        public ConcurrentDictionary<int, RamReclaimVmProgressDto> Guests { get; } = new();
        public IReadOnlyDictionary<string, double> Before { get; set; } = new Dictionary<string, double>();
        public IReadOnlyList<RamReclaimNodeResultDto>? Nodes { get; set; }
        public DateTimeOffset? FinishedAt { get; set; }
    }

    public void Seed(string jobId, string datacenterId, IEnumerable<RamReclaimVmProgressDto> planned, IReadOnlyDictionary<string, double> before)
    {
        var entry = _Jobs.GetOrAdd(jobId, _ => new Entry());
        entry.DatacenterId = datacenterId;
        entry.Before = before;
        foreach (var vm in planned)
            entry.Guests.TryAdd(vm.VmId, vm);
        foreach (var old in _Jobs.OrderByDescending(j => j.Value.Created).Skip(MaxJobs).Select(j => j.Key).ToList())
            _Jobs.TryRemove(old, out _);
    }

    public void Set(string jobId, RamReclaimVmProgressDto vm) => _Jobs.GetOrAdd(jobId, _ => new Entry()).Guests[vm.VmId] = vm;

    public Entry? Get(string jobId) => _Jobs.GetValueOrDefault(jobId);
}

internal sealed class RamReclaimService(
    IInventoryService inventory,
    IGuestOperationsService guests,
    IGuestCommandService commands,
    IGuestCommandShell shell,
    IProxmoxClientFactory clients,
    IJobRunner jobs,
    ISettingsService settings,
    IAuditService audit,
    RamReclaimProgressStore store,
    IRamReclaimInflationStore inflations,
    ILogger<RamReclaimService> logger) : IRamReclaimService
{
    // Facts of a VM kept for the analysis ("outils.ram.faits-gardes"); the launch always reads
    // again, and the processed VM is forgotten at the end of its step. Key: datacenter, number, node, state and lock (a migration or a start reads again).
    private readonly AsyncTtlCache<RamReclaimFacts> _Facts = new(TimeProvider.System);
    // Reclaimable amount of a node for its tile (≈ 3 reads per VM): kept per (datacenter, node) for the set delay. Slow read (several
    // seconds each time the delay passes): the last read served at once, read again in the background past the delay; only the first opening waits.
    private readonly Prefetch.ViewSnapshot<RamReclaimNodeSummaryDto> _Summaries = new(TimeProvider.System);
    // Analysis of the dialog per (datacenter, node or "" for all): same principle; forgotten as soon as a launch touches the datacenter.
    private readonly Prefetch.ViewSnapshot<RamReclaimAnalysisDto> _Analyses = new(TimeProvider.System);

    // Reread of the balloon during the wait (the wait timeout itself is a setting).
    private static readonly TimeSpan _Poll = TimeSpan.FromSeconds(2);

    public async Task<RamReclaimAnalysisDto> AnalyseAsync(string datacenterId, string? node, bool fresh, CancellationToken ct)
    {
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var keep = TimeSpan.FromSeconds(Math.Max(0, settings.GetInteger(RamReclaimSettings.FactsKeepSeconds)));
        if (keep <= TimeSpan.Zero)
            return await ReadAnalysisAsync(datacenter, node, ct);
        // The last analysis served at once, read again in the background past the delay; the dialog asks again for the
        // fresh one and only launches with it (the launch reads each VM again anyway).
        var view = node ?? "";
        if (fresh)
            return await _Analyses.LatestAsync(datacenter.Id, view, token => ReadAnalysisAsync(datacenter, node, token), ct);
        _Analyses.Prune(DateTimeOffset.UtcNow - TimeSpan.FromHours(1));
        var old = _Analyses.ReadAt(datacenter.Id, view) is { } at && DateTimeOffset.UtcNow - at >= keep;
        var analysis = await _Analyses.GetAsync(datacenter.Id, view, token => ReadAnalysisAsync(datacenter, node, token), keep, false, ct);
        return old ? analysis with { Refreshing = true } : analysis;
    }

    private async Task<RamReclaimAnalysisDto> ReadAnalysisAsync(DatacenterRecord datacenter, string? node, CancellationToken ct)
    {
        var (vms, nodes, cacheDrop) = await AnalyseVmsAsync(datacenter, node, null, ct);
        return new RamReclaimAnalysisDto(RamReclaimRules.Nodes(nodes, vms), vms, (int)settings.GetInteger(RamReclaimSettings.Parallelism),
            (int)settings.GetInteger(RamReclaimSettings.MarginPercent), (int)settings.GetInteger(RamReclaimSettings.VmThresholdGb), cacheDrop);
    }

    public async Task<RamReclaimNodeSummaryDto> NodeSummaryAsync(string datacenterId, string node, CancellationToken ct)
    {
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var seconds = settings.GetInteger(RamReclaimSettings.NodeSummaryCacheSeconds);
        if (seconds <= 0)
            return await ReadNodeSummaryAsync(datacenter, node, ct);
        _Summaries.Prune(DateTimeOffset.UtcNow - TimeSpan.FromHours(1));
        return await _Summaries.GetAsync(datacenter.Id, node, token => ReadNodeSummaryAsync(datacenter, node, token), TimeSpan.FromSeconds(seconds), false, ct);
    }

    private async Task<RamReclaimNodeSummaryDto> ReadNodeSummaryAsync(DatacenterRecord datacenter, string node, CancellationToken ct)
    {
        var (vms, _, _) = await AnalyseVmsAsync(datacenter, node, null, ct);
        var recoverable = vms.Sum(v => v.RecoverableBytes);
        return new RamReclaimNodeSummaryDto(node, recoverable, RamReclaimRules.ShowNodeButton(recoverable, settings.GetInteger(RamReclaimSettings.NodeThresholdGb)));
    }

    public async Task<JobDto> ApplyAsync(string datacenterId, RamReclaimRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.VmIds.Count == 0)
            throw ApiException.Validation(Messages.RamReclaim_NoVm);
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        // VMs ticked on the analysis of another datacenter (screen left on the old one): their numbers designate other VMs here.
        if (request.DatacenterId is { } analysed && !string.Equals(analysed, datacenter.Id, StringComparison.Ordinal))
            throw ApiException.Validation(Messages.RamReclaim_OtherDatacenter);
        var (vms, nodes, _) = await AnalyseVmsAsync(datacenter, null, request.VmIds.ToHashSet(), ct);
        var launched = RamReclaimRules.Order(vms.Where(v => v.Skip is null && v.RecoverableBytes > 0)).ToList();
        if (launched.Count == 0)
            throw ApiException.Validation(RamReclaimRun.NothingToApplyText(vms));

        // Identity gate: each VM of the analysis confirmed at launch, checked again when its slot frees up (another machine under the number: refusal).
        var identity = await guests.ConfirmShownAsync([.. launched.Select(v => new GuestTarget { DatacenterId = datacenter.Id, VmId = v.VmId, Name = v.Name })], ct);
        var perNode = Math.Max(1, (int)settings.GetInteger(RamReclaimSettings.Parallelism));
        var gates = launched.Select(v => v.Node).Distinct(StringComparer.Ordinal).ToDictionary(n => n, _ => new SemaphoreSlim(perNode, perNode), StringComparer.Ordinal);
        var options = new RamReclaimRunOptions((int)settings.GetInteger(RamReclaimSettings.CacheLevel),
            new RamReclaimMargins((int)settings.GetInteger(RamReclaimSettings.MarginPercent), settings.GetInteger(RamReclaimSettings.MarginMinMb)),
            TimeSpan.FromSeconds(settings.GetInteger(RamReclaimSettings.WaitSeconds)), _Poll, (int)settings.GetInteger(RamReclaimSettings.DonePercent),
            (int)settings.GetInteger(RamReclaimSettings.AgentTries), TimeSpan.FromSeconds(settings.GetInteger(RamReclaimSettings.AgentPauseSeconds)));
        var steps = launched.Select(v => new JobStep(StepLabel(v), (context, token) => StepAsync(datacenter, v, options, gates[v.Node], identity, user, context))
            { Guest = new GuestTarget { DatacenterId = datacenter.Id, VmId = v.VmId } }).ToList();
        var title = F(Messages.RamReclaim_Title, launched.Count);
        var origin = $"/tools?dc={Uri.EscapeDataString(datacenter.Id)}&tool={Uri.EscapeDataString(ToolIds.RamReclaim)}";
        var job = await jobs.StartAsync(ToolIds.RamReclaim, title, datacenter, user, steps, perNode * gates.Count, origin);
        // Reclaimable amount of the touched nodes read again in the background (our own snapshot, not the inventory's).
        foreach (var touched in gates.Keys)
            _Summaries.Refresh(datacenter.Id, touched);
        _Analyses.Forget(datacenter.Id);
        var before = nodes.Where(n => gates.ContainsKey(n.Name) && n.MemTotal > 0).ToDictionary(n => n.Name, n => n.MemUsed / (double)n.MemTotal, StringComparer.Ordinal);
        store.Seed(job.Id, datacenter.Id, launched.Select(v => new RamReclaimVmProgressDto(v.VmId, v.Name, v.Node, v.Windows, v.Method, RamReclaimPhase.Waiting,
            v.RecoverableBytes, 0, RamReclaimOutcome.Pending, null)), before);
        return job;
    }

    public async Task<RamReclaimProgressDto> ProgressAsync(string datacenterId, string jobId, CancellationToken ct)
    {
        if (store.Get(jobId) is not { } entry || entry.DatacenterId != datacenterId)
            throw ApiException.NotFound(Messages.RamReclaim_UnknownRun);
        var guestsNow = entry.Guests.Values.OrderBy(v => v.Node, StringComparer.OrdinalIgnoreCase).ThenByDescending(v => v.PlannedBytes).ToList();
        IReadOnlyList<RamReclaimNodeResultDto>? measured = null;
        if (entry.Nodes is null && jobs.Get(jobId) is { IsFinished: true })
        {
            // The node updates its RAM after the balloon is given back: read again on each tracking call until it moves or the set delay passes.
            entry.FinishedAt ??= DateTimeOffset.UtcNow;
            var timeout = TimeSpan.FromSeconds(settings.GetInteger(RamReclaimSettings.NodeMeasureSeconds));
            measured = await NodesAfterAsync(datacenterId, entry, guestsNow, DateTimeOffset.UtcNow - entry.FinishedAt.Value, timeout, ct);
            if (measured.All(n => !n.Measuring))
                entry.Nodes = measured;
        }

        var nodes = entry.Nodes ?? measured ?? entry.Before.Select(b => new RamReclaimNodeResultDto(b.Key, b.Value, null,
            guestsNow.Where(v => v.Node == b.Key).Sum(v => v.RecoveredBytes))).OrderBy(n => n.Node, StringComparer.OrdinalIgnoreCase).ToList();
        return new RamReclaimProgressDto(jobId, guestsNow, nodes);
    }

    /// <summary>VMs whose RAM is being freed, all jobs together.</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<(string DatacenterId, int VmId), byte> _Running = new();

    /// <summary>One step: the node slot awaited, the VM processed (<see cref="RamReclaimRun" />), audited, summary in the step.</summary>
    private async Task<string?> StepAsync(DatacenterRecord datacenter, RamReclaimVmDto plan, RamReclaimRunOptions options, SemaphoreSlim gate, IGuestGate identity,
        AppUser user, JobStepContext context)
    {
        // Two runs on the same VM: the second would give the balloon back in the middle of the first.
        if (!_Running.TryAdd((datacenter.Id, plan.VmId), 0))
        {
            store.Set(context.JobId, new RamReclaimVmProgressDto(plan.VmId, plan.Name, plan.Node, plan.Windows, plan.Method, RamReclaimPhase.Finished,
                plan.RecoverableBytes, 0, RamReclaimOutcome.Failed, Messages.Tool_GuestBusy));
            throw ApiException.Conflict(Messages.Tool_GuestBusy);
        }

        await gate.WaitAsync(CancellationToken.None);
        RamReclaimVmProgressDto result;
        try
        {
            await identity.PassAsync(new GuestTarget { DatacenterId = datacenter.Id, VmId = plan.VmId, Name = plan.Name }, CancellationToken.None);
            _Facts.InvalidateWhere(key => RamReclaimRules.FactsKeyOf(key, datacenter.Id, plan.VmId));
            var guest = new Guest(this, inventory, commands, guests, datacenter, plan, user, context.JobId);
            result = await RamReclaimRun.RunAsync(guest, plan, options, async p =>
            {
                store.Set(context.JobId, p);
                await context.ReportAsync(PhaseText(p));
            }, context.Interrupted);
        }
        finally
        {
            // Balloon and cache changed by the step: the next analysis reads this VM again.
            _Facts.InvalidateWhere(key => RamReclaimRules.FactsKeyOf(key, datacenter.Id, plan.VmId));
            _Analyses.Forget(datacenter.Id);
            gate.Release();
            _Running.TryRemove((datacenter.Id, plan.VmId), out _);
        }

        var detail = AuditDetail.Of(nameof(Messages.RamReclaim_Audit), RamReclaimRun.Gb(result.RecoveredBytes), RamReclaimRun.Gb(result.PlannedBytes),
            result.Method == RamReclaimMethod.CacheThenBalloon ? Messages.RamReclaim_Method_Cache : Messages.RamReclaim_Method_Balloon);
        await audit.LogAsync(user, AuditActions.RamReclaim, AuditEntityTypes.FromGuest(GuestType.Qemu), plan.VmId.ToString(CultureInfo.InvariantCulture),
            new AuditContext
            {
                EntityName = plan.Name, Datacenter = datacenter, Success = result.Outcome != RamReclaimOutcome.Failed,
                Detail = result.Outcome == RamReclaimOutcome.Failed ? AuditDetail.Failure(detail, result.Reason) : detail
            });
        if (result.Outcome == RamReclaimOutcome.Failed)
            throw ApiException.InvalidState(result.Reason ?? Messages.RamReclaim_Failed);
        if (result.Outcome == RamReclaimOutcome.Partial)
            context.Warn(PhaseText(result));
        await context.ReportAsync(PhaseText(result));
        return null;
    }

    private static string StepLabel(RamReclaimVmDto v) => string.Create(CultureInfo.InvariantCulture, $"{v.Name} ({v.VmId}) · {v.Node}");

    private static string PhaseText(RamReclaimVmProgressDto p) => p.Phase switch
    {
        RamReclaimPhase.Cache => Messages.RamReclaim_Phase_Cache,
        RamReclaimPhase.Inflate => Messages.RamReclaim_Phase_Inflate,
        RamReclaimPhase.Restore => Messages.RamReclaim_Phase_Restore,
        RamReclaimPhase.Finished when p.Outcome == RamReclaimOutcome.Partial =>
            F(Messages.RamReclaim_Partial, RamReclaimRun.Gb(p.RecoveredBytes), RamReclaimRun.Gb(p.PlannedBytes)),
        RamReclaimPhase.Finished when p.Outcome == RamReclaimOutcome.Failed => p.Reason ?? Messages.RamReclaim_Failed,
        RamReclaimPhase.Finished when p.PlannedBytes == 0 => p.Reason ?? Messages.RamReclaim_NothingLeft,
        RamReclaimPhase.Finished =>
            F(Messages.RamReclaim_Done, RamReclaimRun.Gb(p.RecoveredBytes), RamReclaimRun.Gb(p.PlannedBytes)),
        _ => Messages.RamReclaim_Phase_Waiting
    };

    /// <summary>QEMU VMs analyzed (all, of one node, or those requested), inventory nodes, and whether the cache can be dropped (SSH key ready).</summary>
    private async Task<(List<RamReclaimVmDto> Vms, IReadOnlyList<NodeSummary> Nodes, bool CacheDrop)> AnalyseVmsAsync(DatacenterRecord datacenter, string? node,
        IReadOnlySet<int>? wanted, CancellationToken ct)
    {
        var all = await inventory.GetGuestsAsync(datacenter, ct);
        var nodes = await inventory.GetNodesAsync(datacenter, ct);
        var chosen = all.Where(g => g.Type == GuestType.Qemu && (node is null || g.Node == node) && (wanted is null || wanted.Contains(g.VmId))).ToList();
        // Cache dropping through the node's SSH key (qm guest exec): node by node, one VM is enough to know.
        // The nodes read together (reads only, one per node), no longer one after the other.
        // These checks start during the reading of the VMs, no longer before it (first opening 3.7 s).
        var checking = Task.WhenAll(chosen.GroupBy(g => g.Node, StringComparer.Ordinal).Select(g => g.First())
            .Select(async first => (first.Node, Ready: await shell.ProblemAsync(new GuestContext(datacenter, first), ct) is null)));
        var margins = new RamReclaimMargins((int)settings.GetInteger(RamReclaimSettings.MarginPercent), settings.GetInteger(RamReclaimSettings.MarginMinMb));
        var read = new RamReclaimFacts?[chosen.Count];
        ApiException? firstFailure = null;
        var keep = wanted is null ? TimeSpan.FromSeconds(Math.Max(0, settings.GetInteger(RamReclaimSettings.FactsKeepSeconds))) : TimeSpan.Zero;
        await Parallel.ForEachAsync(Enumerable.Range(0, chosen.Count), new ParallelOptions { MaxDegreeOfParallelism = (int)Math.Clamp(settings.GetInteger(RamReclaimSettings.ReadParallelism), 1, 32), CancellationToken = ct },
            async (i, token) =>
            {
                var g = chosen[i];
                try
                {
                    read[i] = keep > TimeSpan.Zero
                        ? await _Facts.GetOrAddAsync(RamReclaimRules.FactsKey(datacenter.Id, g.VmId, g.Node, g.Status, g.Lock), keep,
                            reading => ReadFactsAsync(datacenter, g, reading), token)
                        : await ReadFactsAsync(datacenter, g, token);
                }
                catch (ApiException ex)
                {
                    // VM of a powered-off node or deleted since the list: left aside, never the whole analysis in error.
                    logger.LogDebug("RAM de la VM {VmId} illisible : {Message}", g.VmId, ex.Message);
                    Interlocked.CompareExchange(ref firstFailure, ex, null);
                }
            });
        // No VM readable (Proxmox down or slow): the error, never an empty analysis kept as "no VM to free".
        if (chosen.Count > 0 && read.All(f => f is null) && firstFailure is not null)
            throw firstFailure;
        var cacheByNode = (await checking).ToDictionary(c => c.Node, c => c.Ready, StringComparer.Ordinal);
        var result = read.OfType<RamReclaimFacts>().Select(f => RamReclaimRules.Analyse(f, margins, cacheByNode.GetValueOrDefault(f.Node)));
        return (result.OfType<RamReclaimVmDto>().OrderByDescending(v => v.RecoverableBytes).ThenBy(v => v.Name, StringComparer.OrdinalIgnoreCase).ToList(), nodes,
            cacheByNode.Count > 0 && cacheByNode.Values.Any(v => v));
    }

    /// <summary>Facts of a VM: config (memory, balloon, agent, ostype, tags, lock), status/current (memhost, balloon, ballooninfo), agent that answers.</summary>
    private async Task<RamReclaimFacts> ReadFactsAsync(DatacenterRecord datacenter, GuestSummary g, CancellationToken ct)
    {
        var context = new GuestContext(datacenter, g);
        var reader = clients.CreateReader(datacenter);
        var raw = PveJson.TextMap(await reader.GetAsync<JsonElement>($"{context.Path}/config", new Dictionary<string, string?> { ["current"] = "1" }, ct));
        var memory = long.TryParse(raw.GetValueOrDefault("memory"), NumberStyles.None, CultureInfo.InvariantCulture, out var m) ? m : 512;
        var tags = (raw.GetValueOrDefault("tags") ?? "").Split([';', ',', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var agentEnabled = RamReclaimRules.AgentEnabled(raw.GetValueOrDefault("agent"));
        string status = g.Status;
        long? host = null, actual = null, total = null, free = null;
        var answers = false;
        var stale = true;
        if (g.IsRunning)
        {
            // The agent (which may wait for its timeout) is queried during the state read, no longer after it.
            var agent = agentEnabled ? AgentAnswersAsync(reader, context, ct) : Task.FromResult(false);
            var current = await reader.GetAsync<JsonElement>($"{context.Path}/status/current", ct: ct);
            status = JsonRead.Str(current, "status") ?? g.Status;
            host = JsonRead.Long(current, "memhost");
            actual = JsonRead.Long(current, "balloon");
            if (current.ValueKind == JsonValueKind.Object && current.TryGetProperty("ballooninfo", out var info) && info.ValueKind == JsonValueKind.Object)
            {
                total = JsonRead.Long(info, "total_mem");
                free = JsonRead.Long(info, "free_mem");
                actual ??= JsonRead.Long(info, "actual");
                stale = RamReclaimRules.BalloonStatsStaleAt(JsonRead.Long(info, "last_update"), DateTimeOffset.UtcNow,
                    settings.GetInteger(RamReclaimSettings.DriverSilentSeconds));
            }

            answers = await agent;
        }

        return new RamReclaimFacts(g.VmId, g.Name, g.Node, status, g.IsTemplate || raw.GetValueOrDefault("template") == "1", raw.GetValueOrDefault("lock") ?? g.Lock,
            raw.GetValueOrDefault("ostype") ?? g.OsType, tags, memory, raw.GetValueOrDefault("balloon"), agentEnabled, answers, host, actual, total, free, stale);
    }

    /// <summary>The QEMU agent answers a read (agent/get-osinfo, agent timeout from Settings): never a write.</summary>
    private async Task<bool> AgentAnswersAsync(ProxmoxClient reader, GuestContext context, CancellationToken ct)
    {
        try
        {
            await reader.GetAsync<JsonElement>($"{context.Path}/agent/get-osinfo", null, TimeSpan.FromSeconds(settings.GetInteger(OperationsSettings.AgentTimeoutSeconds)), ct);
            return true;
        }
        catch (Exception ex) when (ex is ProxmoxApiException or HttpRequestException or TaskCanceledException or ApiException)
        {
            return false;
        }
    }

    /// <summary>Nodes after the job: used RAM read again on each node (0 to 1), "measuring" while it has not moved (set delay).</summary>
    private async Task<IReadOnlyList<RamReclaimNodeResultDto>> NodesAfterAsync(string datacenterId, RamReclaimProgressStore.Entry entry,
        IReadOnlyList<RamReclaimVmProgressDto> vms, TimeSpan elapsed, TimeSpan timeout, CancellationToken ct)
    {
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var reader = clients.CreateReader(datacenter);
        var list = new List<RamReclaimNodeResultDto>();
        foreach (var (name, before) in entry.Before.OrderBy(b => b.Key, StringComparer.OrdinalIgnoreCase))
        {
            var recovered = vms.Where(v => v.Node == name).Sum(v => v.RecoveredBytes);
            double? after = null;
            try
            {
                var status = await reader.GetAsync<JsonElement>($"nodes/{Uri.EscapeDataString(name)}/status", ct: ct);
                if (status.ValueKind == JsonValueKind.Object && status.TryGetProperty("memory", out var mem)
                    && JsonRead.Long(mem, "used") is { } used && JsonRead.Long(mem, "total") is > 0 and var t)
                    after = Math.Clamp(used / (double)t, 0, 1);
            }
            catch (Exception ex) when (ex is ProxmoxApiException or HttpRequestException or TaskCanceledException or ApiException)
            {
                after = null;
            }

            list.Add(new RamReclaimNodeResultDto(name, before, after, recovered, !RamReclaimRules.NodeAfterSettled(before, after, recovered, elapsed, timeout)));
        }

        return list;
    }

    private Task NoteInflatedAsync(RamReclaimInflation inflation, CancellationToken ct) => inflations.SaveAsync(inflation, ct);

    private async Task ForgetInflatedAsync(string datacenterId, int vmId, CancellationToken ct)
    {
        try
        {
            await inflations.RemoveAsync(datacenterId, vmId, ct);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            logger.LogWarning("RAM : note du ballon rendu de la VM {VmId} non effacée : {Message}", vmId, ex.Message);
        }
    }

    /// <summary>Actions of a VM for <see cref="RamReclaimRun" />: reads from the source, fixed command through the SSH key, balloon through the audited operation.</summary>
    private sealed class Guest(RamReclaimService owner, IInventoryService inventory, IGuestCommandService commands, IGuestOperationsService guests,
        DatacenterRecord datacenter, RamReclaimVmDto plan, AppUser user, string jobId) : IRamReclaimGuest
    {
        private readonly int _VmId = plan.VmId;

        public async Task<RamReclaimFacts> ReadAsync(CancellationToken ct)
        {
            var context = await inventory.FindFreshGuestAsync(datacenter.Id, _VmId, ct);
            return await owner.ReadFactsAsync(datacenter, context.Guest, ct);
        }

        public async Task<string> RunFixedAsync(string command, CancellationToken ct)
        {
            if (!RamReclaimRules.IsFixedCommand(command))
                throw ApiException.Validation(Messages.GuestCommand_Invalid);
            var result = await commands.RunAsync(datacenter.Id, _VmId, new GuestCommandRequest { Command = command }, user, ct);
            return result.ExitCode == 0 && !result.TimedOut
                ? result.Output ?? ""
                : throw ApiException.InvalidState(F(Messages.RamReclaim_CacheFailed, result.ExitCode));
        }

        public Task BalloonAsync(long targetMb, bool restore, CancellationToken ct) => guests.RamReclaimBalloonAsync(datacenter.Id, _VmId, targetMb, restore, user, ct);

        public Task MarkInflatedAsync(long memoryMb, CancellationToken ct) =>
            owner.NoteInflatedAsync(new RamReclaimInflation(datacenter.Id, _VmId, plan.Name, memoryMb, jobId, user.Email, DateTimeOffset.UtcNow), ct);

        public Task MarkRestoredAsync(CancellationToken ct) => owner.ForgetInflatedAsync(datacenter.Id, _VmId, ct);
    }
}
