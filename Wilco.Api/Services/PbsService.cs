using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Entities.Validation;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.LinkedModules;
using Wilco.Api.Proxmox;
using static Entities.Localization.Text;
using static Wilco.Api.Services.TolerantReads;

namespace Wilco.Api.Services;

public interface IPbsService
{
    /// <summary>View of each server: the last background read (<see cref="RefreshAllAsync" />); <paramref name="refresh" /> reads again.</summary>
    Task<IReadOnlyList<PbsOverviewDto>> GetOverviewsAsync(AppUser user, bool refresh, CancellationToken ct);

    Task<PbsOverviewDto> GetOverviewAsync(string serverId, AppUser user, bool refresh, CancellationToken ct);

    /// <summary>
    ///     Datastores of each declared server (server, name), taken from the last read kept (never an extra read when one exists);
    ///     an unreadable server yields nothing. Object selector of permissions: no per-person filter (the Permissions page is reserved for administration).
    /// </summary>
    Task<IReadOnlyList<(DatacenterRecord Server, string Datastore)>> GetDatastoreNamesAsync(CancellationToken ct);

    /// <summary>Reads the view of all servers again (scheduler); an unreachable server does not stop the others.</summary>
    Task RefreshAllAsync(CancellationToken ct);

    /// <summary>Effective permissions of the server's token and what it lacks (read again if <paramref name="refresh" />).</summary>
    Task<PbsAccessDto> GetAccessAsync(string serverId, bool refresh, CancellationToken ct);

    /// <summary>Raw groups of a namespace ("" or null: root).</summary>
    Task<IReadOnlyList<PbsGroupDto>> GetGroupsAsync(string serverId, string store, string? ns, CancellationToken ct);

    /// <summary>Content of a datastore: groups of all namespaces, matched against VMs, inconsistent owners, vzdump failures.</summary>
    Task<PbsDatastoreContentDto> GetContentAsync(string serverId, string store, bool refresh, CancellationToken ct);

    Task<IReadOnlyList<PbsSnapshotDto>> GetSnapshotsAsync(string serverId, string store, string? ns, string backupType, string backupId,
        CancellationToken ct);

    /// <summary>The same, when something is concluded from what is not in it: refused when some may be missing.</summary>
    Task<IReadOnlyList<PbsSnapshotDto>> GetAllSnapshotsAsync(string serverId, string store, string? ns, string backupType, string backupId,
        CancellationToken ct);

    Task<IReadOnlyList<TaskDto>> GetTasksAsync(string serverId, CancellationToken ct);

    /// <summary>Pending apt packages of the server, its version and its kernel (Reports › Updates).</summary>
    Task<PbsUpdatesDto> GetUpdatesAsync(string serverId, CancellationToken ct);

    /// <summary>Server history over 24 h and usage of each datastore over 30 days (PBS page, "Summary" tab).</summary>
    Task<PbsHistoryDto> GetHistoryAsync(string serverId, CancellationToken ct);

    /// <summary>PBS groups of a VM, per PBS storage of its datacenter (namespace, owner, collisions).</summary>
    Task<GuestPbsBackupsDto> GetGuestBackupsAsync(string datacenterId, int vmId, CancellationToken ct);

    /// <summary>Numbers of the "vm/N" and "ct/N" groups of the PBS that receive the datacenter's backups (read of the Content, cached); an unreadable PBS is ignored.</summary>
    Task<IReadOnlySet<int>> GetBackupGroupIdsAsync(string datacenterId, CancellationToken ct);

    /// <summary>Groups with an inconsistent owner, over all datastores written to by a known PVE storage (Health page).</summary>
    Task<IReadOnlyList<PbsOwnerFinding>> GetOwnerAlertsAsync(IReadOnlyList<PbsOverviewDto> overviews, CancellationToken ct);

    /// <summary>Groups whose last backup lost at least <paramref name="dropPercent" /> % of its size, per datastore written to.</summary>
    Task<IReadOnlyList<PbsOwnerFinding>> GetSizeDropsAsync(IReadOnlyList<PbsOverviewDto> overviews, int dropPercent, CancellationToken ct);

    Task<OperationResult> GarbageCollectAsync(string serverId, string store, AppUser user, CancellationToken ct);

    /// <summary>
    ///     Operation on groups of a datastore (content, bulk bar): delete (group or number of groups typed again, no protected
    ///     backup), verify, give back to the expected owner, protect or unprotect. Content read again, each group checked again, refusal audited;
    ///     one job, one step per group, under the server's arming.
    /// </summary>
    Task<JobDto> RunGroupsAsync(string serverId, string store, PbsGroupsRequest request, AppUser user, CancellationToken ct);

    /// <summary>Operation on one backup of a group: delete (group typed again, not protected), protect, unprotect, edit the note.</summary>
    Task RunSnapshotAsync(string serverId, string store, PbsSnapshotRequest request, AppUser user, CancellationToken ct);

    /// <summary>
    ///     Ctrl+K palette: the PBS storages of the datacenters ("pbs-demo1") and the backup groups of the last contents read (nothing
    ///     is read again on the call).
    /// </summary>
    Task<IReadOnlyList<PbsSearchItemDto>> SearchAsync(AppUser user, CancellationToken ct);

    /// <summary>
    ///     Simulation of "Prune": retentions of the active jobs of the datastore applied to the backups of each namespace
    ///     (PBS's algorithm), backups removed and estimated space reclaimed; nothing is written.
    /// </summary>
    Task<PbsPruneSimulationDto> SimulatePruneAsync(string serverId, string store, AppUser user, CancellationToken ct);

    /// <summary>"Prune": runs the scheduled prunes of the datastore right away (with their own retention), each task followed; audited.</summary>
    Task<OperationResult> PruneAsync(string serverId, string store, AppUser user, CancellationToken ct);

    /// <summary>
    ///     Runs a scheduled job (verification, prune, sync, GC) again right away: "Failed job" item of Health. Job read again,
    ///     PBS armed, audited (success and failure); a prune already running on the datastore is refused.
    /// </summary>
    Task<OperationResult> RunJobAsync(string serverId, string type, string id, AppUser user, CancellationToken ct);

    /// <summary>Deletes a group (DELETE …/groups) under the server's arming, audited (success and failure); the kept content is forgotten.</summary>
    Task DeleteGroupAsync(string serverId, string store, string ns, string backupType, string backupId, AppUser user, CancellationToken ct);

    /// <summary>
    ///     Deletes these backups of a group, one by one (each audited): those of a VM deleted along with it, never the whole group at once
    ///     (it may keep those of an earlier VM with the same number).
    /// </summary>
    Task DeleteSnapshotsAsync(string serverId, string store, string ns, string backupType, string backupId, IReadOnlyList<DateTimeOffset> times, AppUser user,
        CancellationToken ct);
    Task<OperationResult> VerifyAsync(string serverId, string store, PbsDatastoreActionRequest request, AppUser user, CancellationToken ct);

    /// <summary>PBS configuration ("Jobs" and "Datastores" tabs): jobs, remotes, datastores, disks; an unreadable part carries its reason.</summary>
    Task<PbsConfigDto> GetConfigAsync(string serverId, CancellationToken ct);

    /// <summary>Creates or edits a sync, prune or verification job: configuration read again, request revalidated, armed, audited.</summary>
    Task<OperationResult> SaveJobAsync(string serverId, PbsJobRequest request, AppUser user, CancellationToken ct);

    Task<OperationResult> DeleteJobAsync(string serverId, PbsJobKind kind, string jobId, AppUser user, CancellationToken ct);

    /// <summary>Preview of a prune job not yet saved: what it would remove on the next run, its protected ones kept; nothing is written.</summary>
    Task<PbsPruneSimulationDto> PreviewPruneJobAsync(string serverId, PbsPrunePreviewRequest request, AppUser user, CancellationToken ct);

    /// <summary>Certificate fingerprint of a remote PBS, read by wilco (pinned if this PBS is declared in wilco).</summary>
    Task<PbsRemoteFingerprintDto> ReadRemoteFingerprintAsync(string serverId, string host, int? port, CancellationToken ct);

    Task<OperationResult> AddRemoteAsync(string serverId, PbsRemoteRequest request, AppUser user, CancellationToken ct);

    /// <summary>Removes a remote, refused while a sync job uses it.</summary>
    Task<OperationResult> DeleteRemoteAsync(string serverId, string name, AppUser user, CancellationToken ct);

    /// <summary>
    ///     Sync to or from another PBS known to wilco: read account and token created on the source, remote and job on the
    ///     target; both PBS armed; refusals (same server, datastore missing, token permissions) audited before any write.
    /// </summary>
    Task<OperationResult> CreateSyncPairAsync(string serverId, PbsSyncPairRequest request, AppUser user, CancellationToken ct);

    /// <summary>Last runs of a sync job ("syncjob" tasks): duration, outcome, volume copied read from the log.</summary>
    Task<IReadOnlyList<PbsSyncRunDto>> GetSyncRunsAsync(string serverId, string jobId, CancellationToken ct);

    /// <summary>
    ///     Creates a datastore in an existing directory, or on a formatted free disk (irreversible action: disk read again, "unused" with no
    ///     partition or datastore, name typed again); a job, armed, audited.
    /// </summary>
    Task<OperationResult> CreateDatastoreAsync(string serverId, PbsDatastoreRequest request, AppUser user, CancellationToken ct);

    Task<OperationResult> CreateNamespaceAsync(string serverId, string store, PbsNamespaceRequest request, AppUser user, CancellationToken ct);
}

/// <summary>Group with an inconsistent owner in a datastore (Health page).</summary>
public sealed record PbsOwnerFinding(DatacenterDto Server, string Store, PbsGroupDto Group);

/// <summary>
///     Proxmox Backup Server: state, datastores, jobs, content. Same client, same arming veto and same task tracking
///     as the PVE datacenters (only the token format differs). What the token cannot read is stated (permission diagnosis),
///     never rendered as a zero.
/// </summary>
internal sealed partial class PbsService(
    IPbsServerRepository repository,
    IDatacenterRepository datacenters,
    IInventoryService inventory,
    IPbsWriterService writers,
    IProxmoxClientFactory clients,
    IArmingService arming,
    ITaskTracker tracker,
    IAuditService audit,
    IJobRunner jobs,
    ISettingsService settings,
    UsagePeakCache peaks,
    IAccessContext access,
    BackupListCache backupLists,
    Data.IAuditRepository auditLog,
    TimeProvider time,
    ILogger<PbsService> logger,
    IPbsScope reach,
    PbsModules modules,
    IGuestOperationsService guests,
    Proxmox.GuestCreationCache? creations = null,
    EndpointUrlRules? urls = null) : IPbsService
{
    private static readonly string[] _JobTypes = ["gc", "verify", "prune", "sync"];


    private readonly AsyncTtlCache<PbsAccessDto> _Access = new(time);
    private readonly LatestReadCache<PbsOverviewDto> _Overviews = new();
    private readonly AsyncTtlCache<PbsDatastoreContentDto> _Contents = new(time);

    /// <summary>Last content read of each datastore ("server|datastore"), with no expiry: the Ctrl+K palette searches the groups there.</summary>
    private readonly ConcurrentDictionary<string, PbsDatastoreContentDto> _LatestContents = new(StringComparer.Ordinal);

    /// <summary>History of the page: server averages over 24 h, datastore averages over 30 days.</summary>
    private static readonly Dictionary<string, string?> _HistoryDay = new() { ["timeframe"] = "day", ["cf"] = "AVERAGE" };

    private static readonly Dictionary<string, string?> _HistoryMonth = new() { ["timeframe"] = "month", ["cf"] = "AVERAGE" };

    /// <summary>Timeout of a heavy list (snapshots of a namespace: PBS reads the manifest of each one again), set in Settings.</summary>
    private TimeSpan HeavyTimeout => TimeSpan.FromSeconds(settings.GetInteger(PbsSettings.HeavyReadSeconds));

    public async Task<IReadOnlyList<PbsOverviewDto>> GetOverviewsAsync(AppUser user, bool refresh, CancellationToken ct)
    {
        // PBS scope: the servers where the person reaches something, reduced to what they reach there.
        var mine = await reach.ReachAsync(Capabilities.Pbs, ct);
        var servers = (await repository.GetAllAsync(ct)).Where(s => mine.TouchesServer(s.Id)).ToList();
        // Maxima ("max 24 h") of the datastores, CPU and RAM: read in the background, never waited for here.
        return (await Task.WhenAll(servers.Select(s => OverviewAsync(s, user, refresh, ct)))).Select(o => Within(mine, peaks.Pbs(o))).ToList();
    }

    // No filter here (Health reads it for everything): the screen reduces the view to the scope (PbsController, Within).
    public async Task<PbsOverviewDto> GetOverviewAsync(string serverId, AppUser user, bool refresh, CancellationToken ct) =>
        peaks.Pbs(await OverviewAsync(await GetServerAsync(serverId, ct), user, refresh, ct));

    public async Task<IReadOnlyList<(DatacenterRecord Server, string Datastore)>> GetDatastoreNamesAsync(CancellationToken ct)
    {
        var servers = await repository.GetAllAsync(ct);
        var read = await Task.WhenAll(servers.Select(async server =>
        {
            try
            {
                return (Server: server, Overview: (PbsOverviewDto?)await _Overviews.GetAsync(server.Id, token => ReadOverviewAsync(server, token), ct));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogInformation("Datastores de {Server} illisibles : {Message}", server.Name, ex.Message);
                return (Server: server, Overview: null);
            }
        }));
        return [.. read.Where(r => r.Overview is not null).SelectMany(r => r.Overview!.Datastores.Select(d => (r.Server, d.Name)))];
    }

    /// <summary>
    ///     View of a server reduced to the scope: without the whole server, only its reached datastores, the storages that write
    ///     to a covered namespace, and neither jobs nor token diagnosis (server settings).
    /// </summary>
    internal static PbsOverviewDto Within(PbsReach mine, PbsOverviewDto overview)
    {
        var id = overview.Server.Id;
        if (mine.CoversServer(id))
            return overview;
        return overview with
        {
            Datastores = [.. overview.Datastores.Where(d => mine.TouchesDatastore(id, d.Name))],
            Writers = [.. overview.Writers.Where(w => mine.CoversNamespace(id, w.Datastore, w.Namespace))],
            Jobs = [],
            Access = null
        };
    }

    /// <summary>
    ///     Content of a datastore reduced to the scope: groups, namespaces and storages of the covered namespaces only. Applied by
    ///     the screen (PbsController): internal reads (restore, Health, deletion of a VM) keep the whole content.
    /// </summary>
    internal static PbsDatastoreContentDto Within(PbsReach mine, string serverId, string store, PbsDatastoreContentDto content) =>
        mine.CoversDatastore(serverId, store)
            ? content
            : content with
            {
                Groups = mine.Groups(serverId, store, content.Groups),
                Namespaces = [.. content.Namespaces.Where(n => mine.CoversNamespace(serverId, store, n))],
                Writers = [.. content.Writers.Where(w => mine.CoversNamespace(serverId, store, w.Namespace))]
            };

    /// <summary>
    ///     Matched VMs that the reader does not see ("See the infrastructure"): marked out of permissions, with no link to their page, which would
    ///     say "No VM no. …".
    /// </summary>
    internal static PbsDatastoreContentDto Linkable(AccessScope infrastructure, PbsDatastoreContentDto content) =>
        infrastructure.IsEverything
            ? content
            : content with
            {
                Groups =
                [
                    .. content.Groups.Select(g => g.Match is { Kind: PbsMatchKind.Matched or PbsMatchKind.Probable, DatacenterId: { } dc, VmId: { } vmId } match
                                                  && !infrastructure.CoversGuest(dc, vmId, match.Pool)
                        ? g with { Match = match with { OutOfScope = true, Node = null, Status = null } }
                        : g)
                ]
            };

    /// <summary>Namespace outside the person's PBS scope: unknown to them.</summary>
    private async Task EnsureNamespaceAsync(string function, string serverId, string store, string? ns, CancellationToken ct)
    {
        if (!(await reach.ReachAsync(function, ct)).CoversNamespace(serverId, store, ns))
            throw ApiException.NotFound(string.Format(CultureInfo.CurrentCulture, Messages.Error_Pbs_DatastoreNotFound,
                string.IsNullOrEmpty(ns) ? store : $"{store}/{ns}", (await repository.GetAsync(serverId, ct))?.Name ?? serverId));
    }

    public async Task RefreshAllAsync(CancellationToken ct)
    {
        var servers = await repository.GetAllAsync(ct);
        _Overviews.Keep([.. servers.Select(s => s.Id)]);
        await Task.WhenAll(servers.Select(s => _Overviews.RefreshAsync(s.Id, token => ReadOverviewAsync(s, token), ct)));
    }

    /// <summary>Last read of the server (otherwise a read), with the caller's arming.</summary>
    private async Task<PbsOverviewDto> OverviewAsync(DatacenterRecord server, AppUser user, bool refresh, CancellationToken ct)
    {
        Func<CancellationToken, Task<PbsOverviewDto>> read = token => ReadOverviewAsync(server, token);
        var overview = refresh ? await _Overviews.RefreshAsync(server.Id, read, ct) : await _Overviews.GetAsync(server.Id, read, ct);
        return overview with { Server = EndpointService.ToDto(server, arming.Status(user.ArmingId, server)) with { EntryPoints = clients.EntryPoints(server) } };
    }

    public async Task<PbsAccessDto> GetAccessAsync(string serverId, bool refresh, CancellationToken ct)
    {
        var server = await GetServerAsync(serverId, ct);
        var reader = clients.CreateReader(server);
        // Same datastores as the overview (usage, list, PVE storages): same cache key, which "refresh" renews.
        var usageTask = OptionalAsync(() => reader.GetAsync<List<PbsDatastoreUsage>>("status/datastore-usage", ct: ct));
        var listTask = OptionalAsync(() => reader.GetAsync<List<PbsDatastoreListItem>>("admin/datastore", ct: ct));
        var known = (await usageTask ?? []).Select(u => u.Store)
            .Concat((await listTask ?? []).Select(l => l.Store))
            .Concat((await WritersAsync(server, false, ct)).Select(w => w.Datastore));
        return await ReadAccessAsync(server, reader, known, refresh, ct);
    }

    public async Task<IReadOnlyList<PbsGroupDto>> GetGroupsAsync(string serverId, string store, string? ns, CancellationToken ct)
    {
        Validate(PbsValidator.Datastore(store) ?? PbsValidator.Namespace(ns));
        var server = await GetServerAsync(serverId, ct);
        var (groups, isPartial) = await ReadGroupsAsync(clients.CreateReader(server), store, PbsContentRules.Namespace(ns), ct);
        // None at all reads as "no backup".
        return isPartial && groups.Count == 0 ? throw NotWhole() : groups;
    }

    /// <summary>
    ///     One read per namespace, a few at a time ("Namespaces read at once" setting): a datastore with a hundred namespaces no longer sends
    ///     a hundred reads to the PBS at once. Results in the order of the namespaces.
    /// </summary>
    private async Task<T[]> PerNamespaceAsync<T>(IReadOnlyList<string> namespaces, Func<string, Task<T>> read, CancellationToken ct)
    {
        using var gate = new SemaphoreSlim((int)Math.Max(1, settings.GetInteger(PbsSettings.NamespaceParallelism)));
        return await Task.WhenAll(namespaces.Select(async ns =>
        {
            await gate.WaitAsync(ct);
            try
            {
                return await read(ns);
            }
            finally
            {
                gate.Release();
            }
        }));
    }

    public async Task<PbsDatastoreContentDto> GetContentAsync(string serverId, string store, bool refresh, CancellationToken ct)
    {
        Validate(PbsValidator.Datastore(store));
        var server = await GetServerAsync(serverId, ct);
        // A datastore never read must exist on the PBS: a made-up name leaves nothing in memory (token that sees no datastore:
        // the read will say "limited access").
        if (!_LatestContents.ContainsKey($"{server.Id}|{store}")
            && await OptionalAsync(() => VisibleStoresAsync(clients.CreateReader(server), ct)) is { Count: > 0 } visible && !visible.Contains(store))
            throw ApiException.NotFound(string.Format(CultureInfo.CurrentCulture, Messages.Error_Pbs_DatastoreNotFound, store, server.Name));
        var key = $"{server.Id}|{server.UpdatedAt.UtcTicks}|{store}";
        if (refresh)
            _Contents.Invalidate(key);
        var ttl = TimeSpan.FromSeconds(settings.GetInteger(PbsSettings.ContentCacheSeconds));
        // Key dated by the server: those of a modified or deleted server are forgotten once expired.
        _Contents.Sweep();
        var content = await _Contents.GetOrAddAsync(key, ttl, token => ReadContentAsync(server, store, refresh, token), ct);
        _LatestContents[$"{server.Id}|{store}"] = content;
        return content;
    }

    public Task<IReadOnlyList<PbsSnapshotDto>> GetSnapshotsAsync(string serverId, string store, string? ns, string backupType, string backupId,
        CancellationToken ct) => GetSnapshotsAsync(serverId, store, ns, backupType, backupId, false, ct);

    public Task<IReadOnlyList<PbsSnapshotDto>> GetAllSnapshotsAsync(string serverId, string store, string? ns, string backupType, string backupId,
        CancellationToken ct) => GetSnapshotsAsync(serverId, store, ns, backupType, backupId, true, ct);

    private async Task<IReadOnlyList<PbsSnapshotDto>> GetSnapshotsAsync(string serverId, string store, string? ns, string backupType, string backupId, bool isAll,
        CancellationToken ct)
    {
        Validate(PbsValidator.Group(store, ns, backupType, backupId));
        var server = await GetServerAsync(serverId, ct);
        List<PbsSnapshot> snapshots;
        try
        {
            (snapshots, var isPartial) = await SnapshotsAsync(clients.CreateReader(server), store, GroupQuery(ns, backupType, backupId), ct);
            // None at all reads as "no backup".
            if (isPartial && (isAll || snapshots.Count == 0))
                throw NotWhole();
        }
        catch (ProxmoxApiException ex) when (ex.ProxmoxStatus == StatusCodes.Status400BadRequest)
        {
            // Unknown datastore or namespace: PBS answers "Bad Request" without further detail (an empty group returns an empty list).
            throw ApiException.NotFound(F(Messages.Pbs_SnapshotsUnreadable, store, $"{backupType}/{backupId}"));
        }

        return snapshots
            .Select(s => new PbsSnapshotDto
            {
                BackupType = s.BackupType,
                BackupId = s.BackupId,
                Time = PbsUnixTime.FromSeconds(s.BackupTime),
                Size = s.Size ?? 0,
                Protected = s.Protected == true,
                Comment = s.Comment,
                Verification = VerificationState(s.Verification),
                Owner = s.Owner,
                Namespace = PbsContentRules.Namespace(ns),
                Encrypted = PbsEncryptionRules.SnapshotEncrypted(s.Fingerprint, s.Files?.Select(f => f.CryptMode))
            })
            .OrderByDescending(s => s.Time)
            .ToList();
    }

    /// <summary>
    ///     Server updates: pending packages (GET /nodes/localhost/apt/update, Sys.Audit), version and running kernel (server
    ///     status). A refused or unreadable list gives its reason, without making the page fail.
    /// </summary>
    public async Task<PbsUpdatesDto> GetUpdatesAsync(string serverId, CancellationToken ct)
    {
        var server = await GetServerAsync(serverId, ct);
        var reader = clients.CreateReader(server);
        var versionTask = OptionalAsync(() => reader.GetAsync<PveVersion>("version", ct: ct));
        var statusTask = ReadNodeStatusAsync(server, reader, ct);
        List<PveAptPackage>? packages = null;
        string? error = null;
        try
        {
            packages = await reader.GetAsync<List<PveAptPackage>>("nodes/localhost/apt/update", ct: ct);
        }
        catch (ApiException ex)
        {
            error = ex.Message;
        }

        var version = await versionTask;
        var status = await statusTask;
        return PbsUpdates.From(server.ToRef(), version?.Version, packages, error, PbsUpdates.RunningKernel(status));
    }

    public async Task<PbsHistoryDto> GetHistoryAsync(string serverId, CancellationToken ct)
    {
        var server = await GetServerAsync(serverId, ct);
        var reader = clients.CreateReader(server);
        var nodeTask = ReadNodeHistoryAsync(reader, ct);
        var stores = (await OptionalAsync(() => reader.GetAsync<List<PbsDatastoreUsage>>("status/datastore-usage", ct: ct)) ?? []).Where(s => s.Total is > 0).ToList();
        string Path(PbsDatastoreUsage s) => $"admin/datastore/{Uri.EscapeDataString(s.Store)}/rrd";
        // Disk: the throughput of the datastores (where the backups go), not that of the PBS system disk (nodes/localhost/rrd).
        var dayTasks = stores.Select(s => OptionalAsync(() => reader.GetAsync<List<PbsRrdPoint>>(Path(s), _HistoryDay, ct))).ToList();
        var storeTasks = stores.Select(async s => new PbsStoreHistoryDto
        {
            Store = s.Store,
            Points = [.. (await OptionalAsync(() => reader.GetAsync<List<PbsRrdPoint>>(Path(s), _HistoryMonth, ct)) ?? [])
                .Select(p => new PbsUsagePointDto(PbsUnixTime.FromSeconds(p.Time), p.Used, p.Total))]
        }).ToList();
        var (node, error) = await nodeTask;
        var io = (await Task.WhenAll(dayTasks)).OfType<List<PbsRrdPoint>>().SelectMany(points => points)
            .GroupBy(p => p.Time).ToDictionary(g => g.Key, g => (Read: Sum(g.Select(p => p.ReadBytes)), Write: Sum(g.Select(p => p.WriteBytes))));
        return new PbsHistoryDto
        {
            Readable = node is not null,
            Error = error,
            Points = [.. (node ?? []).Select(p => new PbsLoadPointDto
            {
                Time = PbsUnixTime.FromSeconds(p.Time), Cpu = p.Cpu, MemUsed = p.MemUsed, MemTotal = p.MemTotal, NetIn = p.Netin, NetOut = p.Netout,
                DiskRead = io.TryGetValue(p.Time, out var d) ? d.Read : null, DiskWrite = io.TryGetValue(p.Time, out var w) ? w.Write : null
            })],
            Stores = [.. (await Task.WhenAll(storeTasks)).OrderBy(s => s.Store, StringComparer.Ordinal)]
        };
    }

    /// <summary>Server history over 24 h; null and the reason if unreadable (Sys.Audit permission missing, or server unreachable).</summary>
    private static async Task<(List<PbsRrdPoint>? Points, string? Error)> ReadNodeHistoryAsync(ProxmoxClient reader, CancellationToken ct)
    {
        try
        {
            return (await reader.GetAsync<List<PbsRrdPoint>>("nodes/localhost/rrd", _HistoryDay, ct), null);
        }
        catch (ProxmoxApiException ex) when (ex.ProxmoxStatus == 403)
        {
            return (null, Messages.Pbs_History_Denied);
        }
        catch (ApiException ex)
        {
            return (null, ex.Message);
        }
    }

    private static double? Sum(IEnumerable<double?> values)
    {
        var known = values.OfType<double>().ToList();
        return known.Count > 0 ? known.Sum() : null;
    }

    public Task<IReadOnlyList<TaskDto>> GetTasksAsync(string serverId, CancellationToken ct) => ReadTasksAsync(serverId, false, ct);

    /// <summary>
    ///     Running tasks only (running=1): a prune or a GC started before the last N tasks (night of backups) is still seen, which the
    ///     limited list of recent tasks would miss.
    /// </summary>
    private Task<IReadOnlyList<TaskDto>> GetRunningTasksAsync(string serverId, CancellationToken ct) => ReadTasksAsync(serverId, true, ct);

    private async Task<IReadOnlyList<TaskDto>> ReadTasksAsync(string serverId, bool running, CancellationToken ct)
    {
        var server = await GetServerAsync(serverId, ct);
        // Running: the largest list allowed (even truncated at the setting, an old prune would fall behind running backups).
        var limit = (running ? (long)(PbsSettings.TaskCount.Max ?? 2000) : settings.GetInteger(PbsSettings.TaskCount)).ToString(CultureInfo.InvariantCulture);
        var query = new Dictionary<string, string?> { ["limit"] = limit };
        if (running)
            query["running"] = "1";
        var tasks = await clients.CreateReader(server).GetAsync<List<PbsTaskListItem>>("nodes/localhost/tasks", query, ct);
        return tasks
            .Where(t => t.Upid is not null)
            .Select(t => ToTaskDto(server, t))
            .OrderByDescending(t => t.StartedAt)
            .ToList();
    }

    /// <summary>Task of a PBS server (GET /nodes/localhost/tasks), also kept by the task archive.</summary>
    internal static TaskDto ToTaskDto(DatacenterRecord server, PbsTaskListItem t) => new()
    {
        Upid = t.Upid!,
        DatacenterId = server.Id,
        DatacenterName = server.Name,
        EndpointKind = EndpointKind.Pbs,
        Node = t.Node ?? "localhost",
        Type = t.WorkerType ?? "",
        TargetId = t.WorkerId,
        ProxmoxUser = t.User ?? "",
        StartedAt = PbsUnixTime.FromSeconds(t.StartTime ?? 0),
        EndedAt = t.EndTime is > 0 ? PbsUnixTime.FromSeconds(t.EndTime.Value) : null,
        State = TaskStateMapper.FromListStatus(t.Status, t.EndTime, t.WorkerType),
        ExitStatus = t.Status
    };

    public async Task<IReadOnlySet<int>> GetBackupGroupIdsAsync(string datacenterId, CancellationToken ct)
    {
        var ids = new HashSet<int>();
        try
        {
            var set = await writers.GetWritersAsync(false, ct);
            var own = set.Writers.Where(w => w.Dto.DatacenterId == datacenterId).ToList();
            if (own.Count == 0)
                return ids;
            var servers = await repository.GetAllAsync(ct);
            foreach (var source in own)
            {
                var w = source.Dto;
                // The same PBS can be declared twice (two tokens): the first one that can read the datastore wins.
                foreach (var server in servers.Where(s => PbsWriterMatcher.Matches(s, w.Server, source.Port, source.Fingerprint)))
                {
                    try
                    {
                        ids.UnionWith(PbsContentRules.GuestIds((await GetContentAsync(server.Id, w.Datastore, false, ct)).Groups, w.Namespace));
                        break;
                    }
                    catch (ApiException ex)
                    {
                        logger.LogInformation("Groupes de {Server}/{Store} illisibles : {Message}", server.Name, w.Datastore, ex.Message);
                    }
                }
            }
        }
        catch (ApiException ex)
        {
            logger.LogInformation("Stockages PBS des datacenters illisibles : {Message}", ex.Message);
        }

        return ids;
    }

    public async Task<GuestPbsBackupsDto> GetGuestBackupsAsync(string datacenterId, int vmId, CancellationToken ct)
    {
        var context = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        var guest = context.Guest;
        // PBS over everything does not give the view of VMs: only those the person sees.
        if (!access.Scope(Capabilities.Infrastructure).CoversGuest(context.Datacenter.Id, guest.VmId, guest.Pool))
            throw ApiException.NotFound(F(Messages.Error_Guest_NotFound, vmId, context.Datacenter.Name));
        var set = await writers.GetWritersAsync(false, ct);
        var own = set.Writers.Where(w => w.Dto.DatacenterId == context.Datacenter.Id).ToList();
        var warnings = set.WarningsFor(own).ToList();
        if (own.Count == 0)
            return new GuestPbsBackupsDto { Warnings = warnings };

        var servers = await repository.GetAllAsync(ct);
        // PBS scope: only the storages that write to a covered namespace.
        var mine = await reach.ReachAsync(Capabilities.Pbs, ct);
        own = [.. own.Where(source => servers.Any(s => PbsWriterMatcher.Matches(s, source.Dto.Server, source.Port, source.Fingerprint)
                                                      && mine.CoversNamespace(s.Id, source.Dto.Datastore, source.Dto.Namespace)))];
        if (own.Count == 0)
            return new GuestPbsBackupsDto { Warnings = warnings };
        var type = guest.Type == GuestType.Lxc ? "ct" : "vm";
        var id = guest.VmId.ToString(CultureInfo.InvariantCulture);
        // Backups of a previous VM with the same number: in the group, but neither counted nor dated as those of this VM.
        var created = await GuestCreationReader.ReadAsync(clients.CreateReader(context.Datacenter), context, auditLog, settings, ct);
        var groups = await Task.WhenAll(own.Select(async source =>
        {
            var w = source.Dto;
            // The same PBS can be declared twice (two tokens): the first one that can read the group wins.
            var candidates = servers.Where(s => PbsWriterMatcher.Matches(s, w.Server, source.Port, source.Fingerprint)).ToList();
            var dto = new GuestPbsGroupDto
            {
                Storage = w.Storage, Datastore = w.Datastore, Namespace = w.Namespace, Username = w.Username, Group = $"{type}/{id}",
                Collisions = await CollisionsAsync(set, source, candidates.FirstOrDefault(), guest, ct),
                SharedWith = set.SharedWith(source)
            };
            if (candidates.Count == 0)
                return dto with { Error = F(Messages.Pbs_Guest_ServerUnknown, w.Server, w.Storage) };

            string? error = null;
            foreach (var server in candidates)
            {
                try
                {
                    // Their count, the last one and those deleted with the VM are drawn from it.
                    var snapshots = await AllSnapshotsAsync(clients.CreateReader(server), w.Datastore, GroupQuery(w.Namespace, type, id), ct);
                    var owner = snapshots.Select(s => s.Owner).FirstOrDefault(o => !string.IsNullOrEmpty(o));
                    var (host, port) = RepositoryServer(server, w);
                    var alert = owner is not null && w.Username is { Length: > 0 } user && !w.Disabled && !PbsContentRules.OwnerAccepts(owner, user)
                        ? new PbsOwnerAlertDto
                        {
                            Owner = owner, ExpectedOwner = user, Storage = w.Storage, DatacenterId = w.DatacenterId, DatacenterName = w.DatacenterName,
                            ChangeOwnerCommand = PbsContentRules.ChangeOwnerCommand(dto.Group, user, w.Namespace, host, w.Datastore, port)
                        }
                        : null;
                    // Same number in another datacenter of this space, or group of another one's account: the command is not offered.
                    if (alert is not null)
                        alert = alert.WithContested(dto.Collisions.Count > 0
                            ? F(Messages.Pbs_Owner_Contested, dto.Group, ObjectList.Block(dto.Collisions))
                            : set.MayWrite(w.DatacenterId, w.Storage) is { Count: > 0 } maybe
                            ? F(Messages.Pbs_Owner_Contested, dto.Group, ObjectList.Block(maybe))
                            : PbsContentRules.Contested(type, id, w.Namespace, owner!, w.DatacenterId, new PbsGuestMatchDto { Kind = PbsMatchKind.Matched },
                                [.. set.For(server).Where(x => x.Datastore == w.Datastore)]));
                    var margin = TimeSpan.FromSeconds(settings.GetInteger(PbsSettings.EarlierGuestMarginSeconds));
                    var mine = snapshots.Where(s => GuestCreationRules.Ownership(PbsUnixTime.FromSeconds(s.BackupTime), created, margin) != BackupOwnership.Earlier).ToList();
                    // Deleted with the VM: one by one, only those proven to be its own (never the whole group at once).
                    var deletable = GuestCreationRules.Deletable(snapshots.Select(s => (PbsUnixTime.FromSeconds(s.BackupTime), s.Protected == true)),
                        created, margin, dto.Collisions.Count > 0 || dto.SharedWith.Count > 0);
                    return dto with
                    {
                        ServerId = server.Id, ServerName = server.Name, Exists = snapshots.Count > 0, Owner = owner, Count = mine.Count,
                        EarlierCount = snapshots.Count - mine.Count, CreationUnknown = created.Unknown, Deletable = deletable,
                        LastBackup = mine.Count == 0 ? null : PbsUnixTime.FromSeconds(mine.Max(s => s.BackupTime)),
                        OwnerAlert = alert
                    };
                }
                catch (ApiException ex)
                {
                    logger.LogInformation("Groupe {Group} de {Server}/{Store} illisible : {Message}", dto.Group, server.Name, w.Datastore, ex.Message);
                    error ??= ex.Message;
                }
            }

            return dto with { ServerId = candidates[0].Id, ServerName = candidates[0].Name, Error = error };
        }));

        return new GuestPbsBackupsDto { Groups = groups, Warnings = warnings };
    }

    public Task<IReadOnlyList<PbsOwnerFinding>> GetOwnerAlertsAsync(IReadOnlyList<PbsOverviewDto> overviews, CancellationToken ct) =>
        FindingsAsync(overviews, g => g.OwnerAlert is not null, ct);

    public Task<IReadOnlyList<PbsOwnerFinding>> GetSizeDropsAsync(IReadOnlyList<PbsOverviewDto> overviews, int dropPercent, CancellationToken ct) =>
        FindingsAsync(overviews, g => PbsContentRules.SizeDrop(g.LastSize, g.PreviousSize, dropPercent) is not null, ct);

    /// <summary>Groups retained for the Health page, in the datastores where a datacenter writes; unreadable content is skipped (logged).</summary>
    private async Task<IReadOnlyList<PbsOwnerFinding>> FindingsAsync(IReadOnlyList<PbsOverviewDto> overviews, Func<PbsGroupDto, bool> kept, CancellationToken ct)
    {
        var findings = new List<PbsOwnerFinding>();
        foreach (var overview in overviews.Where(o => o.Reachable))
        {
            foreach (var store in overview.Writers.Select(w => w.Datastore).Distinct(StringComparer.Ordinal)
                         .Where(s => overview.Datastores.Any(d => d.Name == s)))
            {
                try
                {
                    var content = await GetContentAsync(overview.Server.Id, store, false, ct);
                    findings.AddRange(content.Groups.Where(kept).Select(g => new PbsOwnerFinding(overview.Server, store, g)));
                }
                catch (ApiException ex)
                {
                    logger.LogInformation("Contenu de {Server}/{Store} illisible pour la page Santé : {Message}", overview.Server.Name, store, ex.Message);
                }
            }
        }

        return findings;
    }

    public Task<OperationResult> GarbageCollectAsync(string serverId, string store, AppUser user, CancellationToken ct) =>
        GarbageCollectAsync(serverId, store, user, CleanOrder(store), ct);

    private static PbsOrder.Asked CleanOrder(string store) => new("datastore.clean", new { store });

    private Task<OperationResult> GarbageCollectAsync(string serverId, string store, AppUser user, PbsOrder? order, CancellationToken ct) =>
        ExecuteAsync(serverId, store, user, AuditActions.PbsGarbageCollect, Messages.Task_PbsGc, null, order, async (client, path) =>
        {
            try
            {
                return await client.PostAsync($"{path}/gc", ct: ct);
            }
            catch (ProxmoxApiException ex) when (IsAlreadyRunning(ex))
            {
                // Garbage collection already running (scheduled, or started elsewhere): not an error, that one is followed instead. Tasks unreadable at
                // this moment: still not an error (the garbage collection is running), just no task to follow.
                return (await OptionalAsync(() => GetRunningTasksAsync(serverId, ct)))
                    ?.FirstOrDefault(t => t is { State: TaskState.Running, Type: "garbage_collection" } && t.TargetId == store)?.Upid;
            }
        }, ct);

    /// <summary>"garbage collection already running": PBS refuses a second GC on the same datastore.</summary>
    private static bool IsAlreadyRunning(ApiException ex) =>
        $"{ex.Message} {ex.TechnicalDetails}".Contains("already running", StringComparison.OrdinalIgnoreCase);

    public Task<OperationResult> VerifyAsync(string serverId, string store, PbsDatastoreActionRequest request, AppUser user, CancellationToken ct) =>
        ExecuteAsync(serverId, store, user, AuditActions.PbsVerify, Messages.Task_PbsVerify, $"ignore-verified={request.IgnoreVerified}",
            new PbsOrder.Asked("datastore.verify", new Dictionary<string, object?> { ["store"] = store, ["ignore-verified"] = request.IgnoreVerified }),
            (client, path) => client.PostAsync($"{path}/verify",
                new Dictionary<string, string?> { ["ignore-verified"] = request.IgnoreVerified ? "true" : "false" }, ct), ct);

    public async Task DeleteSnapshotsAsync(string serverId, string store, string ns, string backupType, string backupId, IReadOnlyList<DateTimeOffset> times,
        AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(times);
        Validate(PbsValidator.Group(store, ns, backupType, backupId));
        var server = await GetServerAsync(serverId, ct);
        var where = string.IsNullOrEmpty(ns) ? store : $"{store}/{ns}";
        // Backups that refused to go, each with its reason: the others are deleted all the same, those are named at the end.
        var left = new List<string>();
        // Deleted with their VM by its job: each backup is an operation of its own on the PBS, under its own number, never that of the VM.
        OperationScope.Current = null;
        try
        {
            // Not during a prune of the datastore, which walks through these directories (same rule as for a group).
            await WaitForPruneAsync(server, store, ct);
            var present = await PresentAsync();
            foreach (var time in times)
            {
                // Already gone (retry, or deleted elsewhere): nothing to do again.
                if (present is not null && !present.Contains(time.ToUnixTimeSeconds()))
                    continue;
                var label = PbsOperationRules.SnapshotLabel(backupType, backupId, time);
                var context = new AuditContext { EntityName = $"{server.Name}/{where}", Datacenter = server, Detail = label };
                var stopwatch = Stopwatch.StartNew();
                OperationScope.Direct = new DirectNumbers();
                try
                {
                    if (await OpenReaderAsync(server.Id, store, ns, backupType, backupId, time.ToUnixTimeSeconds(), label, ct) is { } readerOpen)
                        throw readerOpen;
                    var order = new PbsOrder.Asked("backup.delete", new { store, @namespace = ns, kind = backupType, id = backupId, time = time.ToUnixTimeSeconds() });
                    await modules.WriteAsync(user, server, order, () => clients.CreateWriter(server, user).DeleteAsync(DatastorePath(store) + "/snapshots",
                        NsQuery(ns, new Dictionary<string, string?>
                        {
                            ["backup-type"] = backupType, ["backup-id"] = backupId, ["backup-time"] = time.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture)
                        }), ct), ct);
                    await audit.LogAsync(user, AuditActions.PbsSnapshotDelete, AuditEntityTypes.PbsServer, server.Id, context with { Duration = stopwatch.Elapsed });
                }
                catch (ApiException ex)
                {
                    await audit.LogAsync(user, AuditActions.PbsSnapshotDelete, AuditEntityTypes.PbsServer, server.Id, context.Failed(ex.Message, stopwatch.Elapsed));
                    // Read again: gone in spite of the refusal (deleted elsewhere, answer lost), or the server no longer answers and the rest is not tried.
                    present = await PresentAsync();
                    if (present is null)
                        throw;
                    if (present.Contains(time.ToUnixTimeSeconds()))
                        left.Add($"{label} : {ex.Message}");
                }
            }
        }
        finally
        {
            backupLists.InvalidateAll();
            ForgetContent(server, store);
        }

        if (left.Count > 0)
            throw ApiException.InvalidState(F(Words.Of(left.Count, Messages.Pbs_SnapshotsLeft_One, Messages.Pbs_SnapshotsLeft_Many), left.Count, where, ObjectList.Block(left)));

        // Backups of the group still on PBS; null: unreadable. Some may be missing: one that is not there may still be, nothing (more) is deleted.
        async Task<HashSet<long>?> PresentAsync()
        {
            List<PbsSnapshot> snapshots;
            bool isPartial;
            try
            {
                (snapshots, isPartial) = await SnapshotsAsync(clients.CreateReader(server), store, GroupQuery(ns, backupType, backupId), ct);
            }
            catch (ApiException)
            {
                return null;
            }

            return isPartial ? throw NotWhole() : snapshots.Select(s => s.BackupTime).ToHashSet();
        }
    }

    public Task DeleteGroupAsync(string serverId, string store, string ns, string backupType, string backupId, AppUser user, CancellationToken ct) =>
        DeleteGroupAsync(serverId, store, ns, backupType, backupId, user, null, ct);

    // order: the same for the module of this PBS, prepared with the backups that were shown.
    private async Task DeleteGroupAsync(string serverId, string store, string ns, string backupType, string backupId, AppUser user, PbsOrder? order, CancellationToken ct)
    {
        Validate(PbsValidator.Group(store, ns, backupType, backupId));
        var server = await GetServerAsync(serverId, ct);
        var group = $"{backupType}/{backupId}";
        var where = string.IsNullOrEmpty(ns) ? store : $"{store}/{ns}";
        var context = new AuditContext { EntityName = $"{server.Name}/{where}", Datacenter = server, Detail = group };
        var stopwatch = Stopwatch.StartNew();
        try
        {
            await modules.WriteAsync(user, server, order, () => clients.CreateWriter(server, user).DeleteAsync(DatastorePath(store) + "/groups",
                NsQuery(ns, new Dictionary<string, string?> { ["backup-type"] = backupType, ["backup-id"] = backupId }), ct), ct);
            await audit.LogAsync(user, AuditActions.PbsGroupDelete, AuditEntityTypes.PbsServer, server.Id, context with { Duration = stopwatch.Elapsed });
        }
        catch (ApiException ex)
        {
            await audit.LogAsync(user, AuditActions.PbsGroupDelete, AuditEntityTypes.PbsServer, server.Id,
                context.Failed(ex.Message, stopwatch.Elapsed));
            throw;
        }
        finally
        {
            backupLists.InvalidateAll();
            ForgetContent(server, store);
        }
    }

    // ------------------------------------------------------------------------------------------------

    /// <summary>One write on a datastore that exists, under the arming, audited; its task is followed.</summary>
    // order: the same for the module of this PBS, see PbsModules.WriteAsync.
    private async Task<OperationResult> ExecuteAsync(string serverId, string store, AppUser user, string action, string descriptionFormat,
        string? details, PbsOrder? order, Func<ProxmoxClient, string, Task<string?>> operation, CancellationToken ct)
    {
        var server = await GetServerAsync(serverId, ct);
        if (PbsValidator.Datastore(store) is not null || !(await VisibleStoresAsync(clients.CreateReader(server), ct)).Contains(store))
            throw ApiException.NotFound(F(Messages.Error_Pbs_DatastoreNotFound, store, server.Name));

        var stopwatch = Stopwatch.StartNew();
        var context = new AuditContext { EntityName = $"{server.Name}/{store}", Datacenter = server, Details = details };
        try
        {
            var upid = await modules.WriteAsync(user, server, order, () => operation(clients.CreateWriter(server, user), DatastorePath(store)), ct);
            // A prune or a garbage collection removes backups that the PBS storages of the datacenters list.
            backupLists.InvalidateAll();
            await audit.LogAsync(user, action, AuditEntityTypes.PbsServer, server.Id, context with { Duration = stopwatch.Elapsed, Upid = upid });
            if (upid is null || !upid.StartsWith("UPID:", StringComparison.Ordinal))
                return new OperationResult();
            var description = F(descriptionFormat, store);
            return new OperationResult { Upid = upid, Task = await tracker.TrackAsync(server, upid, description, user) };
        }
        catch (ApiException ex) when (!ModuleOrders.IsToSign(ex))
        {
            await audit.LogAsync(user, action, AuditEntityTypes.PbsServer, server.Id,
                context.Failed(ex.Message, stopwatch.Elapsed));
            throw;
        }
    }

    /// <summary>Datastores the token sees (list of datastores, otherwise usage).</summary>
    private static async Task<HashSet<string>> VisibleStoresAsync(ProxmoxClient reader, CancellationToken ct)
    {
        var list = await OptionalAsync(() => reader.GetAsync<List<PbsDatastoreListItem>>("admin/datastore", ct: ct));
        var names = list?.Select(d => d.Store) ?? (await reader.GetAsync<List<PbsDatastoreUsage>>("status/datastore-usage", ct: ct)).Select(u => u.Store);
        return names.ToHashSet(StringComparer.Ordinal);
    }

    private async Task<DatacenterRecord> GetServerAsync(string serverId, CancellationToken ct) =>
        await repository.GetAsync(serverId, ct)
        ?? throw ApiException.NotFound(F(Messages.Error_Pbs_NotFound, serverId));

    /// <summary>Backups of a namespace or of a group, and whether some may be missing: a page shows them, nothing is concluded from the others.</summary>
    private Task<(List<PbsSnapshot> List, bool IsPartial)> SnapshotsAsync(ProxmoxClient reader, string store, IReadOnlyDictionary<string, string?> query,
        CancellationToken ct) => reader.GetListAsync<List<PbsSnapshot>>(DatastorePath(store) + "/snapshots", query, HeavyTimeout, ct);

    /// <summary>The same, where something is concluded from them or deleted: refused when some may be missing.</summary>
    private async Task<List<PbsSnapshot>> AllSnapshotsAsync(ProxmoxClient reader, string store, IReadOnlyDictionary<string, string?> query, CancellationToken ct) =>
        await SnapshotsAsync(reader, store, query, ct) is { IsPartial: false } all ? all.List : throw NotWhole();

    private static ApiException NotWhole() => ApiException.InvalidState(Messages.PbsOps_GroupNotWhole);

    private static Dictionary<string, string?> GroupQuery(string? ns, string backupType, string backupId) =>
        NsQuery(ns, new Dictionary<string, string?> { ["backup-type"] = backupType, ["backup-id"] = backupId });

    private static string DatastorePath(string store) => $"admin/datastore/{Uri.EscapeDataString(store)}";

    /// <summary>"ns" parameter of a read (omitted for the root, which old versions do not know).</summary>
    private static Dictionary<string, string?> NsQuery(string? ns, Dictionary<string, string?>? query = null)
    {
        query ??= new Dictionary<string, string?>();
        if (PbsContentRules.Namespace(ns) is { Length: > 0 } name)
            query["ns"] = name;
        return query;
    }

    private static string? VerificationState(JsonElement? verification) =>
        verification is { ValueKind: JsonValueKind.Object } v && v.TryGetProperty("state", out var state) ? PveJson.Text(state) : null;

    private static void Validate(string? error)
    {
        if (error is not null)
            throw ApiException.Validation(error);
    }
}
