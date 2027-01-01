using System.Globalization;
using Entities.Constants;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;

namespace Wilco.Api.Services;

/// <summary>
///     Health runs: only one at a time (<see cref="HealthRunQueue{TResult}" />), last result per datacenter / PBS server
///     kept in memory and in the database (short history, <see cref="IHealthRunRepository" />), progress and end pushed by SignalR,
///     new critical items reported after an automatic run (option). Reading never calls Proxmox.
/// </summary>
internal sealed partial class HealthService
{
    private readonly Lock _StateLock = new();

    /// <summary>API startup: basis of the first deadline as long as no complete run exists.</summary>
    private readonly DateTimeOffset _ApiStartedAt = time.GetUtcNow();

    /// <summary>Last block of each datacenter / PBS server, by identifier. Never modified in place: replaced (lock-free reads).</summary>
    private Dictionary<string, HealthSectionDto> _Sections = new(StringComparer.Ordinal);

    private HealthRunDto? _LastFull;

    /// <summary>Blocks produced by the last complete run: its counters recomputed for a restricted caller.</summary>
    private IReadOnlyList<HealthSectionDto> _LastFullSections = [];

    private DateTimeOffset? _LastFinishedAt;
    private long _Revision;
    private HealthRunDto? _Current;

    /// <summary>Blocks targeted by the run in progress and those already checked: its progress counted on a restricted caller's scope.</summary>
    private IReadOnlyList<string> _CurrentTargets = [];

    private readonly HashSet<string> _CurrentDone = new(StringComparer.Ordinal);

    /// <summary>A result already existed (in the database or computed): without it, nothing is "new" to report.</summary>
    private bool _HasResult;

    private Task? _Initialized;
    private HealthRunQueue<HealthRunDto>? _Queue;

    public event Action? ResultChanged;

    private HealthRunQueue<HealthRunDto> Queue => LazyInitializer.EnsureInitialized(ref _Queue, () => new HealthRunQueue<HealthRunDto>(ExecuteAsync));

    public Task<HealthReportDto> GetReportAsync(AppUser user, bool refresh, CancellationToken ct) =>
        refresh ? RefreshAsync(user, null, ct) : GetLastAsync(user, ct);

    public async Task<HealthReportDto> GetLastAsync(AppUser user, CancellationToken ct)
    {
        await InitializeAsync(ct);
        var records = await VisibleAsync(ct);
        var (targets, viewer) = Viewer(user, [.. records.Select(r => r.Target)], await SeenWallsAsync(ct));
        // Production blocks: their items come before those of the lab, at equal severity (page list, dashboard widget).
        var production = records.Where(r => r.Record.Protection == DatacenterProtection.Production).Select(r => r.Target.Id).ToHashSet(StringComparer.Ordinal);
        Dictionary<string, HealthSectionDto> sections;
        lock (_StateLock)
            sections = _Sections;

        // Blocks of the datacenters / PBS servers still configured (a block deleted since disappears), in page order; without the
        // checks whose Health column is unticked in Settings › Notifications.
        var hidden = await HiddenChecksAsync(user, ct);
        // Texts in the language of whoever is looking (written in each language by the run, HealthTexts).
        var language = HealthTexts.Current;
        var visible = targets.Where(t => sections.ContainsKey(t.Id)).Select(t => sections[t.Id])
            .Select(s => hidden.Count == 0 ? s : s with { Findings = [.. s.Findings.Where(f => f.Check is null || !hidden.Contains(f.Check))] }).ToList();
        // Restricted account (hidden walls): without the wall links alert that names a wall they do not see.
        if (viewer is not null)
            visible = [.. visible.Select(s => HealthScope.Shown(s, viewer))];
        // Ignored alerts: outside the blocks (counters, levels, summary of the other screens), listed apart; a "this
        // alert" decision is only seen with its block. Decisions applied on the French (their elements are written there), translation next:
        // otherwise a translated badge ("VMs of pve2") passed for a new element and the alert came back for those reading in English.
        var open = await ReconcileDecisionsAsync(ct);
        var decided = HealthAlertRules.Apply(visible, open, time.GetUtcNow());
        var visibleIds = visible.Select(s => s.Id).ToHashSet(StringComparer.Ordinal);
        var (partial, unread) = await PartialSectionsAsync(user, sections, hidden, open, ct);
        var shown = decided.Sections.Concat(partial).ToList();
        visible = [.. shown.Select(s => HealthTexts.InLanguage(s, language))];
        var ignored = decided.Ignored.Select(i => i with
        {
            Decision = HealthAlertRules.SeenBy(i.Decision, viewer is null), Findings = [.. i.Findings.Select(f => HealthTexts.InLanguage(f, language))]
        });
        var status = StatusFor(viewer);
        return new HealthReportDto
        {
            CheckedAt = status.LastFull?.FinishedAt ?? default,
            Findings = HealthResults.Flatten(visible, production),
            Skipped = visible.SelectMany(s => s.Skipped).ToList(),
            Sections = visible,
            NotChecked = targets.Where(t => !sections.ContainsKey(t.Id)).Concat(unread).ToList(),
            Status = status,
            // "Everywhere" only with at least one block seen (an account restricted to a VM saw the Ceph decision, its author and its comment).
            Ignored = ignored.Where(i => i.Decision.Scope == HealthIgnoreScope.Check ? visibleIds.Count > 0 : i.Decision.SectionId is { } id && visibleIds.Contains(id)).ToList()
        };
    }

    public async Task<IReadOnlyList<HealthFindingDto>> CurrentFindingsAsync(CancellationToken ct) => HealthResults.Flatten(await CurrentSectionsAsync(ct));

    public async Task<IReadOnlyList<HealthSectionDto>> CurrentSectionsAsync(CancellationToken ct) => (await CurrentOutcomeAsync(ct)).Sections;

    public async Task<IReadOnlyList<HealthFindingDto>> IgnoredFindingsAsync(CancellationToken ct) =>
        [.. (await CurrentOutcomeAsync(ct)).Ignored.SelectMany(i => i.Findings)];

    private async Task<HealthDecisionOutcome> CurrentOutcomeAsync(CancellationToken ct)
    {
        await InitializeAsync(ct);
        List<HealthSectionDto> sections;
        lock (_StateLock)
            sections = [.. _Sections.Values];
        var open = await ReconcileDecisionsAsync(ct);
        return HealthAlertRules.Apply(sections, open, time.GetUtcNow());
    }

    public async Task<HealthReportDto> RefreshAsync(AppUser user, string? targetId, CancellationToken ct)
    {
        IReadOnlySet<string>? scope = null;
        if (targetId is not null)
        {
            if ((await VisibleTargetsAsync(user, ct)).All(t => t.Id != targetId))
                throw ApiException.NotFound(string.Format(CultureInfo.CurrentCulture, Messages.Sante_Error_UnknownTarget, targetId));
            scope = new HashSet<string>([targetId], StringComparer.Ordinal);
        }
        else if (!SeesEverything() && (await ViewerAsync(user, ct)).Viewer is { } viewer)
        {
            // "Run the checks again" of a restricted caller: their blocks only (nothing to rerun if they see none).
            if (viewer.Visible.Count == 0)
                return await GetLastAsync(user, ct);
            scope = viewer.Visible;
        }

        // The run is not tied to the request: the closed page (or a client-side timeout) does not interrupt it, only the waiting stops.
        await Queue.RunAsync(new HealthRunRequest(HealthTrigger.Manual, user.Email, scope)).WaitAsync(ct);
        return await GetLastAsync(user, ct);
    }

    public async Task<IReadOnlyList<HealthSummaryDto>> GetSummaryAsync(AppUser user, CancellationToken ct) =>
        (await GetLastAsync(user, ct)).Sections.Select(HealthResults.Summary).ToList();

    public HealthStatusDto GetStatus()
    {
        var interval = settings.GetInteger(HealthSettings.IntervalHours);
        TimeOnly? at = HostBackupRules.TryParseTime(settings.GetText(HealthSettings.CheckTime), out var fixedTime) ? fixedTime : null;
        lock (_StateLock)
        {
            return new HealthStatusDto
            {
                Current = _Current,
                LastFull = _LastFull,
                LastFinishedAt = _LastFinishedAt,
                NextRunAt = HealthSchedule.NextRun(_LastFull?.StartedAt, _ApiStartedAt, interval, at, time.LocalTimeZone),
                IntervalHours = (int)interval,
                Revision = Interlocked.Read(ref _Revision)
            };
        }
    }

    public async Task<HealthStatusDto> GetStatusAsync(AppUser user, CancellationToken ct)
    {
        await InitializeAsync(ct);
        return SeesEverything() ? GetStatus() : StatusFor((await ViewerAsync(user, ct)).Viewer);
    }

    public async Task<IReadOnlyList<HealthRunDto>> GetHistoryAsync(AppUser user, int count, CancellationToken ct)
    {
        var kept = (int)settings.GetInteger(HealthSettings.HistoryRuns);
        var take = count is > 0 ? Math.Min(count, kept) : kept;
        if (SeesEverything() || (await ViewerAsync(user, ct)).Viewer is not { } viewer)
            return await runs.GetHistoryAsync(take, ct);

        // Restricted caller: blocks read again to recompute the counters on their scope; out-of-scope runs hidden.
        return HealthScope.History(await runs.GetHistoryWithSectionsAsync(take, ct), viewer);
    }

    /// <summary>Full state (caller who sees everything), or reduced to the scope of <paramref name="viewer" />.</summary>
    private HealthStatusDto StatusFor(HealthViewer? viewer)
    {
        var status = GetStatus();
        if (viewer is null)
            return status;
        IReadOnlyList<string> targets;
        string[] done;
        IReadOnlyList<HealthSectionDto> lastFull;
        Dictionary<string, HealthSectionDto> sections;
        lock (_StateLock)
            (targets, done, lastFull, sections) = (_CurrentTargets, [.. _CurrentDone], _LastFullSections, _Sections);
        return HealthScope.Status(status, viewer, targets, done, lastFull, sections.Values);
    }

    /// <summary>
    ///     Blocks visible to the caller (<see cref="VisibleTargetsAsync" />) and, if they do not see everything (some datacenters, or not the PBS),
    ///     what is needed to reduce the state and history to their scope.
    /// </summary>
    private async Task<(IReadOnlyList<HealthTargetDto> Targets, HealthViewer? Viewer)> ViewerAsync(AppUser user, CancellationToken ct) =>
        Viewer(user, await VisibleTargetsAsync(user, ct), await SeenWallsAsync(ct));

    private (IReadOnlyList<HealthTargetDto> Targets, HealthViewer? Viewer) Viewer(AppUser user, IReadOnlyList<HealthTargetDto> targets, Func<string, bool>? seesWall) =>
        (targets, SeesEverything() ? null : new HealthViewer(targets.Select(t => t.Id).ToHashSet(StringComparer.Ordinal), user.Email, seesWall));

    /// <summary>Restricted account: names of the walls it sees (items, counters and history filtered alike); null: all.</summary>
    private async Task<Func<string, bool>?> SeenWallsAsync(CancellationToken ct)
    {
        if (walls is null || access.Scope(Capabilities.Infrastructure).IsEverything)
            return null;
        return (await walls.ListAsync(ct)).Select(w => w.Name).ToHashSet(StringComparer.Ordinal).Contains;
    }

    /// <summary>The caller reads the whole infrastructure and all the PBS: no filter (no database read to know it).</summary>
    private bool SeesEverything() => access.Scope(Capabilities.Infrastructure).IsEverything && access.Scope(Capabilities.Pbs).IsEverything;

    public Task RunAutomaticAsync(HealthTrigger trigger, CancellationToken ct) => Queue.RunAsync(HealthRunRequest.All(trigger)).WaitAsync(ct);

    public void RefreshAfterChange(string datacenterId)
    {
        // In the background, one run at a time (Health queue); never covered by a run already in progress, which reads the state before the action.
        var request = new HealthRunRequest(HealthTrigger.AfterChange, null, new HashSet<string>([datacenterId], StringComparer.Ordinal));
        _ = Queue.RunAsync(request, fresh: true).ContinueWith(
            t => logger.LogWarning(t.Exception, "Santé : vérification du datacenter {Datacenter} après un geste impossible", datacenterId),
            CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
    }

    public Task InitializeAsync(CancellationToken ct)
    {
        Task initialized;
        lock (_StateLock)
            initialized = _Initialized ??= LoadAsync();
        return initialized.WaitAsync(ct);
    }

    /// <summary>Last result kept in the database: displayed right after a restart, while the startup check runs.</summary>
    private async Task LoadAsync()
    {
        try
        {
            var saved = await runs.LoadLatestAsync(lifetime.ApplicationStopping);
            if (saved.Count == 0)
                return;
            var firstId = HealthResults.FirstId(await datacenters.GetAllAsync(lifetime.ApplicationStopping));
            var sections = HealthResults.WithoutAppWideOutsideFirst(HealthResults.Latest(saved.Select(r => (r.Run.IsFull, r.Sections))), firstId, HealthCheckIds.AppWide)
                .ToDictionary(s => s.Key, s => s.Value, StringComparer.Ordinal);
            var lastFull = saved.LastOrDefault(r => r.Run.IsFull);
            lock (_StateLock)
            {
                _Sections = sections;
                _LastFull = lastFull.Run;
                _LastFullSections = lastFull.Sections ?? [];
                _LastFinishedAt = saved[^1].Run.FinishedAt;
                _HasResult = true;
            }

            logger.LogInformation("Santé : dernier résultat restauré ({Count} bloc(s), vérifié le {Date})", sections.Count, saved[^1].Run.FinishedAt);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Santé : dernier résultat illisible en base, la prochaine vérification le recalculera");
        }
    }

    /// <summary>
    ///     Account restricted to pools or VMs of a datacenter: the block of that datacenter reduced to the items of its VMs
    ///     (<see cref="HealthPerimeter" />), ignored alerts removed; no rerun, state or history of this block (counters of the whole block).
    ///     A datacenter whose VMs cannot be read now is given apart: "not checked", never hidden.
    /// </summary>
    private async Task<(IReadOnlyList<HealthSectionDto> Sections, IReadOnlyList<HealthTargetDto> Unread)> PartialSectionsAsync(AppUser user, Dictionary<string, HealthSectionDto> sections,
        IReadOnlySet<string> hidden, IReadOnlyList<HealthDecisionDto> open, CancellationToken ct)
    {
        var read = access.Scope(Capabilities.Infrastructure);
        if (read.IsEverything || read.IsEmpty)
            return ([], []);
        var partial = (await TargetsAsync(ct)).Where(t => t.Target.Kind == HealthSectionKind.Datacenter && !read.CoversDatacenter(t.Target.Id)
                                                          && read.TouchesDatacenter(t.Target.Id) && sections.ContainsKey(t.Target.Id)).ToList();
        if (partial.Count == 0)
            return ([], []);
        var max = MaxItems;
        var result = new List<HealthSectionDto>();
        var unread = new List<HealthTargetDto>();
        foreach (var (target, record) in partial)
        {
            IReadOnlyList<GuestSummary> guests;
            IReadOnlyList<NodeSummary> nodes;
            try
            {
                guests = await inventory.GetGuestsAsync(record, ct);
                nodes = await inventory.GetNodesAsync(record, ct);
            }
            catch (ApiException)
            {
                unread.Add(target);
                continue;
            }

            var mine = guests.Where(g => read.CoversGuest(target.Id, g.VmId, g.Pool)).Select(g => g.VmId).ToHashSet();
            var section = sections[target.Id];
            if (hidden.Count > 0)
                section = section with { Findings = [.. section.Findings.Where(f => f.Check is null || !hidden.Contains(f.Check))] };
            section = HealthAlertRules.Apply([section], open, time.GetUtcNow()).Sections[0];
            // Target node of a replication, raw Proxmox error: a node outside their scope becomes "another node". Nodes
            // only: the kept items only talk about their VMs (a namesake elsewhere would mask their own label).
            var mask = GuestMask.For(read, target.Id, nodes, guests, nodesOnly: true);
            if (HealthPerimeter.Reduce(section, mine.Contains, user.Email, max, mask.Text) is { } reduced)
                result.Add(reduced);
        }

        return (result, unread);
    }

    /// <summary>
    ///     Blocks the caller sees (Permissions page), datacenters then PBS servers by name: the datacenters they read in full, the PBS
    ///     servers if they read PBS on everything. Reading, state, history, summary and rerun depend on it; the run itself checks all the
    ///     requested blocks (<see cref="ExecuteAsync" />).
    /// </summary>
    private async Task<IReadOnlyList<HealthTargetDto>> VisibleTargetsAsync(AppUser user, CancellationToken ct)
    {
        _ = user;
        return [.. (await VisibleAsync(ct)).Select(t => t.Target)];
    }

    /// <summary>Visible blocks (<see cref="VisibleTargetsAsync" />) with their record (protection).</summary>
    private async Task<IReadOnlyList<(HealthTargetDto Target, DatacenterRecord Record)>> VisibleAsync(CancellationToken ct)
    {
        var read = access.Scope(Capabilities.Infrastructure);
        var pbsRead = access.Scope(Capabilities.Pbs);
        return [.. (await TargetsAsync(ct)).Where(t => t.Target.Kind == HealthSectionKind.Pbs ? pbsRead.IsEverything : read.CoversDatacenter(t.Target.Id))];
    }

    private async Task<IReadOnlyList<(HealthTargetDto Target, DatacenterRecord Record)>> TargetsAsync(CancellationToken ct)
    {
        var dcs = await datacenters.GetAllAsync(ct);
        var servers = await pbsServers.GetAllAsync(ct);
        return HealthResults.Targets(dcs, servers);
    }

    /// <summary>
    ///     One run (never two at once, see <see cref="Queue" />): blocks in parallel, progress pushed at each finished block,
    ///     result kept (memory then database), then reporting of the new critical items if it is an automatic run.
    ///     Tied to the API shutdown, not to a request.
    /// </summary>
    private async Task<HealthRunDto> ExecuteAsync(HealthRunRequest request)
    {
        var ct = lifetime.ApplicationStopping;
        // Texts written in French and in each other language (HealthTexts), whatever the server language and whoever reran.
        using var french = new LanguageScope(Languages.French);
        // Result shared by all: computed without the scope of the person who asked for the rerun (filtered afterwards at reading).
        using var unrestricted = access.Unrestricted();
        await InitializeAsync(ct);
        // Blocks checked in parallel: their progress updates are sent one after the other (state read again at each send), otherwise a page could
        // see the progress go backwards.
        using var publishing = new SemaphoreSlim(1, 1);
        try
        {
            var all = await TargetsAsync(ct);
            var targets = request.Targets is null ? all : all.Where(t => request.Targets.Contains(t.Target.Id)).ToList();
            var run = new HealthRunDto
            {
                StartedAt = Now(),
                Trigger = request.Trigger,
                RequestedBy = request.RequestedBy,
                Targets = request.Targets is null ? null : targets.Select(t => t.Target).ToList(),
                Total = targets.Count
            };
            // Restricted readers notified: those of the checked datacenters (of all datacenters if a PBS server is checked too, as its
            // readers can be anywhere).
            IReadOnlyList<string> notified = (targets.Any(t => t.Target.Kind == HealthSectionKind.Pbs) ? all : targets)
                .Where(t => t.Target.Kind == HealthSectionKind.Datacenter).Select(t => t.Target.Id).ToList();
            lock (_StateLock)
            {
                _Current = run;
                _CurrentTargets = targets.Select(t => t.Target.Id).ToList();
                _CurrentDone.Clear();
            }

            logger.LogInformation("Santé : vérifications lancées ({Trigger}{By}, {Count} bloc(s))", request.Trigger,
                request.RequestedBy is null ? "" : $" par {request.RequestedBy}", targets.Count);
            await PublishAsync(publishing, notified);

            var done = 0;
            var sections = await Task.WhenAll(targets.Select(async target =>
            {
                var section = await CheckTargetAsync(target.Target, target.Record, run, ct);
                var progress = Interlocked.Increment(ref done);
                lock (_StateLock)
                {
                    if (_Current is { } current)
                        _Current = current with { Done = Math.Max(current.Done, progress) };
                    _CurrentDone.Add(section.Id);
                }

                await PublishAsync(publishing, notified);
                return section;
            }));

            // History: ignored items (decision in force) left out of the counters, as on the page.
            var counted = HealthAlertRules.Apply(sections, await OpenDecisionsAsync(ct), Now()).Sections;
            var finished = run with
            {
                FinishedAt = Now(),
                Done = sections.Length,
                Critical = counted.Sum(s => s.Critical),
                Warnings = counted.Sum(s => s.Warnings),
                Infos = counted.Sum(s => s.Infos),
                Errors = sections.Count(s => s.Error is not null)
            };
            finished = finished with { Id = await SaveAsync(finished, sections, ct) };
            var firstId = HealthResults.FirstId(await datacenters.GetAllAsync(ct));

            Dictionary<string, HealthSectionDto> previous;
            bool hadResult;
            lock (_StateLock)
            {
                previous = _Sections;
                hadResult = _HasResult;
                var next = finished.IsFull
                    ? new Dictionary<string, HealthSectionDto>(StringComparer.Ordinal)
                    : new Dictionary<string, HealthSectionDto>(_Sections, StringComparer.Ordinal);
                foreach (var section in sections)
                    next[section.Id] = section;
                // A partial pass that changes the first block does not leave the whole-application items on the former first one.
                _Sections = finished.IsFull ? next : HealthResults.WithoutAppWideOutsideFirst(next, firstId, HealthCheckIds.AppWide).ToDictionary(s => s.Key, s => s.Value, StringComparer.Ordinal);
                if (finished.IsFull)
                    (_LastFull, _LastFullSections) = (finished, sections);
                _LastFinishedAt = finished.FinishedAt;
                Interlocked.Increment(ref _Revision);
                _HasResult = true;
                ClearCurrent();
            }

            logger.LogInformation("Santé : vérifications terminées en {Duration:0.0} s ({Critical} critique(s), {Warnings} avertissement(s), {Errors} bloc(s) impossible(s))",
                finished.DurationSeconds, finished.Critical, finished.Warnings, finished.Errors);
            await PublishAsync(publishing, notified);
            ResultChanged?.Invoke();
            // "Ignore" decisions that end with this result (worsening, deadline): traced right away, without waiting for a reading.
            var open = await ReconcileDecisionsAsync(ct);
            // Ignored alerts (decision in force): never reported.
            if (request.Trigger != HealthTrigger.Manual && hadResult)
                await NotifyNewCriticalAsync(finished, previous, HealthAlertRules.Apply(sections, open, time.GetUtcNow()).Sections);
            return finished;
        }
        finally
        {
            lock (_StateLock)
                ClearCurrent();
        }
    }

    /// <summary>No more run in progress (under <see cref="_StateLock" />).</summary>
    private void ClearCurrent()
    {
        _Current = null;
        _CurrentTargets = [];
        _CurrentDone.Clear();
    }

    /// <summary>
    ///     One block: all its checks. An exception before even the first one (unreadable overview, bug) makes the block
    ///     "check not possible" with the reason, without hindering the other blocks.
    /// </summary>
    private async Task<HealthSectionDto> CheckTargetAsync(HealthTargetDto target, DatacenterRecord record, HealthRunDto run, CancellationToken ct)
    {
        var started = Now();
        List<HealthFindingDto> findings = [];
        List<LocalText> skipped;
        string? error = null;
        try
        {
            (findings, skipped) = target.Kind == HealthSectionKind.Pbs ? await CheckPbsServerAsync(record, ct) : await CheckDatacenterAsync(record, ct);
            if (target.Kind != HealthSectionKind.Pbs && HealthUnreachableRules.LostDuring(findings, skipped.Select(s => s.ToString()), record.Name))
            {
                // Once more, from a fresh overview: "unreachable" if it is still down, complete if it is already back.
                inventory.Invalidate(record.Id);
                (findings, skipped) = await CheckDatacenterAsync(record, ct);
            }
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogError(ex, "Santé de {Target} : vérification impossible", record.Name);
            error = ex.Message;
            skipped = [LocalText.Format(() => Messages.Sante_TargetFailed, record.Name, Reason(ex))];
        }

        var (skippedFrench, skippedOthers) = HealthTexts.Lines(skipped);

        return new HealthSectionDto
        {
            Kind = target.Kind,
            Id = target.Id,
            Name = target.Name,
            StartedAt = started,
            FinishedAt = Now(),
            Trigger = run.Trigger,
            RequestedBy = run.RequestedBy,
            Error = error,
            Findings = HealthOverview.Order(findings.Select(f => f with
            {
                InventoryLink = InventoryLink(f.Items), Key = f.Check is { } check ? HealthAlertRules.Key(target.Id, check, f.Subject) : null
            })),
            Skipped = skippedFrench,
            SkippedTexts = skippedOthers
        };
    }

    /// <summary>Writes the run then purges the history (setting); an unavailable database does not prevent displaying the result.</summary>
    private async Task<long> SaveAsync(HealthRunDto run, IReadOnlyList<HealthSectionDto> sections, CancellationToken ct)
    {
        try
        {
            var id = await runs.AddAsync(run, sections, ct);
            await runs.PurgeAsync((int)settings.GetInteger(HealthSettings.HistoryRuns), ct);
            return id;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Santé : résultat non enregistré en base (il reste affiché jusqu'au prochain redémarrage)");
            return 0;
        }
    }

    /// <summary>
    ///     Pushes the state (launch, progress, end): one send at a time, the state read at the time of sending; to the restricted readers of the
    ///     datacenters <paramref name="datacenterIds" />, a mere signal (they read their filtered state again).
    /// </summary>
    private async Task PublishAsync(SemaphoreSlim publishing, IReadOnlyList<string> datacenterIds)
    {
        await publishing.WaitAsync(CancellationToken.None);
        try
        {
            await hub.HealthUpdatedAsync(GetStatus(), datacenterIds);
        }
        finally
        {
            publishing.Release();
        }
    }

    /// <summary>Time to the microsecond, the precision of PostgreSQL: the result in memory and the one read back from the database have the same
    /// dates.</summary>
    private DateTimeOffset Now()
    {
        var now = time.GetUtcNow();
        return now.AddTicks(-(now.Ticks % 10));
    }

    /// <summary>
    ///     After an automatic run, if the setting is enabled: mail to the mail recipients and Teams message listing the critical
    ///     items absent from the previous run. Never an exception (channel down: notification log).
    /// </summary>
    private async Task NotifyNewCriticalAsync(HealthRunDto run, IReadOnlyDictionary<string, HealthSectionDto> previous, IReadOnlyList<HealthSectionDto> sections)
    {
        if (!settings.GetBoolean(HealthSettings.NotifyNewCritical))
            return;
        var fresh = HealthResults.NewCritical(previous, sections);
        if (fresh.Count == 0)
            return;

        // Written in the language of each recipient, findings included.
        NotificationText Compose()
        {
            var trigger = run.Trigger switch
            {
                HealthTrigger.Startup => Messages.Sante_Trigger_Startup,
                HealthTrigger.AfterChange => Messages.Sante_Trigger_AfterChange,
                _ => Messages.Sante_Trigger_Scheduled
            };
            var lines = fresh.Select(f => (f.Section, Finding: HealthTexts.InLanguage(f.Finding, HealthTexts.Current))).Select(f => string.Format(CultureInfo.CurrentCulture,
                Messages.Sante_Notify_Line, f.Finding.DatacenterName ?? f.Section.Name,
                f.Finding.Detail is { Length: > 0 } detail ? $"{f.Finding.Title} ({detail})" : f.Finding.Title));
            var body = string.Join("\n\n",
                string.Format(CultureInfo.CurrentCulture, Messages.Sante_Notify_Intro, trigger, DisplayFormat.DateTime(run.StartedAt)),
                string.Join("\n", lines),
                Messages.Sante_Notify_Footer);
            return new NotificationText(string.Format(CultureInfo.CurrentCulture, Messages.Sante_Notify_Subject, fresh.Count), body);
        }

        try
        {
            await notifications.NotifyItAsync(Compose, null, false, new NotificationLink("health", null, "/health"), AppUser.System);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Santé : signalement des nouveaux points critiques impossible");
        }
    }

    /// <summary>
    ///     Checks hidden from <paramref name="user" />: Health column unticked in Settings › Notifications, and the State of wilco for whoever
    ///     does not read it (no. 27: otherwise e-mails of people who left and connectors visible in Health).
    /// </summary>
    private async Task<IReadOnlySet<string>> HiddenChecksAsync(AppUser user, CancellationToken ct)
    {
        var hidden = NotificationCatalog.HiddenHealthChecks(await notificationRules.RulesAsync(ct));
        return ReadsWilcoState(user.Roles) ? hidden : new HashSet<string>(hidden.Concat(WilcoStateChecks), StringComparer.Ordinal);
    }
}
