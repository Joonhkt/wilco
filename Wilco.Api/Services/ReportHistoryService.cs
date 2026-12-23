using System.Text.Json;
using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Data;

namespace Wilco.Api.Services;

/// <summary>
///     Reports in the database ("for everything in Reports, you must write it to the database every time"): each run of a
///     report (background or on demand) is written in the background, one after the other, never slowing a page; a write failure is logged and
///     shown by Health. Reads filter each row by its datacenter, like the live report.
/// </summary>
public interface IReportHistory
{
    /// <summary>Vulnerabilities of the VMs analyzed in this run (all, without permission filter): run per datacenter and tracking of each
    /// vulnerability.</summary>
    void RecordVulnerabilities(DateTimeOffset started, IReadOnlyList<(GuestRefDto Guest, GuestSoftwareDto Analysis)> analyzed);

    /// <summary>Reading of backups (all datacenters): coverage of each VM for the day and run per datacenter.</summary>
    void RecordBackups(BackupsReportInput input, DateTimeOffset started, int noBackupHours);

    /// <summary>One run of a report on a datacenter: counters, rows, report snapshot (immediate display after a restart).</summary>
    void RecordRun(ReportRunWrite run);

    /// <summary>Last successful snapshot of each datacenter for a report, with the time of its last run.</summary>
    Task<IReadOnlyList<(string DatacenterId, string Snapshot, DateTimeOffset At)>> LatestSnapshotsAsync(ReportHistoryKind kind, CancellationToken ct);

    /// <summary>Runs of a report on the datacenters read by the caller, most recent first.</summary>
    Task<IReadOnlyList<ReportRunDto>> GetRunsAsync(ReportHistoryKind kind, Func<string, bool> readsDatacenter, CancellationToken ct);

    /// <summary>A run and its rows; null: unknown or datacenter not read by the caller.</summary>
    Task<ReportRunDetailDto?> GetRunAsync(long id, Func<string, bool> readsDatacenter, CancellationToken ct);

    /// <summary>
    ///     Open vulnerabilities (first seen on) and recently fixed ones, on the datacenters read by the caller and, elsewhere, on their own VMs only
    ///     (<paramref name="guests" />: numbers of their VMs per datacenter of which they only read a part).
    /// </summary>
    Task<VulnerabilityHistoryDto> GetVulnerabilityHistoryAsync(Func<string, bool> readsDatacenter, IReadOnlyDictionary<string, HashSet<int>> guests,
        CancellationToken ct);

    /// <summary>Last write failure (time, reason), null: the last write succeeded.</summary>
    (DateTimeOffset At, string Error)? LastFailure { get; }

    /// <summary>Waits for the queued writes to end (tests).</summary>
    Task FlushAsync();
}

/// <summary>A run to write.</summary>
public sealed record ReportRunWrite(ReportHistoryKind Kind, string DatacenterId, string DatacenterName, DateTimeOffset StartedAt, DateTimeOffset EndedAt,
    ReportRunStatus Status, IReadOnlyDictionary<string, int> Counters, string? Snapshot = null, string? Error = null, IReadOnlyList<ReportRunItemDto>? Items = null);

internal sealed class ReportHistoryService(
    IDbContextFactory<WilcoDbContext> contexts,
    IDatacenterRepository datacenters,
    ISettingsService settings,
    TimeProvider time,
    ILogger<ReportHistoryService> logger) : IReportHistory
{
    /// <summary>Rows per command of a bulk update (PostgreSQL parameter limits).</summary>
    private const int Chunk = 2000;

    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly SerialWork _Writes = new();
    private Task _Last = Task.CompletedTask;
    private DateTimeOffset? _PurgedAt;
    private volatile Failure? _Failure;

    public (DateTimeOffset At, string Error)? LastFailure => _Failure is { } f ? (f.At, f.Error) : null;

    public Task FlushAsync() => _Last;

    public void RecordVulnerabilities(DateTimeOffset started, IReadOnlyList<(GuestRefDto Guest, GuestSoftwareDto Analysis)> analyzed)
    {
        ArgumentNullException.ThrowIfNull(analyzed);
        var ended = time.GetUtcNow();
        var findings = analyzed.Select(a => (a.Guest, a.Analysis, Findings: ReportHistoryRules.Findings(a.Analysis))).ToList();
        Enqueue("failles", async ct =>
        {
            await WriteFindingsAsync(findings.SelectMany(f => f.Findings).ToList(), findings.Select(f => (f.Guest.DatacenterId, f.Guest.VmId)).ToHashSet(), ended, ct);
            // Reading of software without a datacenter name: that of the registry.
            var names = (await datacenters.GetAllAsync(ct)).ToDictionary(d => d.Id, d => d.Name, StringComparer.Ordinal);
            foreach (var dc in findings.GroupBy(f => f.Guest.DatacenterId, StringComparer.Ordinal))
            {
                var all = dc.SelectMany(f => f.Findings).ToList();
                var items = dc.Select(f =>
                {
                    var state = ReportHistoryRules.VulnerabilityState(f.Analysis, f.Findings);
                    return new ReportRunItemDto
                    {
                        Key = f.Guest.Node is null ? f.Guest.VmId.ToString(System.Globalization.CultureInfo.InvariantCulture) : "node/" + f.Guest.Node, Name = f.Guest.Name,
                        State = state, Count = state == ReportHistoryRules.UnreadState ? null : f.Findings.Count,
                        Reason = state == ReportHistoryRules.UnreadState ? f.Analysis.Notice : null
                    };
                }).ToList();
                // Like the report: "VMs read" = the VMs only (the nodes read have their rows, counted separately).
                var vms = items.Count(i => !i.Key.StartsWith("node/", StringComparison.Ordinal));
                await WriteRunAsync(new ReportRunWrite(ReportHistoryKind.Vulnerabilities, dc.Key, names.GetValueOrDefault(dc.Key) ?? dc.First().Guest.DatacenterName, started, ended, ReportRunStatus.Ok,
                    ReportHistoryRules.VulnerabilityCounters(vms, all, items.Count(i => i.State == ReportHistoryRules.UnreadState)), Items: items), ct);
            }
        });
    }

    public void RecordBackups(BackupsReportInput input, DateTimeOffset started, int noBackupHours)
    {
        ArgumentNullException.ThrowIfNull(input);
        var coverage = ReportHistoryRules.BackupCoverage(input, input.ReadAt, noBackupHours);
        var unreadable = input.UnreadableDatacenters.ToHashSet(StringComparer.Ordinal);
        var names = input.Datacenters.ToDictionary(d => d.Id, d => d.Name, StringComparer.Ordinal);
        Enqueue("sauvegardes", async ct =>
        {
            await WriteCoverageAsync(coverage, input.ReadAt, ct);
            foreach (var (id, name) in names)
            {
                var own = coverage.Where(c => c.DatacenterId == id).ToList();
                var write = unreadable.Contains(id)
                    ? new ReportRunWrite(ReportHistoryKind.Backups, id, name, started, input.ReadAt, ReportRunStatus.Failed, new Dictionary<string, int>())
                    : new ReportRunWrite(ReportHistoryKind.Backups, id, name, started, input.ReadAt, ReportRunStatus.Ok, ReportHistoryRules.BackupCounters(own),
                        Items:
                        [
                            .. own.Select(c => new ReportRunItemDto
                            {
                                Key = c.VmId.ToString(System.Globalization.CultureInfo.InvariantCulture), Name = c.Name, State = ReportHistoryRules.StateKey(c.State), At = c.LastBackup
                            })
                        ]);
                await WriteRunAsync(write, ct);
            }
        });
    }

    public void RecordRun(ReportRunWrite run)
    {
        ArgumentNullException.ThrowIfNull(run);
        Enqueue(run.Kind.ToString(), ct => WriteRunAsync(run, ct));
    }

    private void Enqueue(string what, Func<CancellationToken, Task> write)
    {
        _Last = _Writes.Enqueue(async () =>
        {
            try
            {
                await write(CancellationToken.None);
                await PurgeIfDueAsync(CancellationToken.None);
                _Failure = null;
            }
            catch (Exception ex)
            {
                // Never passed up to the page: logged, and shown by Health until the next successful write.
                logger.LogWarning(ex, "Historique des rapports : passage {Report} non écrit", what);
                // The time is that of the first failure while the failure lasts; only the message follows the latest one.
                _Failure = new Failure(_Failure?.At ?? time.GetUtcNow(), ex.Message);
            }
        });
    }

    private async Task WriteRunAsync(ReportRunWrite run, CancellationToken ct)
    {
        var counters = JsonSerializer.Serialize(new SortedDictionary<string, int>(run.Counters.ToDictionary(), StringComparer.Ordinal), Json);
        var items = run.Items ?? [];
        // Same result = what the history shows (status, error, counters, rows); the snapshot (RAM, usage…) moves on each
        // read: it replaces that of the extended run (only the latest is read back), without a new row.
        var payload = string.Join('\n', run.Status, run.Error, counters, JsonSerializer.Serialize(items, Json));
        var hash = ReportHistoryRules.Hash(payload);
        var kind = run.Kind.ToString();
        await using var db = await contexts.CreateDbContextAsync(ct);
        var last = await db.ReportRuns.Where(r => r.Kind == kind && r.DatacenterId == run.DatacenterId).OrderByDescending(r => r.Id).FirstOrDefaultAsync(ct);
        if (ReportHistoryRules.Extends(last?.Hash, (ReportRunStatus?)last?.Status, hash, run.Status))
        {
            last!.ConfirmedAt = run.EndedAt;
            last.Reads++;
            last.DatacenterName = run.DatacenterName;
            if (run.Snapshot is not null)
                last.Snapshot = run.Snapshot;
            await db.SaveChangesAsync(ct);
            return;
        }

        var row = new ReportRunRow
        {
            Kind = kind, DatacenterId = run.DatacenterId, DatacenterName = run.DatacenterName, StartedAt = run.StartedAt, EndedAt = run.EndedAt, ConfirmedAt = run.EndedAt,
            Status = (int)run.Status, Hash = hash, Summary = counters, Snapshot = run.Snapshot, Error = TextRules.CutOrNull(run.Error, 400)
        };
        db.ReportRuns.Add(row);
        await db.SaveChangesAsync(ct);
        if (items.Count == 0)
            return;
        db.ReportRunItems.AddRange(items.DistinctBy(i => i.Key, StringComparer.Ordinal)
            .Select(i => new ReportRunItemRow { RunId = row.Id, Key = TextRules.CutOrNull(i.Key, 128)!, Json = JsonSerializer.Serialize(i, Json) }));
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Vulnerabilities of the run: new ones created, open ones seen again dated, open ones absent from a VM read again marked fixed.</summary>
    private async Task WriteFindingsAsync(IReadOnlyList<ReportHistoryRules.Finding> current, IReadOnlySet<(string, int)> read, DateTimeOffset at, CancellationToken ct)
    {
        var datacenters = read.Select(r => r.Item1).Distinct(StringComparer.Ordinal).ToList();
        await using var db = await contexts.CreateDbContextAsync(ct);
        var open = await db.VulnerabilityFindings.AsNoTracking().Where(f => f.FixedAt == null && datacenters.Contains(f.DatacenterId))
            .Select(f => new ReportHistoryRules.OpenFinding(f.Id, f.DatacenterId, f.VmId, f.VulnerabilityId, f.Package)).ToListAsync(ct);
        var diff = ReportHistoryRules.Diff(open, current, read);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        foreach (var chunk in diff.Seen.Chunk(Chunk))
            await db.VulnerabilityFindings.Where(f => chunk.Contains(f.Id)).ExecuteUpdateAsync(s => s.SetProperty(f => f.LastSeen, at), ct);
        foreach (var chunk in diff.Fixed.Chunk(Chunk))
            await db.VulnerabilityFindings.Where(f => chunk.Contains(f.Id)).ExecuteUpdateAsync(s => s.SetProperty(f => f.FixedAt, at), ct);
        db.VulnerabilityFindings.AddRange(diff.New.Select(f => new VulnerabilityFindingRow
        {
            DatacenterId = f.DatacenterId, VmId = f.VmId, GuestName = TextRules.CutOrNull(f.GuestName, 200)!, VulnerabilityId = TextRules.CutOrNull(f.VulnerabilityId, 128)!, Cve = TextRules.CutOrNull(f.Cve, 64),
            Package = TextRules.CutOrNull(f.Package, 200)!, Version = TextRules.CutOrNull(f.Version, 200)!, Severity = (int)f.Severity, Score = f.Score, FirstSeen = at, LastSeen = at
        }));
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }

    /// <summary>Coverage of the (local) day of each VM: the day's row takes the last run.</summary>
    private async Task WriteCoverageAsync(IReadOnlyList<ReportHistoryRules.Coverage> coverage, DateTimeOffset at, CancellationToken ct)
    {
        var day = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(at, TimeZoneInfo.Local).DateTime);
        await using var db = await contexts.CreateDbContextAsync(ct);
        var existing = await db.BackupCoverageDays.Where(d => d.Day == day).ToDictionaryAsync(d => (d.DatacenterId, d.VmId), ct);
        foreach (var c in coverage)
        {
            if (!existing.TryGetValue((c.DatacenterId, c.VmId), out var row))
            {
                row = new BackupCoverageDayRow { Day = day, DatacenterId = c.DatacenterId, VmId = c.VmId };
                db.BackupCoverageDays.Add(row);
                existing[(c.DatacenterId, c.VmId)] = row;
            }

            row.Name = TextRules.CutOrNull(c.Name, 200)!;
            row.State = (int)c.State;
            row.LastBackup = c.LastBackup;
            row.ReadAt = at;
        }

        await db.SaveChangesAsync(ct);
    }

    /// <summary>Purge of the history beyond the set retention, once a day (on the first run of the day).</summary>
    private async Task PurgeIfDueAsync(CancellationToken ct)
    {
        var now = time.GetLocalNow();
        if (!ReportHistoryRules.PurgeDue(_PurgedAt, now))
            return;
        await PurgeAsync(ReportHistoryRules.Cutoff(time.GetUtcNow(), settings.GetInteger(RapportsSettings.HistoryDays)), ct);
        _PurgedAt = now;
    }

    internal async Task<int> PurgeAsync(DateTimeOffset cutoff, CancellationToken ct)
    {
        var day = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(cutoff, TimeZoneInfo.Local).DateTime);
        await using var db = await contexts.CreateDbContextAsync(ct);
        var purged = await db.ReportRuns.Where(r => r.ConfirmedAt < cutoff).ExecuteDeleteAsync(ct);
        purged += await db.VulnerabilityFindings.Where(f => f.FixedAt != null ? f.FixedAt < cutoff : f.LastSeen < cutoff).ExecuteDeleteAsync(ct);
        purged += await db.BackupCoverageDays.Where(d => d.Day < day).ExecuteDeleteAsync(ct);
        if (purged > 0)
            logger.LogInformation("Historique des rapports : {Count} lignes plus vieilles que {Cutoff:d} effacées", purged, cutoff);
        return purged;
    }

    public async Task<IReadOnlyList<(string DatacenterId, string Snapshot, DateTimeOffset At)>> LatestSnapshotsAsync(ReportHistoryKind kind, CancellationToken ct)
    {
        var name = kind.ToString();
        await using var db = await contexts.CreateDbContextAsync(ct);
        var ids = await db.ReportRuns.Where(r => r.Kind == name && r.Status == (int)ReportRunStatus.Ok && r.Snapshot != null)
            .GroupBy(r => r.DatacenterId).Select(g => g.Max(r => r.Id)).ToListAsync(ct);
        var rows = await db.ReportRuns.AsNoTracking().Where(r => ids.Contains(r.Id)).Select(r => new { r.DatacenterId, r.Snapshot, r.ConfirmedAt }).ToListAsync(ct);
        return [.. rows.Select(r => (r.DatacenterId, r.Snapshot!, r.ConfirmedAt))];
    }

    public async Task<IReadOnlyList<ReportRunDto>> GetRunsAsync(ReportHistoryKind kind, Func<string, bool> readsDatacenter, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(readsDatacenter);
        var name = kind.ToString();
        var limit = (int)settings.GetInteger(RapportsSettings.HistoryRuns);
        await using var db = await contexts.CreateDbContextAsync(ct);
        var datacenters = await db.ReportRuns.Where(r => r.Kind == name).Select(r => r.DatacenterId).Distinct().ToListAsync(ct);
        var visible = datacenters.Where(readsDatacenter).ToList();
        var rows = await db.ReportRuns.AsNoTracking().Where(r => r.Kind == name && visible.Contains(r.DatacenterId)).OrderByDescending(r => r.Id).Take(limit)
            .Select(r => new ReportRunRow
            {
                Id = r.Id, Kind = r.Kind, DatacenterId = r.DatacenterId, DatacenterName = r.DatacenterName, StartedAt = r.StartedAt, EndedAt = r.EndedAt,
                ConfirmedAt = r.ConfirmedAt, Reads = r.Reads, Status = r.Status, Summary = r.Summary, Error = r.Error
            }).ToListAsync(ct);
        return [.. rows.Select(ToDto)];
    }

    public async Task<ReportRunDetailDto?> GetRunAsync(long id, Func<string, bool> readsDatacenter, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(readsDatacenter);
        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = await db.ReportRuns.AsNoTracking().FirstOrDefaultAsync(r => r.Id == id, ct);
        if (row is null || !readsDatacenter(row.DatacenterId))
            return null;
        var items = await db.ReportRunItems.AsNoTracking().Where(i => i.RunId == id).OrderBy(i => i.Id).Select(i => i.Json).ToListAsync(ct);
        return new ReportRunDetailDto
        {
            Run = ToDto(row), Items = [.. items.Select(j => JsonSerializer.Deserialize<ReportRunItemDto>(j, Json)).OfType<ReportRunItemDto>()]
        };
    }

    public async Task<VulnerabilityHistoryDto> GetVulnerabilityHistoryAsync(Func<string, bool> readsDatacenter, IReadOnlyDictionary<string, HashSet<int>> guests,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(readsDatacenter);
        ArgumentNullException.ThrowIfNull(guests);
        var since = time.GetUtcNow().AddDays(-Math.Max(1, settings.GetInteger(RapportsSettings.FixedDays)));
        await using var db = await contexts.CreateDbContextAsync(ct);
        var datacenters = await db.VulnerabilityFindings.Select(f => f.DatacenterId).Distinct().ToListAsync(ct);
        var whole = datacenters.Where(readsDatacenter).ToHashSet(StringComparer.Ordinal);
        var visible = datacenters.Where(d => whole.Contains(d) || guests.ContainsKey(d)).ToList();
        // Limited account: in a datacenter read partially, their own VMs only; never a date or a row of another one.
        bool Mine(string datacenterId, int vmId) => whole.Contains(datacenterId) || (guests.TryGetValue(datacenterId, out var vms) && vms.Contains(vmId));
        var open = (await db.VulnerabilityFindings.AsNoTracking().Where(f => f.FixedAt == null && visible.Contains(f.DatacenterId))
            .Select(f => new OpenFindingDto(f.DatacenterId, f.VmId, f.VulnerabilityId, f.FirstSeen)).ToListAsync(ct)).Where(o => Mine(o.DatacenterId, o.VmId)).ToList();
        var fixedRows = (await db.VulnerabilityFindings.AsNoTracking().Where(f => f.FixedAt >= since && visible.Contains(f.DatacenterId))
            .OrderByDescending(f => f.FixedAt).ToListAsync(ct)).Where(f => Mine(f.DatacenterId, f.VmId)).ToList();
        var wholeIds = whole.ToList();
        var first = await db.VulnerabilityFindings.Where(f => wholeIds.Contains(f.DatacenterId)).MinAsync(f => (DateTimeOffset?)f.FirstSeen, ct);
        if (guests.Count > 0)
        {
            var partialIds = guests.Keys.Where(d => !whole.Contains(d)).ToList();
            var seen = (await db.VulnerabilityFindings.AsNoTracking().Where(f => partialIds.Contains(f.DatacenterId))
                .Select(f => new { f.DatacenterId, f.VmId, f.FirstSeen }).ToListAsync(ct)).Where(f => Mine(f.DatacenterId, f.VmId)).Select(f => (DateTimeOffset?)f.FirstSeen).Min();
            first = first is null ? seen : seen is null ? first : first < seen ? first : seen;
        }
        return new VulnerabilityHistoryDto
        {
            Since = first,
            // Several rows for the same vulnerability of a VM (packages): the oldest date.
            Open = [.. open.GroupBy(o => (o.DatacenterId, o.VmId, o.VulnerabilityId)).Select(g => g.MinBy(o => o.FirstSeen)!)],
            Fixed =
            [
                .. fixedRows.Select(f => new FixedFindingDto
                {
                    DatacenterId = f.DatacenterId, VmId = f.VmId, GuestName = f.GuestName, VulnerabilityId = f.VulnerabilityId, Cve = f.Cve, Package = f.Package,
                    Version = f.Version, Severity = (VulnerabilitySeverity)f.Severity, FirstSeen = f.FirstSeen, FixedAt = f.FixedAt!.Value
                })
            ]
        };
    }

    private static ReportRunDto ToDto(ReportRunRow row) => new()
    {
        Id = row.Id, Kind = Enum.TryParse<ReportHistoryKind>(row.Kind, out var kind) ? kind : ReportHistoryKind.Vulnerabilities, DatacenterId = row.DatacenterId,
        DatacenterName = row.DatacenterName, StartedAt = row.StartedAt, ConfirmedAt = row.ConfirmedAt, Reads = row.Reads, Status = (ReportRunStatus)row.Status,
        Error = row.Error,
        Counters = [.. (JsonSerializer.Deserialize<Dictionary<string, int>>(row.Summary, Json) ?? []).Select(c => new ReportCounterDto(c.Key, c.Value))]
    };

    private sealed record Failure(DateTimeOffset At, string Error);
}
