using System.Diagnostics;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;
using static Entities.Localization.Text;

namespace Wilco.Api.Modules.Journaux;

/// <summary>
///     Infrastructure › Logs: on-demand read, without collection in the database. Node: syslog through the Proxmox API (Sys.Syslog
///     right of the token); VM: the fixed command of "Last errors" (right, arming and audit of the command in the guest);
///     container: <c>docker logs --timestamps</c> through the Docker path (audited like its logs). An unreadable source does not prevent the others.
/// </summary>
public interface ILogsService
{
    /// <summary>The sources that the person can read: nodes (Infra admin), VMs and containers of their command scope.</summary>
    Task<IReadOnlyList<LogSourceDto>> SourcesAsync(AppUser user, CancellationToken ct);

    Task<LogsReadDto> ReadAsync(LogsQuery query, AppUser user, CancellationToken ct);

    /// <summary>"Context": the 20 lines before and after, from the same source.</summary>
    Task<IReadOnlyList<LogLineDto>> ContextAsync(LogContextRequest request, AppUser user, CancellationToken ct);

    /// <summary>How many times the alert would have warned over the default period.</summary>
    Task<LogAlertPreviewDto> PreviewAsync(LogAlertRequest request, AppUser user, CancellationToken ct);

    /// <summary>Background read of the nodes for the alerts (without a person: nodes only); empty <paramref name="sources" /> = all nodes.</summary>
    Task<IReadOnlyList<(LogSourceDto Source, IReadOnlyList<LogEntry> Entries)>> ReadNodesAsync(IReadOnlyCollection<string> sources, TimeSpan window,
        CancellationToken ct);
}

internal sealed class LogsService(
    IDatacenterRepository datacenters,
    IInventoryService inventory,
    ILogStore store,
    IDockerService docker,
    IAccessContext access,
    ILogAlertService alerts,
    ISettingsService settings,
    TimeProvider time,
    IHttpContextAccessor http,
    LogReadCache cache,
    LoadReportProgressStore progress,
    LoadReportEtaStore eta,
    ILogger<LogsService> logger) : ILogsService
{
    public Task<IReadOnlyList<LogSourceDto>> SourcesAsync(AppUser user, CancellationToken ct) => SourcesAsync(user, true, ct);

    /// <summary>
    ///     <paramref name="withContainers" /> false (first read "nodes only"): the Docker search, which may read hosts over SSH, is not
    ///     done. Otherwise it starts at the same time as the inventory and does not exceed the Docker connection timeout (U1).
    /// </summary>
    private async Task<IReadOnlyList<LogSourceDto>> SourcesAsync(AppUser user, bool withContainers, CancellationToken ct)
    {
        // A token without commands:w only reads the nodes: the VM and the container go through a command in the guest.
        var guests = http.HttpContext is not { } context
                     || ApiTokenScopes.OpensCommands(PersonalTokenAuthenticationHandler.IsTokenRequest(context), ApiTokenScopeMap.Grants(context));
        var dockerSeconds = (int)Math.Clamp(settings.GetInteger(DockerSettings.ConnectSeconds), 1, 120);
        var dockerSearch = withContainers && guests
            // Bound per host; the overall bound, double, only serves as a safety net (slow Docker inventory) and is traced.
            ? BoundedParallel.WithinAsync<IReadOnlyList<DockerSearchItemDto>?>(async token => await docker.SearchAsync(user, TimeSpan.FromSeconds(dockerSeconds), token),
                TimeSpan.FromSeconds(dockerSeconds * 2), null, ct)
            : Task.FromResult<IReadOnlyList<DockerSearchItemDto>?>([]);
        var nodeScope = access.Scope(Capabilities.NodesMaintenance);
        var vmScope = access.Scope(Capabilities.VmCommand);
        var sources = new List<LogSourceDto>();
        var pools = new Dictionary<(string, int), string?>();
        // The datacenters read together (inventory, reads only), then filed in the same order as before.
        var all = await datacenters.GetAllAsync(ct);
        var lists = await Task.WhenAll(all.Select(async dc =>
        {
            // Nodes and VMs of a datacenter read together (two independent reads), no longer one after the other.
            var nodesRead = nodeScope.CoversDatacenter(dc.Id) ? inventory.GetNodesAsync(dc, ct) : Task.FromResult<IReadOnlyList<NodeSummary>>([]);
            var guestsRead = inventory.GetGuestsAsync(dc, ct);
            IReadOnlyList<NodeSummary>? nodes = null;
            try
            {
                nodes = nodeScope.CoversDatacenter(dc.Id) ? await nodesRead : null;
                return (Nodes: nodes, Guests: (IReadOnlyList<GuestSummary>?)await guestsRead);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                progress.Fail();
                logger.LogInformation("Journaux : sources de {Datacenter} illisibles : {Message}", dc.Name, ex.Message);
                return (Nodes: nodes, Guests: (IReadOnlyList<GuestSummary>?)null);
            }
        }));
        foreach (var (dc, (nodes, read)) in all.Zip(lists))
        {
            if (nodes is not null)
                sources.AddRange(nodes.Where(n => n.Online).OrderBy(n => n.Name, StringComparer.Ordinal).Select(n => Node(dc, n.Name)));
            foreach (var guest in (read ?? []).Where(g => !g.IsTemplate).OrderBy(g => g.Name, StringComparer.Ordinal))
            {
                pools[(dc.Id, guest.VmId)] = guest.Pool;
                if (guests && guest.Type == GuestType.Qemu && vmScope.CoversGuest(dc.Id, guest.VmId, guest.Pool))
                    sources.Add(new LogSourceDto
                    {
                        Id = LogRules.SourceId(LogSourceKind.Vm, dc.Id, "", guest.VmId), Kind = LogSourceKind.Vm, DatacenterId = dc.Id,
                        DatacenterName = dc.Name, Name = guest.Name, Node = guest.Node, Stopped = !guest.IsRunning
                    });
            }
        }

        try
        {
            var found = await dockerSearch;
            if (found is null)
            {
                progress.Fail();
                logger.LogInformation("Journaux : recherche des conteneurs coupée après {Seconds} s, conteneurs non listés", dockerSeconds * 2);
            }
            foreach (var item in (found ?? []).OrderBy(i => i.Stack).ThenBy(i => i.Name, StringComparer.Ordinal))
                if (vmScope.CoversGuest(item.DatacenterId, item.VmId, pools.GetValueOrDefault((item.DatacenterId, item.VmId))))
                    sources.Add(new LogSourceDto
                    {
                        Id = LogRules.SourceId(LogSourceKind.Container, item.DatacenterId, item.Name, item.VmId), Kind = LogSourceKind.Container,
                        DatacenterId = item.DatacenterId, DatacenterName = item.DatacenterName, Name = item.Stack is { Length: > 0 } stack ? $"{stack} / {item.Name}" : item.Name
                    });
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            progress.Fail();
            logger.LogInformation("Journaux : conteneurs illisibles : {Message}", ex.Message);
        }

        return LogRules.Disambiguate(sources);
    }

    public async Task<LogsReadDto> ReadAsync(LogsQuery query, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(query);
        var now = time.GetUtcNow();
        var hours = Hours(query.Hours);
        var from = now.AddHours(-hours);
        var to = now;
        if (query.From is { } f && f > from && f < now)
            from = f;
        if (query.To is { } t && t > from && t < now)
            to = t;

        var total = Stopwatch.StartNew();
        // Actual steps for the page (like the Load report): connection, read of each source, analysis, counting; without an identifier, nothing is tracked.
        var etaKey = LogReadStepRules.EtaKey(hours, query.NodesOnly);
        using var steps = progress.Begin(query.ReadId, eta.Seconds("journaux", etaKey, false));
        progress.Plan(LogReadStepRules.Total);
        progress.Enter(LogReadStepRules.Sources, null);
        var allowed = await SourcesAsync(user, !query.NodesOnly, ct);
        var listed = total.ElapsedMilliseconds;
        var chosen = query.Sources.Count == 0 ? allowed : [.. allowed.Where(s => query.Sources.Contains(s.Id))];
        // The quick read at opening reuses any read kept for less than the configured delay
        // (nodes, and VMs already read: no command run), with its read time; the full read that starts with it re-reads everything.
        var opening = query.NodesOnly && !query.Fresh && OpenKeep > TimeSpan.Zero ? TimeSpan.FromTicks(Math.Max(OpenKeep.Ticks, ReuseDelay.Ticks)) : TimeSpan.Zero;
        var since = now.AddHours(-hours);
        // A stopped VM has no agent to read: neither read nor counted as an error (it stays in the list of sources).
        var wanted = chosen.Where(s => !s.Stopped && (!query.NodesOnly || s.Kind == LogSourceKind.Node
                                                      || (opening > TimeSpan.Zero && cache.Find(user.Id, s.Id, since, now, opening) is not null))).ToList();
        // "Nodes only" does not list the containers: their keys are not "unknown" at this stage.
        var errors = query.Sources.Where(id => allowed.All(s => s.Id != id) && (!query.NodesOnly || LogRules.ParseSourceId(id)?.Kind == LogSourceKind.Node))
            .Select(id => new LogSourceErrorDto { SourceId = id, Reason = F(Messages.Logs_Source_Unknown, id) }).ToList();
        progress.Enter(LogReadStepRules.Read, null);
        var clock = Stopwatch.StartNew();
        // Read identifier: carried by the correlation of the audit entries written during this read (the audit page groups them).
        // VMs and containers: a filter reuses the recent read (without running a command again); "Refresh" (Fresh) re-reads everything.
        var search = LogRules.ParseSearch(query.Search);
        // Filters entrusted to the node storage (Loki); the page always filters again afterwards, nothing depends on it.
        var filter = new LogStoreFilter(search.Terms, query.Levels, search.Levels, to);
        var reads = await ReadManyAsync(wanted, since, user with { CorrelationId = AuditLogsRead.NewId(Guid.NewGuid()) }, ct,
            query.Fresh ? TimeSpan.Zero : opening > TimeSpan.Zero ? opening : ReuseDelay, filter);
        logger.LogInformation(
            "Journaux : {Count} sources lues en {Milliseconds} ms ({Errors} en erreur, {Stopped} VM arrêtées ignorées) ; liste des sources {Listed} ms, lecture entière {Total} ms{Mode}",
            wanted.Count, clock.ElapsedMilliseconds, reads.Count(r => r.Error is not null), chosen.Count(s => s.Stopped), listed, total.ElapsedMilliseconds,
            query.NodesOnly ? " (nœuds seuls)" : "");
        errors.AddRange(reads.Where(r => r.Error is not null)
            .Select(r => new LogSourceErrorDto { SourceId = r.Source.Id, Reason = r.Error!, MissingRight = r.MissingRight, ReadOnly = r.ReadOnly }));

        progress.Enter(LogReadStepRules.Parse, null);
        var names = allowed.ToDictionary(s => s.Id, s => s.Name, StringComparer.Ordinal);
        var fired = await alerts.CountFiringsAsync(from, to, ct);
        // Filter, grouping, histogram and patterns of all the lines, computation: bounded for the whole server.
        var read = await LogAnalysisGate.RunAsync(settings, () =>
        {
            var lines = reads.SelectMany(r => r.Entries.Select(e => (SourceId: r.Source.Id, Entry: e)))
                .Where(l => l.Entry.At >= from && l.Entry.At <= to
                            && (query.Levels.Count == 0 || query.Levels.Contains(l.Entry.Level))
                            && LogRules.Matches(search, l.Entry, names[l.SourceId]))
                .ToList();
            progress.Enter(LogReadStepRules.Count, null);
            return new LogsReadDto
            {
                // "Read at": the time of the oldest reused read, never "now" for kept lines.
                ReadAt = LogRules.ReadAt(now, reads.Select(r => r.KeptAt)), From = from, To = to, Sources = allowed, ReadSources = [.. reads.Where(r => r.Error is null).Select(r => r.Source.Id)],
                Lines = LogRules.Group(lines), Total = lines.Count,
                Histogram = LogRules.Histogram(lines.Select(l => l.Entry.At), from, to),
                TopSources = LogRules.Top(lines.Select(l => (l.SourceId, names[l.SourceId]))),
                TopPatterns = LogRules.Top(lines.Select(l => LogRules.PatternOf(l.Entry.Message)).Select(p => (p, p))),
                Errors = errors, Fired = fired,
                CutFrom = LogRules.CutFrom(reads.Where(r => r.Error is null).Select(r => r.Entries),
                    JournauxLimits.MaxLines(settings), from)
            };
        }, ct);
        eta.Record("journaux", etaKey, false, total.Elapsed);
        return read;
    }

    public async Task<IReadOnlyList<LogLineDto>> ContextAsync(LogContextRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var source = (await SourcesAsync(user, ct)).FirstOrDefault(s => s.Id == request.SourceId)
                     ?? throw ApiException.Validation(F(Messages.Logs_Source_Unknown, request.SourceId));
        var read = await ReadOneAsync(source, time.GetUtcNow().AddHours(-Hours(request.Hours)), user, ct);
        if (read.Error is { } error)
            throw ApiException.InvalidState(error);
        return [.. LogRules.Context(read.Entries, request.At, request.Message).Select(e => Line(source.Id, e))];
    }

    public async Task<LogAlertPreviewDto> PreviewAsync(LogAlertRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (LogAlertRules.Problem(request, RegexTimeout) is { } problem)
            return new LogAlertPreviewDto([], 0, problem);
        var now = time.GetUtcNow();
        // An alert only reads nodes: the search for Docker containers (one command per host) is not run.
        var nodes = (await SourcesAsync(user, false, ct)).Where(s => s.Kind == LogSourceKind.Node && (request.Sources.Count == 0 || request.Sources.Contains(s.Id))).ToList();
        var reads = await ReadManyAsync(nodes, now.AddHours(-Hours(0)), user, ct);
        var match = LogAlertRules.Matcher(request.Pattern, request.IsRegex, RegexTimeout);
        var times = reads.SelectMany(r => r.Entries)
            .Where(e => (request.Levels.Count == 0 || request.Levels.Contains(e.Level)) && match(e.Message))
            .Select(e => e.At).ToList();
        return new LogAlertPreviewDto(LogAlertRules.Simulate(times, request.Threshold, request.Minutes), times.Count, null);
    }

    public async Task<IReadOnlyList<(LogSourceDto Source, IReadOnlyList<LogEntry> Entries)>> ReadNodesAsync(IReadOnlyCollection<string> sources, TimeSpan window,
        CancellationToken ct)
    {
        var nodes = new List<LogSourceDto>();
        foreach (var dc in await datacenters.GetAllAsync(ct))
        {
            try
            {
                nodes.AddRange((await inventory.GetNodesAsync(dc, ct)).Where(n => n.Online).Select(n => Node(dc, n.Name))
                    .Where(s => sources.Count == 0 || sources.Contains(s.Id)));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogInformation("Alertes des Journaux : nœuds de {Datacenter} illisibles : {Message}", dc.Name, ex.Message);
            }
        }

        var reads = await ReadManyAsync(nodes, time.GetUtcNow() - window, AppUser.System, ct);
        return [.. reads.Where(r => r.Error is null).Select(r => (r.Source, r.Entries))];
    }

    private TimeSpan RegexTimeout => JournauxLimits.RegexTimeout(settings);

    private int Hours(int asked)
    {
        var max = (int)Math.Max(1, settings.GetInteger(JournauxSettings.MaxHours));
        return Math.Clamp(asked > 0 ? asked : (int)settings.GetInteger(JournauxSettings.DefaultHours), 1, max);
    }

    private static LogSourceDto Node(DatacenterRecord dc, string node) => new()
    {
        Id = LogRules.SourceId(LogSourceKind.Node, dc.Id, node), Kind = LogSourceKind.Node, DatacenterId = dc.Id, DatacenterName = dc.Name, Name = node
    };

    private static LogLineDto Line(string sourceId, LogEntry e) =>
        new() { At = e.At, SourceId = sourceId, Level = e.Level, Host = e.Host, Message = e.Message };

    /// <remarks><see cref="KeptAt" />: time of the reused kept read (otherwise read now).</remarks>
    private sealed record SourceRead(LogSourceDto Source, IReadOnlyList<LogEntry> Entries, string? Error, bool MissingRight = false, bool AgentAbsent = false,
        DateTimeOffset? KeptAt = null, bool ReadOnly = false);

    private TimeSpan ReuseDelay => TimeSpan.FromSeconds(Math.Clamp(settings.GetInteger(JournauxSettings.ReuseSeconds), 0, 600));

    private TimeSpan OpenKeep => TimeSpan.FromSeconds(Math.Clamp(settings.GetInteger(JournauxSettings.OpenKeepSeconds), 0, 3600));

    /// <summary>Parallel read (settings: sources at a time, timeout per source): a slow source is marked "too slow", the others are displayed.</summary>
    /// <remarks><paramref name="reuse" /> non-null: a source read more recently than that reuses its kept read (Logs reading only); a node, for the same filters.</remarks>
    private Task<IReadOnlyList<SourceRead>> ReadManyAsync(IReadOnlyList<LogSourceDto> sources, DateTimeOffset since, AppUser user, CancellationToken ct,
        TimeSpan reuse = default, LogStoreFilter? filter = null)
    {
        var seconds = (int)Math.Clamp(settings.GetInteger(JournauxSettings.SourceSeconds), 1, 600);
        // Also kept for the opening delay, even if reuse by a filter is shorter.
        var keep = TimeSpan.FromTicks(Math.Max((reuse > TimeSpan.Zero ? reuse : ReuseDelay).Ticks, OpenKeep.Ticks));
        // Progress of the "reading" step for the page: sources done out of sources requested; an unreadable source remains reported (without open tracking: nothing).
        var finished = 0;
        SourceRead Done(SourceRead read)
        {
            progress.Percent(Interlocked.Increment(ref finished) * 100 / Math.Max(1, sources.Count));
            if (read.Error is not null && !read.AgentAbsent)
                progress.Fail();
            return read;
        }

        return BoundedParallel.MapAsync(sources, (int)Math.Clamp(settings.GetInteger(JournauxSettings.ParallelReads), 1, 64), TimeSpan.FromSeconds(seconds),
            async (source, token) => Done(await (source.Kind == LogSourceKind.Node
                // Read at the source: the same lines for any filter, a single kept read (otherwise each filter kept its own read
                // time: a line read under "Info" disappeared when going back to "Erreur").
                ? ReadKeptAsync(source, LogReadCache.NodeKey(source.Id, store.Filters(source) ? filter : null, time.GetUtcNow()), since, user, reuse, keep, filter, token)
                : ReadKeptAsync(source, source.Id, since, user, reuse, keep, null, token))),
            source =>
            {
                logger.LogInformation("Journaux : {Source} trop lente (plus de {Seconds} s)", source.Name, seconds);
                return Done(new SourceRead(source, [], F(Messages.Logs_Read_Timeout, seconds)));
            }, ct);
    }

    /// <summary>
    ///     Kept read (key <paramref name="key" />: the source, and its filters for a node) reused if it is younger than
    ///     <paramref name="reuse" /> (zero: re-read); otherwise read then kept for <paramref name="keep" /> (setting), only if it succeeded or returned
    ///     "agent missing".
    /// </summary>
    private async Task<SourceRead> ReadKeptAsync(LogSourceDto source, string key, DateTimeOffset since, AppUser user, TimeSpan reuse, TimeSpan keep,
        LogStoreFilter? filter, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        if (cache.Find(user.Id, key, since, now, reuse) is { } kept)
            return new SourceRead(source, [.. kept.Entries.Where(e => e.At >= since)], kept.AgentAbsent ? F(Messages.GuestCommand_NoAgent, source.Name) : null,
                AgentAbsent: kept.AgentAbsent, KeptAt: kept.ReadAt);
        var read = await ReadOneAsync(source, since, user, ct, filter);
        if (keep > TimeSpan.Zero && (read.Error is null || read.AgentAbsent))
            cache.Store(user.Id, key, new LogReadCache.Entry(now, since, read.Entries, read.AgentAbsent), keep);
        return read;
    }

    private async Task<SourceRead> ReadOneAsync(LogSourceDto source, DateTimeOffset since, AppUser user, CancellationToken ct, LogStoreFilter? filter = null)
    {
        var read = await store.ReadAsync(source, since, user, ct, filter);
        return new SourceRead(source, read.Entries, read.Error, read.MissingRight, read.AgentAbsent, ReadOnly: read.ReadOnly);
    }
}
