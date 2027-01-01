using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using Entities.Constants;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Entities.Validation;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using Wilco.Connecteur.Proxmox;

namespace Wilco.Api.Services;

public interface ICephService
{
    /// <summary>Datacenters, presence of Ceph and summary (status only, kept 30 s): Ceph card of the datacenter page, Datacenters page, widget,
    /// palette.</summary>
    Task<IReadOnlyList<CephDatacenterDto>> GetDatacentersAsync(CancellationToken ct);

    /// <summary>
    ///     Presence of Ceph and summary of a single datacenter (same memory as <see cref="GetDatacentersAsync" />): datacenter page, page of a
    ///     node. Null if it is unknown or if the caller does not read it in full.
    /// </summary>
    Task<CephDatacenterDto?> GetDatacenterAsync(string datacenterId, CancellationToken ct);

    /// <summary>
    ///     Full Ceph view of a datacenter: the last reading (made in the background with the reports), read if missing;
    ///     <paramref name="refresh" /> reads again and waits for the new reading: never the old view served as fresh (guards, job waits);
    ///     a failed new reading returns the view in error.
    /// </summary>
    Task<CephOverviewDto> GetOverviewAsync(string datacenterId, bool refresh, CancellationToken ct);

    /// <summary>
    ///     View of the Ceph page: like <see cref="GetOverviewAsync" />, but "Read again" returns the last readable view when the new reading is slow
    ///     or failed (the last known view stays served), with the reason in the parts not read.
    /// </summary>
    Task<CephOverviewDto> GetPageOverviewAsync(string datacenterId, bool refresh, CancellationToken ct);

    /// <summary>PG computation (Ceph tab of the Reports).</summary>
    Task<CephReportDto> GetReportAsync(string datacenterId, CancellationToken ct);

    /// <summary>
    ///     Writes the proposed PG count of a pool (Ceph and PG report, "Apply"): pg_num validated again against a new reading of Ceph, write
    ///     by the armed client, task tracked, audit (success and failure).
    /// </summary>
    Task<OperationResult> ApplyPgAsync(string datacenterId, string pool, int pgNum, AppUser user, CancellationToken ct);

    /// <summary>
    ///     Autoscaler of a pool (Ceph page, Pools tab): <c>pg_autoscale_mode</c> written (on, warn or off) by the armed client, task tracked,
    ///     audit (success and failure). Refused during a Ceph operation, for an unknown pool or one already in this mode.
    /// </summary>
    Task<OperationResult> SetAutoscaleAsync(string datacenterId, string pool, string mode, AppUser user, CancellationToken ct);

    /// <summary>"Ceph paused": pause flags set (read again at once), other flags, running Ceph operation that prevents acting.</summary>
    Task<CephPauseDto> GetPauseAsync(string datacenterId, CancellationToken ct);

    /// <summary>
    ///     Pauses Ceph (noout, norebalance; nobackfill, norecover as an advanced option) or resumes it (all removed): a single
    ///     PUT /cluster/ceph/flags by the armed client, task tracked, audit (success and failure). Refused without Ceph, during a Ceph operation,
    ///     or if there is nothing to change.
    /// </summary>
    Task<OperationResult> SetPauseAsync(string datacenterId, CephPauseRequest request, AppUser user, CancellationToken ct);
}

/// <summary>
///     Ceph of the datacenters: status and alerts, capacity, pools, OSD, MON / MGR, PG, flags, and recommended PG. Readings by
///     <see cref="CephReader" /> (GET only), assembly by <see cref="CephOverviewBuilder" />; only write: the proposed pg_num of a
///     pool (<see cref="ApplyPgAsync" />), by the armed client.
/// </summary>
internal sealed class CephService(
    IDatacenterRepository datacenters,
    IInventoryService inventory,
    IProxmoxClientFactory clients,
    IAccessContext access,
    ISettingsService settings,
    ITaskTracker tracker,
    IAuditService audit,
    CephNodeMemory cephNodes,
    IJobRunner jobs,
    TimeProvider time,
    ILogger<CephService> logger,
    HealthAfterChange? health = null,
    CephPoolQuotaReader? quotas = null,
    EntryAvoidance? avoidance = null,
    CephLatencyCache? latency = null,
    ICephPauseMarks? pauseMarks = null) : ICephService
{
    private readonly AsyncTtlCache<CephDatacenterDto> _Presence = new(time);
    /// <summary>Last Ceph reading of each datacenter; the view is written from it at each reading, in the language of whoever looks.</summary>
    private readonly LatestReadCache<CephRead> _Overviews = new();

    private sealed record CephRead(CephSnapshot Snapshot, DateTimeOffset At);

    /// <summary>Presence of Ceph at the last successful reading of each datacenter: served when the next one fails (entry node cut off).</summary>
    private readonly ConcurrentDictionary<string, bool> _SeenInstalled = new(StringComparer.Ordinal);

    /// <summary>Last error-free Ceph reading of each datacenter: served at once when the last new reading failed.</summary>
    private readonly ConcurrentDictionary<string, CephRead> _Readable = new(StringComparer.Ordinal);

    /// <summary>Datacenters the caller reads in full (Ceph is a resource of the datacenter, not of a pool).</summary>
    public async Task<IReadOnlyList<CephDatacenterDto>> GetDatacentersAsync(CancellationToken ct)
    {
        var read = access.Scope(Capabilities.Infrastructure);
        // Datacenter not read in time: "slow, not read", the others without waiting for it; its reading continues in the background and serves the
        // next one.
        var limit = SlowReads.Limit(settings);
        return await Task.WhenAll((await datacenters.GetAllAsync(ct)).Where(dc => read.CoversDatacenter(dc.Id)).Select(async dc =>
            WithKnownPresence(await SlowReads.WithinAsync(token => PresenceOfAsync(dc, token), limit, time, keepReading: true, ct) is (true, { } presence)
                ? presence
                : new CephDatacenterDto { Datacenter = dc.ToRef(), Error = SlowReads.Message(dc, limit) })));
    }

    /// <summary>
    ///     Presence read, kept; if unreadable (entry node rebooted, slow reading), it carries the last known presence instead of "no
    ///     Ceph".
    /// </summary>
    private CephDatacenterDto WithKnownPresence(CephDatacenterDto presence)
    {
        if (presence.Error is null || presence.Installed)
        {
            _SeenInstalled[presence.Datacenter.Id] = presence.Installed;
            return presence;
        }

        return presence with { KnownInstalled = _SeenInstalled.GetValueOrDefault(presence.Datacenter.Id) };
    }

    public async Task<CephDatacenterDto?> GetDatacenterAsync(string datacenterId, CancellationToken ct)
    {
        if (!access.Scope(Capabilities.Infrastructure).CoversDatacenter(datacenterId))
            return null;
        return await datacenters.GetAsync(datacenterId, ct) is { } datacenter ? await PresenceOfAsync(datacenter, ct) : null;
    }

    public Task<CephOverviewDto> GetOverviewAsync(string datacenterId, bool refresh, CancellationToken ct) =>
        OverviewAsync(datacenterId, refresh, strict: true, ct);

    public Task<CephOverviewDto> GetPageOverviewAsync(string datacenterId, bool refresh, CancellationToken ct) =>
        OverviewAsync(datacenterId, refresh, strict: false, ct);

    private async Task<CephOverviewDto> OverviewAsync(string datacenterId, bool refresh, bool strict, CancellationToken ct)
    {
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        Func<CancellationToken, Task<CephRead>> read = async token =>
        {
            var fresh = new CephRead(await ReadAsync(datacenter, CephParts.All, token), time.GetUtcNow());
            if (fresh.Snapshot.Error is null)
                _Readable[datacenter.Id] = fresh;
            return fresh;
        };
        var known = _Overviews.Latest(datacenter.Id);
        // Last readable view: the kept one, otherwise the previous one when the last new reading failed (node stopped during the background reading).
        var readable = known is { Snapshot.Error: null } ? known : _Readable.GetValueOrDefault(datacenter.Id);
        CephRead last;
        if (readable is null || (refresh && strict))
            // Never read (or only in failure), or a new reading required by a guard or a wait: read and waited for, an error is reported
            // (the old view served as "Ceph read again" would validate an action or a wait on an earlier state).
            last = await _Overviews.RefreshAsync(datacenter.Id, read, ct);
        else if (!refresh)
        {
            // The last known view right away, even after a failed new reading;
            // this one is started again in the background and the page, which re-reads an old view, gets the fresh one as soon as it is ready.
            if (!ReferenceEquals(readable, known))
                _ = _Overviews.RefreshAsync(datacenter.Id, read, CancellationToken.None);
            last = readable;
        }
        else
        {
            // "Read again": the fresh one if it comes within two node timeouts (status then parts, stopped node), otherwise the last readable view
            // at once; the new reading continues in the background and serves the next one. A failed new reading does not empty the page: the last view stays,
            // with the reason in the parts not read.
            last = await SlowReads.WithinAsync(token => _Overviews.RefreshAsync(datacenter.Id, read, token), 2 * NodeLimit(), time, keepReading: true, ct)
                is (true, { } fresh)
                ? fresh.Snapshot.Error is { } error ? WithRereadError(readable, error) : fresh
                : readable;
        }

        // View written on reading: its texts follow the person's language, not that of the background reading.
        var overview = CephOverviewBuilder.Build(datacenter.ToRef(), last.Snapshot, last.At);
        // Steady OSD latency (median with the last background readings): same reading as Health to call an OSD slow.
        return latency is null ? overview : latency.WithSteadyLatency(overview, last.At);
    }

    /// <summary>Last readable view served after a failed new reading: the reason at the head of the parts not read.</summary>
    private static CephRead WithRereadError(CephRead readable, string error) => readable with
    {
        Snapshot = readable.Snapshot with
        {
            Unread = [string.Format(CultureInfo.CurrentCulture, Messages.Ceph_Unread, Messages.Ceph_Part_Reread, error), .. readable.Snapshot.Unread]
        }
    };

    // New reading by the reports scheduler: it also keeps the view that the Ceph page serves at once.
    public async Task<CephReportDto> GetReportAsync(string datacenterId, CancellationToken ct) =>
        CephOverviewBuilder.Report(await GetOverviewAsync(datacenterId, true, ct));

    public async Task<OperationResult> ApplyPgAsync(string datacenterId, string pool, int pgNum, AppUser user, CancellationToken ct)
    {
        if ((ProxmoxValidator.CephPoolName(pool) ?? ProxmoxValidator.CephPgNum(pgNum)) is { } error)
            throw ApiException.Validation(error);
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var stopwatch = Stopwatch.StartNew();
        var context = new AuditContext { EntityName = pool, Datacenter = datacenter, Detail = AuditDetail.Of(nameof(Messages.Ceph_Pg_Audit), pool, "?", pgNum) };
        try
        {
            // Not during a Ceph operation (OSD, sites, Configure Ceph, maintenance): the PGs are already moving.
            EnsureNoCephJob(datacenter);
            var overview = await GetOverviewAsync(datacenter.Id, true, ct);
            // Ceph unreadable or not healthy: changing pg_num would move data on a cluster that cannot keep up.
            if (CephReportView.ApplyRefusals(overview) is { Count: > 0 } reasons)
                throw ApiException.InvalidState(string.Format(CultureInfo.CurrentCulture, Messages.Ceph_Pg_Refused, string.Join(Words.Semicolon, reasons)));
            var current = CephOverviewBuilder.Report(overview).Pools.FirstOrDefault(p => p.Name == pool)
                          ?? throw ApiException.NotFound(string.Format(CultureInfo.CurrentCulture, Messages.Ceph_Pg_UnknownPool, pool));
            context = context with { Detail = AuditDetail.Of(nameof(Messages.Ceph_Pg_Audit), pool, current.PgNum, pgNum) };
            // The API validates again: only the value the report currently proposes is written (recommendation, or first step of a large increase).
            if (CephReportView.PgTarget(current) != pgNum)
                throw ApiException.Validation(string.Format(CultureInfo.CurrentCulture, Messages.Ceph_Pg_Changed, pool));

            var upid = await PutPoolAsync(datacenter, user, overview, pool, new("pg_num", pgNum.ToString(CultureInfo.InvariantCulture)), AuditActions.CephPg, context,
                stopwatch, ct);
            logger.LogInformation("Ceph : pg_num de {Pool} sur {Datacenter} passé de {Before} à {After} par {User}", pool, datacenter.Name, current.PgNum, pgNum,
                user.Email);
            return await TrackedAsync(datacenter, upid, string.Format(CultureInfo.CurrentCulture, Messages.Task_CephPg, pool, pgNum), user);
        }
        catch (ApiException ex)
        {
            await audit.LogAsync(user, AuditActions.CephPg, AuditEntityTypes.Datacenter, datacenter.Id,
                context.Failed(ex.Message, stopwatch.Elapsed));
            throw;
        }
    }

    public async Task<OperationResult> SetAutoscaleAsync(string datacenterId, string pool, string mode, AppUser user, CancellationToken ct)
    {
        if (!CephPoolRules.IsPoolName(pool) || !CephPoolRules.IsAutoscaleMode(mode))
            throw ApiException.Validation(Messages.Ceph_Pool_Invalid);
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var stopwatch = Stopwatch.StartNew();
        var context = new AuditContext { EntityName = pool, Datacenter = datacenter, Detail = AuditDetail.Of(nameof(Messages.Ceph_Pool_AutoscaleAudit), pool, "?", mode) };
        try
        {
            EnsureNoCephJob(datacenter);
            var overview = await GetOverviewAsync(datacenter.Id, true, ct);
            if (!overview.Available)
                throw ApiException.InvalidState(overview.Error ?? Messages.Ceph_NoOnlineNode);
            var current = overview.Pools.FirstOrDefault(p => p.Name == pool)
                          ?? throw ApiException.NotFound(string.Format(CultureInfo.CurrentCulture, Messages.Ceph_Pg_UnknownPool, pool));
            context = context with { Detail = AuditDetail.Of(nameof(Messages.Ceph_Pool_AutoscaleAudit), pool, current.Autoscale ?? "?", mode) };
            if (current.Autoscale == mode)
                throw ApiException.InvalidState(string.Format(CultureInfo.CurrentCulture, Messages.Ceph_Pool_AutoscaleSame, pool, mode));
            var upid = await PutPoolAsync(datacenter, user, overview, pool, new("pg_autoscale_mode", mode), AuditActions.CephPool, context, stopwatch, ct);
            logger.LogInformation("Ceph : autoscaler de {Pool} sur {Datacenter} passé de {Before} à {After} par {User}", pool, datacenter.Name, current.Autoscale, mode, user.Email);
            return await TrackedAsync(datacenter, upid, string.Format(CultureInfo.CurrentCulture, Messages.Task_CephAutoscale, pool, mode), user);
        }
        catch (ApiException ex)
        {
            await audit.LogAsync(user, AuditActions.CephPool, AuditEntityTypes.Datacenter, datacenter.Id, context.Failed(ex.Message, stopwatch.Elapsed));
            throw;
        }
    }

    /// <summary>Not during a Ceph operation (maintenance, OSD, sites, Configure Ceph): refusal with the link to the running job.</summary>
    private void EnsureNoCephJob(DatacenterRecord datacenter)
    {
        if (CephSetupRules.RunningCephJob(jobs.GetRecent(), datacenter.Id) is { } running)
            throw ApiException.Conflict(string.Format(CultureInfo.CurrentCulture, Messages.Ceph_Busy, running.Title), JobRules.PagePath(running.Id));
    }

    /// <summary>
    ///     Setting of a pool (PUT …/ceph/pool/{pool}) by the armed client, on the view's node or the first online one; success is audited here,
    ///     failure by the caller. Returns the UPID of the task.
    /// </summary>
    private async Task<string?> PutPoolAsync(DatacenterRecord datacenter, AppUser user, CephOverviewDto overview, string pool, KeyValuePair<string, string?> change,
        string action, AuditContext context, Stopwatch stopwatch, CancellationToken ct)
    {
        var node = overview.Node ?? (await inventory.GetNodesAsync(datacenter, ct)).FirstOrDefault(n => n.Online)?.Name
                   ?? throw ApiException.Validation(Messages.Ceph_Pg_NoNode);
        var upid = await clients.CreateWriter(datacenter, user).PutAsync($"nodes/{node}/ceph/pool/{Uri.EscapeDataString(pool)}", [change], ct);
        await audit.LogAsync(user, action, AuditEntityTypes.Datacenter, datacenter.Id, context with { Duration = stopwatch.Elapsed, Upid = upid });
        return upid;
    }

    /// <summary>Result of a write: the Proxmox task is tracked when there is one.</summary>
    private async Task<OperationResult> TrackedAsync(DatacenterRecord datacenter, string? upid, string title, AppUser user) =>
        upid is null ? new OperationResult() : new OperationResult { Upid = upid, Task = await tracker.TrackAsync(datacenter, upid, title, user) };

    public async Task<CephPauseDto> GetPauseAsync(string datacenterId, CancellationToken ct)
    {
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var (snapshot, set, descriptions) = await ReadFlagsAsync(datacenter, ct);
        return new CephPauseDto
        {
            Datacenter = datacenter.ToRef(),
            Installed = snapshot.Installed,
            Error = snapshot.Installed ? (snapshot.Unread.Count > 0 ? snapshot.Unread[0] : null) : snapshot.Error,
            Flags = CephPauseRules.State(set, descriptions),
            Paused = CephPauseRules.IsPaused(set),
            AskNoout = CephPauseRules.AsksNoout(set, pauseMarks is not null && await pauseMarks.NooutSetByWilcoAsync(datacenter.Id, ct)),
            NooutQuestionSeconds = (int)Math.Max(1, settings.GetInteger(CephSettings.NooutQuestionSeconds)),
            OtherFlags = CephPauseRules.Others(set),
            Blocked = CephSetupRules.RunningCephJob(jobs.GetRecent(), datacenter.Id) is { } running
                ? string.Format(CultureInfo.CurrentCulture, Messages.Ceph_Busy, running.Title)
                : null
        };
    }

    public async Task<OperationResult> SetPauseAsync(string datacenterId, CephPauseRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var stopwatch = Stopwatch.StartNew();
        var context = new AuditContext
        {
            // The typed flag, cut: too long for the column, the audit entry of the refusal would be lost.
            EntityName = request.Flag is { } typed && TextRules.Cut(typed, 64) is var one ? (request.Pause ? $"flag {one}" : $"fin du flag {one}")
                : request.Pause ? "maintenance" : "fin de maintenance",
            Datacenter = datacenter
        };
        try
        {
            if (CephPauseRules.FlagError(request) is { } flagError)
                throw ApiException.Validation(flagError);
            // Not during a Ceph operation (maintenance, OSD, sites, Configure Ceph): it sets and removes noout itself.
            EnsureNoCephJob(datacenter);
            var (snapshot, set, _) = await ReadFlagsAsync(datacenter, ct);
            if (!snapshot.Installed)
                throw ApiException.InvalidState(snapshot.Error ?? string.Format(CultureInfo.CurrentCulture, Messages.CephPause_NotInstalled, datacenter.Name));
            // Unreadable flags: nothing is assumed (a pause "already set" cannot be guessed).
            if (snapshot.Flags is null)
                throw ApiException.InvalidState((snapshot.Unread.Count > 0 ? snapshot.Unread[0] : null) ?? Messages.Ceph_NoOnlineNode);
            // noout absent: a mark left from a pause ended elsewhere no longer means anything.
            if (pauseMarks is not null && !set.Contains("noout"))
                await pauseMarks.ClearAsync(datacenter.Id, ct);
            // End of maintenance with a noout that wilco did not set: without an answer, noout is kept.
            var asksNoout = request is { Flag: null, Pause: false }
                            && CephPauseRules.AsksNoout(set, pauseMarks is not null && await pauseMarks.NooutSetByWilcoAsync(datacenter.Id, ct));
            var keepNoout = CephPauseRules.KeepsNoout(asksNoout, request.RemoveNoout);
            var changes = CephPauseRules.Changes(set, request, keepNoout);
            if (changes.Count == 0)
                throw ApiException.InvalidState(keepNoout ? Messages.CephPause_NooutKept : CephPauseRules.NothingToDo(set, request));

            var details = CephPauseRules.Describe(changes);
            if (keepNoout)
                details += Words.Semicolon + (CephPauseRules.NooutByDefault(asksNoout, request) ? Messages.CephPause_NooutKeptDefault : Messages.CephPause_NooutKeptChosen);
            context = context with { Details = details };
            var upid = await clients.CreateWriter(datacenter, user).PutAsync("cluster/ceph/flags", CephPauseRules.Form(changes), ct);
            await audit.LogAsync(user, AuditActions.CephFlag, AuditEntityTypes.Datacenter, datacenter.Id, context with { Duration = stopwatch.Elapsed, Upid = upid });
            logger.LogInformation("Ceph de {Datacenter} : {Flags} par {User}", datacenter.Name, details, user.Email);
            await NoteNooutAsync(datacenter.Id, request, set, changes, ct);
            if (upid is null)
            {
                _ = RefreshOverviewAsync(datacenter, null);
                return new OperationResult();
            }

            var task = await tracker.TrackAsync(datacenter, upid,
                string.Format(CultureInfo.CurrentCulture,
                    request.Flag is null ? (request.Pause ? Messages.Task_CephPause : Messages.Task_CephResume) : request.Pause ? Messages.Task_CephFlagSet : Messages.Task_CephFlagUnset,
                    details), user);
            // The flags change at the end of the task: the kept view (page reloaded) is read again at that point.
            _ = RefreshOverviewAsync(datacenter, upid);
            return new OperationResult { Upid = upid, Task = task };
        }
        catch (ApiException ex)
        {
            await audit.LogAsync(user, AuditActions.CephFlag, AuditEntityTypes.Datacenter, datacenter.Id, context.Failed(ex.Message, stopwatch.Elapsed));
            throw;
        }
    }

    /// <summary>Remembers who set noout (maintenance or single flag), or forgets it when it is removed.</summary>
    private async Task NoteNooutAsync(string datacenterId, CephPauseRequest request, IReadOnlyCollection<string> set, IReadOnlyList<KeyValuePair<string, bool>> changes, CancellationToken ct)
    {
        if (pauseMarks is null)
            return;
        if (changes.Any(c => c is { Key: "noout", Value: false }))
            await pauseMarks.ClearAsync(datacenterId, ct);
        else if (request.Pause && (request.Flag is null || request.Flag == "noout"))
            await pauseMarks.RecordAsync(datacenterId, set.Contains("noout"), ct);
    }

    /// <summary>
    ///     Reads the kept Ceph view again once the task is finished (at once without a task), then the Health of the datacenter ("noout" and flags
    ///     points);
    ///     an error is logged, never thrown.
    /// </summary>
    private async Task RefreshOverviewAsync(DatacenterRecord datacenter, string? upid)
    {
        try
        {
            if (upid is not null)
                await tracker.WaitAsync(upid, CancellationToken.None);
            // Summary of the Datacenters cards (flags included): read again at the next display, not at the end of its retention delay.
            _Presence.Invalidate(datacenter.Id);
            await GetOverviewAsync(datacenter.Id, true, CancellationToken.None);
            health?.Request(datacenter.Id);
        }
        catch (Exception ex) when (ex is ApiException or InvalidOperationException or HttpRequestException)
        {
            logger.LogInformation("Vue Ceph de {Datacenter} non relue après les flags : {Message}", datacenter.Name, ex.Message);
        }
    }

    /// <summary>Cluster flags read again (GET /cluster/ceph/flags): those that are set, and the description of each.</summary>
    private async Task<(CephSnapshot Snapshot, IReadOnlySet<string> Set, IReadOnlyDictionary<string, string?> Descriptions)> ReadFlagsAsync(
        DatacenterRecord datacenter, CancellationToken ct)
    {
        var snapshot = await ReadAsync(datacenter, CephParts.Flags, ct);
        var flags = snapshot.Flags is { } json ? CephFlagsParser.FromApi(json) : [];
        var descriptions = snapshot.Flags is { } all ? CephFlagsParser.Descriptions(all) : new Dictionary<string, string?>(StringComparer.Ordinal);
        return (snapshot, flags.Select(f => f.Name).ToHashSet(StringComparer.Ordinal), descriptions);
    }

    /// <summary>Presence and summary of a datacenter, kept for the time of the cluster state (Settings).</summary>
    private Task<CephDatacenterDto> PresenceOfAsync(DatacenterRecord datacenter, CancellationToken ct) =>
        _Presence.GetOrAddAsync(datacenter.Id, TimeSpan.FromSeconds(Math.Max(1, settings.GetInteger(ProxmoxSettings.ClusterStatusCacheSeconds))),
            token => PresenceAsync(datacenter, token), ct);

    /// <summary>Presence and summary (card of the datacenter page): the status, and the pools for their copies (usable space).</summary>
    private async Task<CephDatacenterDto> PresenceAsync(DatacenterRecord datacenter, CancellationToken ct) =>
        CephOverviewBuilder.Presence(datacenter.ToRef(), await ReadAsync(datacenter, CephParts.Status | CephParts.Pools, ct));

    /// <summary>Timeout of a node for a Ceph reading (parameter): beyond it, the node is skipped or its part is "not read".</summary>
    private TimeSpan NodeLimit() => TimeSpan.FromSeconds(Math.Max(1, settings.GetInteger(CephSettings.NodeReadSeconds)));

    /// <summary>Ceph reading; an unreachable datacenter gives a view in error, not an exception.</summary>
    private async Task<CephSnapshot> ReadAsync(DatacenterRecord datacenter, CephParts parts, CancellationToken ct)
    {
        try
        {
            var nodes = await inventory.GetNodesAsync(datacenter, ct);
            // Nodes in maintenance: queried last (the same list as for the entry URL), never first during their reboot.
            var snapshot = await CephReader.ReadAsync(clients.CreateReader(datacenter), nodes, parts, cephNodes, ct, avoidance?.Current(datacenter.Id),
                NodeLimit());
            // Pool quota: read through the SSH key, only for the full view (not the presence nor the flags).
            return quotas is not null && parts == CephParts.All ? await quotas.WithQuotasAsync(datacenter, snapshot, ct) : snapshot;
        }
        catch (ApiException ex)
        {
            logger.LogInformation("Ceph de {Datacenter} illisible : {Message}", datacenter.Name, ex.Message);
            return new CephSnapshot { Error = ex.Message };
        }
    }
}
