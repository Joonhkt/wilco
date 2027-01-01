using System.Linq.Expressions;
using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Microsoft.EntityFrameworkCore;

namespace Wilco.Api.Data;

public interface IAuditRepository
{
    /// <summary>
    ///     Writes the entry; an operation to number (<see cref="AuditRecord.Code" /> without <see cref="AuditRecord.OperationNumber" />)
    ///     receives the month's next number, counter and entry in the same transaction. Returns the number of the entry (null: none).
    /// </summary>
    Task<string?> InsertAsync(AuditRecord record, CancellationToken ct);

    /// <summary>Next number of the month for this action, taken before its entry is written; the entry then carries it.</summary>
    Task<string> ReserveNumberAsync(OperationCode code, int datacenter, DateTimeOffset localNow, CancellationToken ct);

    /// <summary>
    ///     The database has been replaced: the two chains go on from its last rows, kept in the vault as the known ones (those of the previous database
    ///     are no longer expected).
    /// </summary>
    Task AcceptDatabaseAsync(CancellationToken ct);

    /// <summary>
    ///     Same write as <see cref="InsertAsync" /> (lock, number, hash, row), then rolled back: nothing stays. Throws if the audit cannot be written.
    /// </summary>
    Task ProbeAsync(AuditRecord record, CancellationToken ct);

    /// <summary>Numbers of the operations that started these Proxmox tasks (UPID → number), for those that have one.</summary>
    Task<IReadOnlyDictionary<string, string>> FindNumbersByUpidsAsync(IReadOnlyCollection<string> upids, CancellationToken ct);

    /// <summary>Entry that started each of these Proxmox tasks (UPID → first entry): its author and number (after a restart).</summary>
    Task<IReadOnlyDictionary<string, AuditEntryDto>> FindLaunchesByUpidsAsync(IReadOnlyCollection<string> upids, CancellationToken ct);

    /// <summary>Tasks started since <paramref name="since" /> whose outcome is not carried over yet ("running"), most recent first.</summary>
    Task<IReadOnlyList<AuditEntryDto>> GetUnfinishedTasksAsync(DateTimeOffset since, int limit, CancellationToken ct);

    /// <summary>Last successful sign-in of this person ("Connection" action, <paramref name="userId" /> as logged), null if there is none.</summary>
    Task<DateTimeOffset?> GetLastLoginAsync(string userId, CancellationToken ct);

    /// <summary>Last successful deletion of a VM (page of a deleted VM), null if there is none.</summary>
    Task<GuestDeletionDto?> GetGuestDeletionAsync(string datacenterId, int vmId, CancellationToken ct);

    /// <summary>Deletions of several VMs of a datacenter in a single reading of the log (numbers without a known deletion are absent from it).</summary>
    Task<IReadOnlyDictionary<int, GuestDeletionDto>> GetGuestDeletionsAsync(string datacenterId, IReadOnlyCollection<int> vmIds, CancellationToken ct);

    /// <summary>
    ///     Life of a deleted VM ("Its life" timeline): its creation, its migrations and its last successful deletion, since the
    ///     previous deletion of a VM with the same number in this datacenter (never the life of a former VM).
    /// </summary>
    Task<IReadOnlyList<GuestLifeEventDto>> GetGuestLifeAsync(string datacenterId, int vmId, CancellationToken ct);

    /// <summary>
    ///     Successful VM births and deletions of a datacenter (New VM, Clone, Restore, Delete), most recent first; with
    ///     <paramref name="vmId" />, only those that can touch this number (creation date of a VM, <c>GuestCreationRules</c>).
    /// </summary>
    Task<IReadOnlyList<GuestCreationRow>> GetGuestBirthsAsync(string datacenterId, int? vmId, int limit, CancellationToken ct);

    /// <summary>
    ///     Deleted VMs and containers of a datacenter (number, name, pool according to the log), the most recent deletion of each number, at most
    ///     <paramref name="limit" /> entries read: their names stay masked to whoever did not see them.
    /// </summary>
    Task<IReadOnlyList<(int VmId, string Name, string? Pool)>> GetDeletedGuestsAsync(string datacenterId, int limit, CancellationToken ct);

    /// <summary>
    ///     Successful entries that create or delete a VM (<see cref="Entities.Services.GuestCreatorRules.Actions" />), most recent first,
    ///     at most <paramref name="limit" />: enough to find out who created a VM.
    /// </summary>
    Task<IReadOnlyList<GuestCreationRow>> GetGuestCreationsAsync(int limit, CancellationToken ct);

    /// <summary>Numbered operations of a VM or container (VM page › Operations), most recent first.</summary>
    /// <remarks>
    ///     Only since the creation of the VM: after the last successful deletion of a VM with the same number in this datacenter, and after
    ///     <paramref name="since" /> (creation date read from its configuration) if given; never the operations of a former VM.
    /// </remarks>
    Task<IReadOnlyList<AuditEntryDto>> GetGuestOperationsAsync(string datacenterId, int vmId, int limit, DateTimeOffset? since, CancellationToken ct);

    /// <summary>
    ///     Log entries of a VM number ("Its life"): its own and the births that mention it (clone "100 → 109", restore as a
    ///     new VM), all lives together (cut by <see cref="Entities.Services.GuestLifeStoryRules" />), most recent first.
    /// </summary>
    Task<IReadOnlyList<AuditEntryDto>> GetGuestLifeJournalAsync(string datacenterId, int vmId, int limit, CancellationToken ct);

    /// <summary>Successful snapshot creations of a VM or container ("By" column of the page), most recent first.</summary>
    Task<IReadOnlyList<Entities.Services.SnapshotCreationEntry>> GetSnapshotCreationsAsync(string datacenterId, int vmId, CancellationToken ct);

    /// <summary>
    ///     Adds the outcome of a Proxmox task (chained row of <c>audit_issues_taches</c>): on reading, the entry that started it takes its state,
    ///     its success (failure if one of the outcomes is) and its duration (<paramref name="durationMs" />, null: unchanged). Never an update.
    /// </summary>
    Task CompleteTaskAsync(string upid, bool success, string taskStatus, long? durationMs, DateTimeOffset recordedAt, CancellationToken ct);

    /// <summary>
    ///     Verifies the two audit chains (log, task outcomes), read in batches from the tables (never through the view); known heads:
    ///     those kept outside the database (vault), null if none. Resumes: last rows already verified (previous intact result,
    ///     <see cref="AuditChainReport.Resume" />), from where the reading starts again without reading from the genesis; null: from the genesis. Reading
    ///     up to the end: each break is noted, at most <paramref name="maxListed" /> detailed per table (the others counted).
    /// </summary>
    Task<AuditChainVerification> VerifyChainAsync(IReadOnlyList<byte>? knownEntriesHead, IReadOnlyList<byte>? knownOutcomesHead,
        AuditChainResume? entriesFrom, AuditChainResume? outcomesFrom, CancellationToken ct, int maxListed = AuditChainCheck.DefaultMaxListed);

    /// <summary>
    ///     One page of the log. The requested size is bounded by the caller (audit log settings); here, only by the upper
    ///     bound that the Settings page allows for an export.
    /// </summary>
    Task<AuditPage> QueryAsync(AuditQuery query, CancellationToken ct);

    /// <summary>
    ///     Entries that pass the filters of <paramref name="query" /> (cursor and page size ignored), counted up to
    ///     <paramref name="limit" /> + 1 at most: a result above <paramref name="limit" /> means "more than <paramref name="limit" />".
    /// </summary>
    Task<long> CountAsync(AuditQuery query, int limit, CancellationToken ct);

    /// <summary>Datacenters and PBS servers present in the log, with the name of their most recent entry, sorted by name.</summary>
    Task<IReadOnlyList<AuditDatacenterDto>> GetDatacentersAsync(CancellationToken ct, IReadOnlyCollection<string>? allowedDatacenters = null);

    /// <summary>
    ///     History of a client (client page): the entries of the client itself (register, operations from its page), the refusals that target it
    ///     (Security module, "client:&lt;code&gt;" or "client:&lt;code&gt;/&lt;vmid&gt;") and those of its VMs (<paramref name="vmIds" /> of datacenter
    ///     <paramref name="datacenterId" />), most recent first. Filtering according to what the person sees is done afterwards
    ///     (<see cref="Entities.Services.ClientRules.HistoryAudit" />).
    /// </summary>
    Task<IReadOnlyList<AuditEntryDto>> GetClientHistoryAsync(string code, string datacenterId, IReadOnlyCollection<int> vmIds, int limit, CancellationToken ct);

    /// <summary>
    ///     Summary of the Administration page: entries since <paramref name="entriesFrom" />, denied accesses since <paramref name="deniedFrom" />
    ///     (who, where) and the last <paramref name="changes" /> successful administration changes
    ///     (<see cref="AdministrationOverview.IsChange" />). The periods in days and hours are carried over by the caller.
    /// </summary>
    Task<AuditSummaryDto> SummarizeAsync(DateTimeOffset entriesFrom, DateTimeOffset deniedFrom, int changes, CancellationToken ct,
        IReadOnlyCollection<string>? allowedDatacenters = null);
}

/// <summary>Result of the two audit chains.</summary>
public sealed record AuditChainVerification(AuditChainReport Entries, AuditChainReport Outcomes)
{
    public bool Intact => Entries.Intact && Outcomes.Intact;

    /// <summary>Each table can be resumed: nothing pending at the end of the table (an empty table is read again from the genesis, without loss).</summary>
    public bool Resumable => (Entries.Resume is not null || Entries.Head is null) && (Outcomes.Resume is not null || Outcomes.Head is null);

    /// <summary>Continuation of a resumed verification: cumulated breaks (at most <paramref name="maxListed" /> listed per table).</summary>
    public AuditChainVerification Then(AuditChainVerification next, int maxListed)
    {
        ArgumentNullException.ThrowIfNull(next);
        return new AuditChainVerification(Entries.Then(next.Entries, maxListed), Outcomes.Then(next.Outcomes, maxListed));
    }
}

/// <summary>
///     Audit log in PostgreSQL, append-only: each row is chained to the previous one under a transaction lock; the outcome
///     of a task is added into its own chained table, joined on reading (view <see cref="WilcoDbContext.AuditLogView" />).
/// </summary>
internal sealed class AuditRepository(IDbContextFactory<AuditDbContext> contexts, AuditChainVault vault, ILogger<AuditRepository>? logger = null) : IAuditRepository
{
    /// <summary>Safeguard: the largest value the Settings page allows for an export (the controller applies the value in use).</summary>
    private static readonly int _MaxPageSize = (int)AuditSettings.ExportMaxEntries.Max!.Value;

    private const string UpidPrefix = "UPID:";

    /// <summary>Rows read at a time by the chain verification.</summary>
    private const int ChainBatch = 2000;

    /// <summary>Longest object of an entry: the column is indexed, a very long one (address of a refused call) would be refused by the database.</summary>
    private const int EntityIdLength = 500;

    /// <summary>Recent refusals read to say who and where (summary of the Administration page).</summary>
    private const int SummaryDeniedRows = 200;

    /// <summary>Changes read for one displayed change: margin for the identical runs that get merged.</summary>
    private const int ChangeRowsPerShown = 4;

    public Task<string?> InsertAsync(AuditRecord record, CancellationToken ct) => AppendAsync(record, true, ct);

    public async Task<string> ReserveNumberAsync(OperationCode code, int datacenter, DateTimeOffset localNow, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        return await NextNumberAsync(db, code, datacenter, localNow, ct);
    }

    private static async Task<string> NextNumberAsync(AuditDbContext db, OperationCode code, int datacenter, DateTimeOffset local, CancellationToken ct) =>
        OperationNumber.Create(code, datacenter, local, await OperationCounterStore.NextAsync(db, OperationNumber.CounterKey(local.Year, local.Month), ct))
            .ToString();

    public Task ProbeAsync(AuditRecord record, CancellationToken ct) => AppendAsync(record, false, ct);

    /// <summary><paramref name="kept" /> false: everything is rolled back, and the vault (heads, resume request) is left as it is.</summary>
    private async Task<string?> AppendAsync(AuditRecord record, bool kept, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var number = record.OperationNumber;
        // One transaction per append: chain lock, previous hash, operation number and row together.
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await LockChainAsync(db, ct);
        if (number is null && record.Code is not null)
            number = await NextNumberAsync(db, record.Code.Value, record.DatacenterNumber, record.LocalTime, ct);

        // Texts cleaned BEFORE the hash (U+0000, half surrogate pair): the row is never refused by the database and the chain carries the stored value.
        var row = new AuditEntryRow
        {
            Timestamp = AuditChain.StoredTime(record.Timestamp),
            UserId = TextRules.Storable(record.UserId),
            UserEmail = TextRules.Storable(record.UserEmail),
            Action = TextRules.Storable(record.Action),
            EntityType = TextRules.Storable(record.EntityType),
            EntityId = Cut(TextRules.Storable(record.EntityId)),
            EntityName = TextRules.Storable(record.EntityName),
            DatacenterId = TextRules.Storable(record.DatacenterId),
            DatacenterName = TextRules.Storable(record.DatacenterName),
            Details = TextRules.Storable(record.Details),
            DetailParts = TextRules.Storable(record.DetailParts),
            Success = record.Success,
            DurationMs = record.DurationMs,
            IpAddress = TextRules.Storable(record.IpAddress),
            CorrelationId = TextRules.Storable(record.CorrelationId),
            Upid = TextRules.Storable(record.Upid),
            TaskStatus = TextRules.Storable(record.TaskStatus),
            OperationNumber = number,
            Origin = TextRules.Storable(record.Origin)
        };
        var (resumed, marked) = kept ? await ResumeAfterUnchainedAsync(db, record, ct) : (null, false);
        var previous = resumed ?? await LastHashAsync(db, false, ct) ?? [.. AuditChain.Genesis];
        if (kept)
            await NoteMissingEndAsync(db, false, previous, ct);
        row.PreviousHash = previous;
        row.Hash = AuditChain.Link(previous, row.Canonical(), vault.Key);
        db.AuditLog.Add(row);
        await db.SaveChangesAsync(ct);
        if (!kept)
        {
            await transaction.RollbackAsync(ct);
            return null;
        }

        await transaction.CommitAsync(ct);
        // The resume request only drops once the marker and the row are written: if the row is refused, the transaction is rolled back and the request stays.
        KeepInVault(() =>
        {
            if (marked)
                vault.SetResumeRequested(false);
            // Head of the chain kept outside the database at each append: the verification will have to see this row again.
            vault.Written(false, row.Id, row.Hash!);
        });
        return number;
    }

    /// <summary>A vault that cannot be written is said in the technical log, and never loses the row of the audit nor its number.</summary>
    private void KeepInVault(Action keep)
    {
        try
        {
            keep();
        }
        catch (Exception ex)
        {
            logger?.LogError(ex, "Coffre impossible à écrire : état de la chaîne d'audit gardé en mémoire seulement");
        }
    }

    private static string Cut(string text) => text.Length <= EntityIdLength ? text : text[..TextRules.SafeCut(text, EntityIdLength)] + "…";

    /// <summary>Hash of the last chained row; a damaged one (not a hash) is passed over, the verification reports it.</summary>
    private static Task<byte[]?> LastHashAsync(AuditDbContext db, bool outcome, CancellationToken ct) => (outcome
        ? db.Database.SqlQuery<byte[]?>($"SELECT hash AS \"Value\" FROM audit_issues_taches WHERE octet_length(hash) = {AuditChain.HashLength} ORDER BY id DESC LIMIT 1")
        : db.Database.SqlQuery<byte[]?>($"SELECT hash AS \"Value\" FROM audit_log WHERE octet_length(hash) = {AuditChain.HashLength} ORDER BY id DESC LIMIT 1"))
        .FirstOrDefaultAsync(ct);

    /// <summary>
    ///     Under the lock, before a write: the last row known must still be there. Otherwise the end of the log was erased, and the row about to be
    ///     written would hide it: the missing one is noted in the vault. Usually it is the previous row itself; read again only at the first write.
    /// </summary>
    private async Task NoteMissingEndAsync(AuditDbContext db, bool outcome, byte[] previous, CancellationToken ct)
    {
        if (vault.LastKnown(outcome) is not { } known || known.AsSpan().SequenceEqual(previous))
            return;
        var found = await (outcome
            ? db.Database.SqlQuery<long>($"SELECT id AS \"Value\" FROM audit_issues_taches WHERE hash = {known} ORDER BY id DESC LIMIT 1")
            : db.Database.SqlQuery<long>($"SELECT id AS \"Value\" FROM audit_log WHERE hash = {known} ORDER BY id DESC LIMIT 1")).ToListAsync(ct);
        if (found.Count == 0)
            KeepInVault(() => vault.NoteMissing(outcome, known));
    }

    public async Task AcceptDatabaseAsync(CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await LockChainAsync(db, ct);
        vault.Rebase(await LastHashAsync(db, false, ct), await LastHashAsync(db, true, ct));
    }

    /// <summary>
    ///     Rows without a hash after the last chained one (written by an old version after a rollback): only at an admin's
    ///     request (<see cref="AuditChainVault.ResumeRequested" />, audited action), a chained resume marker covers them (first and
    ///     last identifiers), visible in the log, and the request drops; the next row chains onto it. Without a request, never a marker:
    ///     rows inserted without a hash remain a break (alert). Null hash: nothing to resume; <c>Marked</c>: a marker is written in the
    ///     current transaction, the request will drop when it is saved.
    /// </summary>
    private async Task<(byte[]? Hash, bool Marked)> ResumeAfterUnchainedAsync(AuditDbContext db, AuditRecord record, CancellationToken ct)
    {
        if (!vault.ResumeRequested)
            return (null, false);
        var last = await db.AuditLog.AsNoTracking().OrderByDescending(r => r.Id).Select(r => new { r.Id, r.Hash }).FirstOrDefaultAsync(ct);
        var chained = last is null || last.Hash is not null
            ? null
            : await db.AuditLog.AsNoTracking().Where(r => r.Hash != null && r.Hash.Length == AuditChain.HashLength).OrderByDescending(r => r.Id)
                .Select(r => new { r.Id, r.Hash }).FirstOrDefaultAsync(ct);
        if (last is null || chained is null)
        {
            // Nothing to cover: the request drops, it will never bless rows inserted later.
            vault.SetResumeRequested(false);
            return (null, false);
        }

        var first = await db.AuditLog.AsNoTracking().Where(r => r.Id > chained.Id).MinAsync(r => r.Id, ct);
        var mark = new AuditEntryRow
        {
            Timestamp = AuditChain.StoredTime(record.Timestamp),
            UserId = Auth.AppUser.System.Id,
            UserEmail = Auth.AppUser.System.Email,
            Action = AuditActions.AuditChainResume,
            EntityType = AuditEntityTypes.Security,
            EntityId = AuditChainResumeMark.Format(first, last.Id),
            Success = true,
            PreviousHash = chained.Hash
        };
        mark.Hash = AuditChain.Link(chained.Hash, mark.Canonical(), vault.Key);
        db.AuditLog.Add(mark);
        await db.SaveChangesAsync(ct);
        return (mark.Hash, true);
    }

    /// <summary>Queues the appends until the end of the transaction: the order of the identifiers is that of the chain.</summary>
    private static Task LockChainAsync(AuditDbContext db, CancellationToken ct) =>
        db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock({WilcoDbContext.AuditChainLock})", ct);

    public async Task<IReadOnlyDictionary<string, string>> FindNumbersByUpidsAsync(IReadOnlyCollection<string> upids, CancellationToken ct)
    {
        var wanted = upids.Where(u => !string.IsNullOrEmpty(u)).Distinct(StringComparer.Ordinal).ToList();
        if (wanted.Count == 0)
            return new Dictionary<string, string>(StringComparer.Ordinal);
        await using var db = await contexts.CreateDbContextAsync(ct);
        var rows = await db.AuditLog.AsNoTracking()
            .Where(a => a.Upid != null && a.OperationNumber != null && wanted.Contains(a.Upid))
            .Select(a => new { a.Upid, a.OperationNumber, a.Id })
            .ToListAsync(ct);
        // First entry of the task: that of the start.
        return rows.GroupBy(r => r.Upid!, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.OrderBy(r => r.Id).First().OperationNumber!, StringComparer.Ordinal);
    }

    public async Task<IReadOnlyDictionary<string, AuditEntryDto>> FindLaunchesByUpidsAsync(IReadOnlyCollection<string> upids, CancellationToken ct)
    {
        var wanted = upids.Where(u => !string.IsNullOrEmpty(u)).Distinct(StringComparer.Ordinal).ToList();
        if (wanted.Count == 0)
            return new Dictionary<string, AuditEntryDto>(StringComparer.Ordinal);
        await using var db = await contexts.CreateDbContextAsync(ct);
        var rows = await db.AuditLog.AsNoTracking().Where(a => a.Upid != null && wanted.Contains(a.Upid)).Select(_EntryDto).ToListAsync(ct);
        return rows.GroupBy(r => r.Upid!, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.OrderBy(r => r.Id).First(), StringComparer.Ordinal);
    }

    public async Task<IReadOnlyList<AuditEntryDto>> GetUnfinishedTasksAsync(DateTimeOffset since, int limit, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        return await db.AuditLog.AsNoTracking()
            // The start notes the task "Running" (AuditService); without a state: entries from before this note.
            .Where(a => a.Upid != null && (a.TaskStatus == null || a.TaskStatus == nameof(TaskState.Running)) && a.Timestamp >= since)
            .OrderByDescending(a => a.Id).Take(Math.Max(1, limit)).Select(_EntryDto).ToListAsync(ct);
    }

    /// <summary>The entry as the histories read it (VM, client, tasks): a single projection, in the database.</summary>
    private static readonly Expression<Func<AuditEntryRow, AuditEntryDto>> _EntryDto = a => new AuditEntryDto
    {
        Id = a.Id, Timestamp = a.Timestamp, UserId = a.UserId, UserEmail = a.UserEmail, Action = a.Action, EntityType = a.EntityType, EntityId = a.EntityId,
        EntityName = a.EntityName, DatacenterId = a.DatacenterId, DatacenterName = a.DatacenterName, Details = a.Details, DetailParts = a.DetailParts, Success = a.Success,
        DurationMs = a.DurationMs, Upid = a.Upid, TaskStatus = a.TaskStatus, OperationNumber = a.OperationNumber
    };

    /// <summary>Entries of the VMs and containers of a datacenter: never those of a node or storage that carries the same number.</summary>
    private static IQueryable<AuditEntryRow> Guests(AuditDbContext db, string datacenterId) => db.AuditLog.AsNoTracking()
        .Where(a => a.DatacenterId == datacenterId && (a.EntityType == AuditEntityTypes.VirtualMachine || a.EntityType == AuditEntityTypes.Container));

    /// <summary>Successful deletions of VMs and containers of a datacenter.</summary>
    private static IQueryable<AuditEntryRow> GuestDestroys(AuditDbContext db, string datacenterId) =>
        Guests(db, datacenterId).Where(a => a.Action == AuditActions.Destroy && a.Success);

    private static string Number(int vmId) => vmId.ToString(System.Globalization.CultureInfo.InvariantCulture);

    private static GuestDeletionDto Deletion(string name, DateTimeOffset at, string by, string? operation, string? details) =>
        new() { Name = name, At = at, By = by, Operation = operation, Pool = GuestRemainsRules.PoolOf(details) };

    public async Task<DateTimeOffset?> GetLastLoginAsync(string userId, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        return await db.AuditLog.AsNoTracking()
            .Where(a => a.Action == AuditActions.LocalLogin && a.Success && a.UserId == userId)
            .OrderByDescending(a => a.Id)
            .Select(a => (DateTimeOffset?)a.Timestamp)
            .FirstOrDefaultAsync(ct);
    }

    public async Task<GuestDeletionDto?> GetGuestDeletionAsync(string datacenterId, int vmId, CancellationToken ct)
    {
        var id = Number(vmId);
        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = await GuestDestroys(db, datacenterId)
            .Where(a => a.EntityId == id)
            .OrderByDescending(a => a.Id)
            .Select(a => new { a.EntityName, a.Timestamp, a.UserEmail, a.OperationShort, a.Details })
            .FirstOrDefaultAsync(ct);
        return row is null ? null : Deletion(row.EntityName ?? id, row.Timestamp, row.UserEmail, row.OperationShort, row.Details);
    }

    public async Task<IReadOnlyDictionary<int, GuestDeletionDto>> GetGuestDeletionsAsync(string datacenterId, IReadOnlyCollection<int> vmIds, CancellationToken ct)
    {
        if (vmIds.Count == 0)
            return new Dictionary<int, GuestDeletionDto>();
        var ids = vmIds.Select(Number).ToList();
        await using var db = await contexts.CreateDbContextAsync(ct);
        var rows = await GuestDestroys(db, datacenterId)
            .Where(a => ids.Contains(a.EntityId!))
            .OrderByDescending(a => a.Id)
            .Select(a => new { a.EntityId, a.EntityName, a.Timestamp, a.UserEmail, a.OperationShort, a.Details })
            .ToListAsync(ct);
        var result = new Dictionary<int, GuestDeletionDto>();
        foreach (var row in rows)
        {
            if (!int.TryParse(row.EntityId, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var vmId) || result.ContainsKey(vmId))
                continue;
            result[vmId] = Deletion(row.EntityName ?? row.EntityId!, row.Timestamp, row.UserEmail, row.OperationShort, row.Details);
        }

        return result;
    }

    public async Task<IReadOnlyList<(int VmId, string Name, string? Pool)>> GetDeletedGuestsAsync(string datacenterId, int limit, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var rows = await GuestDestroys(db, datacenterId).Where(a => a.EntityName != null).OrderByDescending(a => a.Id).Take(Math.Max(1, limit))
            .Select(a => new { a.EntityId, a.EntityName, a.Details })
            .ToListAsync(ct);
        var result = new List<(int VmId, string Name, string? Pool)>();
        foreach (var row in rows)
        {
            if (int.TryParse(row.EntityId, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var vmId)
                && result.All(r => r.VmId != vmId))
                result.Add((vmId, row.EntityName!, GuestRemainsRules.PoolOf(row.Details)));
        }

        return result;
    }

    public async Task<IReadOnlyList<GuestLifeEventDto>> GetGuestLifeAsync(string datacenterId, int vmId, CancellationToken ct)
    {
        var id = Number(vmId);
        await using var db = await contexts.CreateDbContextAsync(ct);
        // Entries of the number (creation, migration, deletion) and births that mention it in their detail (clone "100 → 109", restore as a
        // new VM): the timeline stops at the birth of the deleted VM (GuestRemainsRules.Life).
        var rows = await Guests(db, datacenterId)
            .Where(a => a.Success
                        && ((a.EntityId == id && (a.Action == AuditActions.VmCreate || a.Action == AuditActions.Migrate || a.Action == AuditActions.Destroy))
                            || ((a.Action == AuditActions.Clone || a.Action == AuditActions.Restore) && a.Details != null && a.Details.Contains(id))))
            .OrderByDescending(a => a.Id)
            .Select(a => new { a.Id, a.Action, a.UserId, a.DatacenterId, a.EntityId, a.Details, a.Timestamp })
            .Take(500)
            .ToListAsync(ct);
        return GuestRemainsRules.Life(rows.Select(a => new GuestCreationRow(a.Id, a.Action, a.UserId, a.DatacenterId!, a.EntityId, a.Details) { At = a.Timestamp }), vmId);
    }

    public async Task<IReadOnlyList<GuestCreationRow>> GetGuestBirthsAsync(string datacenterId, int? vmId, int limit, CancellationToken ct)
    {
        var actions = Entities.Services.GuestCreatorRules.Actions;
        var id = vmId?.ToString(System.Globalization.CultureInfo.InvariantCulture);
        await using var db = await contexts.CreateDbContextAsync(ct);
        var query = Guests(db, datacenterId).Where(a => a.Success && actions.Contains(a.Action));
        // The number is in the entity (creation, restore, deletion) or in the detail of a clone ("100 → 109"): finely filtered by the core.
        if (id is not null)
            query = query.Where(a => a.EntityId == id || (a.Details != null && a.Details.Contains(id)));
        var rows = await query.OrderByDescending(a => a.Id).Take(Math.Max(1, limit))
            .Select(a => new { a.Id, a.Action, a.UserId, a.DatacenterId, a.EntityId, a.Details, a.Timestamp })
            .ToListAsync(ct);
        return [.. rows.Select(a => new GuestCreationRow(a.Id, a.Action, a.UserId, a.DatacenterId!, a.EntityId, a.Details) { At = a.Timestamp })];
    }

    public async Task<IReadOnlyList<GuestCreationRow>> GetGuestCreationsAsync(int limit, CancellationToken ct)
    {
        var actions = Entities.Services.GuestCreatorRules.Actions;
        await using var db = await contexts.CreateDbContextAsync(ct);
        var rows = await db.AuditLog.AsNoTracking()
            .Where(a => a.Success && a.DatacenterId != null && actions.Contains(a.Action)
                        && (a.EntityType == AuditEntityTypes.VirtualMachine || a.EntityType == AuditEntityTypes.Container))
            .OrderByDescending(a => a.Id).Take(Math.Max(1, limit))
            .Select(a => new { a.Id, a.Action, a.UserId, a.DatacenterId, a.EntityId, a.Details })
            .ToListAsync(ct);
        return [.. rows.Select(a => new GuestCreationRow(a.Id, a.Action, a.UserId, a.DatacenterId!, a.EntityId, a.Details))];
    }

    public async Task<IReadOnlyList<Entities.Services.SnapshotCreationEntry>> GetSnapshotCreationsAsync(string datacenterId, int vmId, CancellationToken ct)
    {
        var id = Number(vmId);
        await using var db = await contexts.CreateDbContextAsync(ct);
        var rows = await Guests(db, datacenterId)
            .Where(a => a.EntityId == id && a.Action == AuditActions.SnapshotCreate && a.Success)
            .OrderByDescending(a => a.Id)
            .Select(a => new { a.Details, a.UserEmail, a.Timestamp })
            .ToListAsync(ct);
        return [.. rows.Select(a => new Entities.Services.SnapshotCreationEntry(a.Details, a.UserEmail, a.Timestamp))];
    }

    public async Task<IReadOnlyList<AuditEntryDto>> GetGuestLifeJournalAsync(string datacenterId, int vmId, int limit, CancellationToken ct)
    {
        var id = Number(vmId);
        await using var db = await contexts.CreateDbContextAsync(ct);
        // Index (datacenter, entity): the entries of the number; the births that mention it go through their action (clone, restore).
        var rows = await Guests(db, datacenterId)
            .Where(a => a.EntityId == id || ((a.Action == AuditActions.Clone || a.Action == AuditActions.Restore) && a.Details != null && a.Details.Contains(id)))
            .OrderByDescending(a => a.Id)
            .Take(Math.Clamp(limit, 1, _MaxPageSize))
            .Select(a => new AuditEntryDto
            {
                Id = a.Id, Timestamp = a.Timestamp, UserId = a.UserId, UserEmail = a.UserEmail, Action = a.Action, EntityType = a.EntityType,
                EntityId = a.EntityId, DatacenterId = a.DatacenterId, Details = a.Details, Success = a.Success, Upid = a.Upid,
                TaskStatus = a.TaskStatus, OperationNumber = a.OperationNumber, DurationMs = a.DurationMs, DetailParts = a.DetailParts
            })
            .ToListAsync(ct);
        // Real end of a followed action (package update: without this, "0 s" for 3 min): the time of the last carry-over of its outcome.
        var upids = rows.Select(r => r.Upid).OfType<string>().Where(u => u.Length > 0).Distinct().ToList();
        if (upids.Count == 0)
            return rows;
        var ends = await db.AuditTaskOutcomes.AsNoTracking().Where(o => upids.Contains(o.Upid)).GroupBy(o => o.Upid)
            .Select(g => new { Upid = g.Key, At = g.Max(o => o.RecordedAt) }).ToDictionaryAsync(o => o.Upid, o => o.At, ct);
        return [.. rows.Select(r => r.Upid is { } u && ends.TryGetValue(u, out var end) ? r with { CompletedAt = end } : r)];
    }

    public async Task<IReadOnlyList<AuditEntryDto>> GetGuestOperationsAsync(string datacenterId, int vmId, int limit, DateTimeOffset? since,
        CancellationToken ct)
    {
        var id = Number(vmId);
        await using var db = await contexts.CreateDbContextAsync(ct);
        // A former VM with the same number, deleted from wilco: its operations stop at its deletion.
        var deleted = await GuestDestroys(db, datacenterId).Where(a => a.EntityId == id).MaxAsync(a => (long?)a.Id, ct) ?? 0;
        return await Guests(db, datacenterId)
            .Where(a => a.EntityId == id && a.OperationNumber != null && a.Id > deleted && (since == null || a.Timestamp >= since))
            .OrderByDescending(a => a.Id)
            .Take(Math.Clamp(limit, 1, _MaxPageSize))
            .Select(_EntryDto)
            .ToListAsync(ct);
    }

    public async Task CompleteTaskAsync(string upid, bool success, string taskStatus, long? durationMs, DateTimeOffset recordedAt, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await LockChainAsync(db, ct);
        var row = new AuditTaskOutcomeRow
        {
            RecordedAt = AuditChain.StoredTime(recordedAt), Upid = TextRules.Storable(upid), Success = success, TaskStatus = TextRules.Storable(taskStatus),
            DurationMs = durationMs
        };
        var previous = await LastHashAsync(db, true, ct) ?? [.. AuditChain.Genesis];
        await NoteMissingEndAsync(db, true, previous, ct);
        row.PreviousHash = previous;
        row.Hash = AuditChain.Link(previous, row.Canonical(), vault.Key);
        db.AuditTaskOutcomes.Add(row);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        KeepInVault(() => vault.Written(true, row.Id, row.Hash!));
    }

    public async Task<AuditChainVerification> VerifyChainAsync(IReadOnlyList<byte>? knownEntriesHead, IReadOnlyList<byte>? knownOutcomesHead,
        AuditChainResume? entriesFrom, AuditChainResume? outcomesFrom, CancellationToken ct, int maxListed = AuditChainCheck.DefaultMaxListed)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        // The rows as written (table), never the read view that joins the task outcome to them. Resume: the last row already
        // verified is read again first (id >= its value), to see that it is still there.
        var entries = new AuditChainCheck(knownEntriesHead, vault.Key, entriesFrom, maxListed);
        for (var after = entriesFrom is null ? long.MinValue : entriesFrom.Id - 1;;)
        {
            var from = after;
            var batch = await db.AuditLog.FromSql($"""
                SELECT * FROM audit_log WHERE id > {from} AND "timestamp" >= '0001-01-01 00:00:00+00' AND "timestamp" < '10000-01-01 00:00:00+00' ORDER BY id LIMIT {ChainBatch}
                """).AsNoTracking().ToListAsync(ct);
            var to = batch.Count < ChainBatch ? long.MaxValue : batch[^1].Id;
            var undated = await db.Database.SqlQuery<string>($"""
                SELECT id::text || ' ' || coalesce(encode(hash, 'hex'), '-') AS "Value" FROM audit_log
                WHERE id > {from} AND id <= {to} AND NOT ("timestamp" >= '0001-01-01 00:00:00+00' AND "timestamp" < '10000-01-01 00:00:00+00')
                """).ToListAsync(ct);
            foreach (var link in InOrder(batch.Select(row => new AuditChainLink(row.Id, row.PreviousHash, row.Hash, row.Canonical(), ResumeMark(row), row.Timestamp)), undated))
                entries.Push(link);
            if (batch.Count < ChainBatch)
                break;
            after = batch[^1].Id;
        }

        var outcomes = new AuditChainCheck(knownOutcomesHead, vault.Key, outcomesFrom, maxListed);
        for (var after = outcomesFrom is null ? long.MinValue : outcomesFrom.Id - 1;;)
        {
            var from = after;
            var batch = await db.AuditTaskOutcomes.FromSql($"""
                SELECT * FROM audit_issues_taches WHERE id > {from} AND recorded_at >= '0001-01-01 00:00:00+00' AND recorded_at < '10000-01-01 00:00:00+00' ORDER BY id LIMIT {ChainBatch}
                """).AsNoTracking().ToListAsync(ct);
            var to = batch.Count < ChainBatch ? long.MaxValue : batch[^1].Id;
            var undated = await db.Database.SqlQuery<string>($"""
                SELECT id::text || ' ' || coalesce(encode(hash, 'hex'), '-') AS "Value" FROM audit_issues_taches
                WHERE id > {from} AND id <= {to} AND NOT (recorded_at >= '0001-01-01 00:00:00+00' AND recorded_at < '10000-01-01 00:00:00+00')
                """).ToListAsync(ct);
            foreach (var link in InOrder(batch.Select(row => new AuditChainLink(row.Id, row.PreviousHash, row.Hash, row.Canonical(), At: row.RecordedAt)), undated))
                outcomes.Push(link);
            if (batch.Count < ChainBatch)
                break;
            after = batch[^1].Id;
        }

        return new AuditChainVerification(entries.Finish(), outcomes.Finish());
    }

    /// <summary>
    ///     Rows of a batch, with those whose date no program can read (infinite, beyond the year 9999): never written by wilco, they are a break and not the
    ///     end of the verification.
    /// </summary>
    private static IEnumerable<AuditChainLink> InOrder(IEnumerable<AuditChainLink> rows, List<string> undated) =>
        undated.Count == 0
            ? rows
            : rows.Concat(undated.Select(text => text.Split(' ')).Select(parts => new AuditChainLink(long.Parse(parts[0], System.Globalization.CultureInfo.InvariantCulture),
                null, parts[1] == "-" ? null : Convert.FromHexString(parts[1]), []))).OrderBy(link => link.Id);

    private static (long First, long Last)? ResumeMark(AuditEntryRow row) =>
        row.Action == AuditActions.AuditChainResume && row.UserId == Auth.AppUser.System.Id ? AuditChainResumeMark.Parse(row.EntityId) : null;

    public async Task<IReadOnlyList<AuditDatacenterDto>> GetDatacentersAsync(CancellationToken ct, IReadOnlyCollection<string>? allowedDatacenters = null)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        // Last entry of each datacenter (datacenter_id, timestamp index), then its name: a renamed datacenter takes its recent name.
        var latest = await db.AuditLog.AsNoTracking()
            .Where(a => a.DatacenterId != null)
            .Where(a => allowedDatacenters == null || allowedDatacenters.Contains(a.DatacenterId!))
            .GroupBy(a => a.DatacenterId)
            .Select(g => g.Max(a => a.Id))
            .ToListAsync(ct);
        var named = await db.AuditLog.AsNoTracking()
            .Where(a => latest.Contains(a.Id))
            .Select(a => new { a.DatacenterId, a.DatacenterName })
            .ToListAsync(ct);
        return named
            .Select(a => new AuditDatacenterDto { Id = a.DatacenterId!, Name = string.IsNullOrWhiteSpace(a.DatacenterName) ? a.DatacenterId! : a.DatacenterName })
            .OrderBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(d => d.Id, StringComparer.Ordinal)
            .ToList();
    }

    public async Task<IReadOnlyList<AuditEntryDto>> GetClientHistoryAsync(string code, string datacenterId, IReadOnlyCollection<int> vmIds, int limit,
        CancellationToken ct)
    {
        var ids = vmIds.Select(Number).ToList();
        var refused = "client:" + code;
        var refusedVm = SqlLike.StartsWith(refused + "/");
        await using var db = await contexts.CreateDbContextAsync(ct);
        return await db.AuditLog.AsNoTracking()
            .Where(a => (a.EntityType == AuditEntityTypes.Client && a.EntityId == code)
                        || (a.EntityType == AuditEntityTypes.Security && (a.EntityId == refused || EF.Functions.Like(a.EntityId, refusedVm, SqlLike.Escape)))
                        || (a.DatacenterId == datacenterId && (a.EntityType == AuditEntityTypes.VirtualMachine || a.EntityType == AuditEntityTypes.Container)
                                                           && ids.Contains(a.EntityId)))
            .OrderByDescending(a => a.Id)
            .Take(Math.Clamp(limit, 1, _MaxPageSize))
            .Select(_EntryDto)
            .ToListAsync(ct);
    }

    public async Task<AuditSummaryDto> SummarizeAsync(DateTimeOffset entriesFrom, DateTimeOffset deniedFrom, int changes, CancellationToken ct,
        IReadOnlyCollection<string>? allowedDatacenters = null)
    {
        var entriesUtc = entriesFrom.ToUniversalTime();
        var deniedUtc = deniedFrom.ToUniversalTime();
        var changeActions = AdministrationOverview.ChangeActions.ToList();
        var datacenterActions = AdministrationOverview.DatacenterActions.ToList();
        var datacenterTypes = AdministrationOverview.DatacenterEntityTypes.ToList();
        await using var db = await contexts.CreateDbContextAsync(ct);
        var rows = db.AuditLog.AsNoTracking();
        if (allowedDatacenters is not null)
            rows = rows.Where(a => a.DatacenterId != null && allowedDatacenters.Contains(a.DatacenterId));

        var entries = await rows.LongCountAsync(a => a.Timestamp >= entriesUtc, ct);
        var denied = rows.Where(a => a.Action == AuditActions.AccessDenied && a.Timestamp >= deniedUtc);
        var deniedCount = await denied.CountAsync(ct);
        // Who and where: the most recent refusals are enough (the page only mentions two of each).
        var deniedRows = await denied.OrderByDescending(a => a.Id).Take(SummaryDeniedRows)
            .Select(a => new { a.UserEmail, a.UserId, a.DatacenterName, a.DatacenterId })
            .ToListAsync(ct);
        // Changes made by people (not by a background process), read in excess: identical runs are merged.
        var shown = Math.Clamp(changes, 1, _MaxPageSize);
        var system = Auth.AppUser.System.Id;
        var recent = await rows
            .Where(a => a.Success && a.UserId != system
                        && (changeActions.Contains(a.Action) || (datacenterActions.Contains(a.Action) && datacenterTypes.Contains(a.EntityType))))
            .OrderByDescending(a => a.Id)
            .Take(Math.Min(shown * ChangeRowsPerShown, _MaxPageSize))
            .Select(a => new AuditEntryDto
            {
                Id = a.Id,
                Timestamp = a.Timestamp,
                UserId = a.UserId,
                UserEmail = a.UserEmail,
                Action = a.Action,
                EntityType = a.EntityType,
                EntityId = a.EntityId,
                EntityName = a.EntityName,
                DatacenterId = a.DatacenterId,
                DatacenterName = a.DatacenterName,
                Details = a.Details,
                DetailParts = a.DetailParts,
                Success = a.Success,
                DurationMs = a.DurationMs,
                OperationNumber = a.OperationNumber
            })
            .ToListAsync(ct);

        return new AuditSummaryDto
        {
            Entries = entries,
            AccessDenied = deniedCount,
            DeniedUsers = deniedRows.Select(r => string.IsNullOrWhiteSpace(r.UserEmail) ? r.UserId : r.UserEmail)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
            DeniedDatacenters = deniedRows.Select(r => string.IsNullOrWhiteSpace(r.DatacenterName) ? r.DatacenterId : r.DatacenterName)
                .OfType<string>().Distinct(StringComparer.CurrentCultureIgnoreCase).ToList(),
            Changes = [.. AdministrationOverview.MergeChanges(recent).Take(shown)]
        };
    }

    public async Task<AuditPage> QueryAsync(AuditQuery query, CancellationToken ct)
    {
        var pageSize = Math.Clamp(query.PageSize, 1, _MaxPageSize);
        await using var db = await contexts.CreateDbContextAsync(ct);
        var rows = Filter(db.AuditLog.AsNoTracking(), query);
        if (query.Before is { } before)
            rows = rows.Where(a => a.Id < before);

        // One row more than the page: its presence says whether there are entries left, without COUNT(*) (the count, capped, is CountAsync).
        var items = await rows.OrderByDescending(a => a.Id).Take(pageSize + 1).Select(a => new AuditEntryDto
        {
            Id = a.Id,
            Timestamp = a.Timestamp,
            UserId = a.UserId,
            UserEmail = a.UserEmail,
            Action = a.Action,
            EntityType = a.EntityType,
            EntityId = a.EntityId,
            EntityName = a.EntityName,
            DatacenterId = a.DatacenterId,
            DatacenterName = a.DatacenterName,
            Details = a.Details,
            DetailParts = a.DetailParts,
            Success = a.Success,
            DurationMs = a.DurationMs,
            IpAddress = a.IpAddress,
            CorrelationId = a.CorrelationId,
            Upid = a.Upid,
            TaskStatus = a.TaskStatus,
            OperationNumber = a.OperationNumber,
            Origin = a.Origin
        }).ToListAsync(ct);

        var hasMore = items.Count > pageSize;
        if (hasMore)
            items.RemoveAt(items.Count - 1);
        return new AuditPage { Items = items, NextCursor = hasMore ? items[^1].Id : null };
    }

    public async Task<long> CountAsync(AuditQuery query, int limit, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        // Bounded count: PostgreSQL stops at limit + 1 rows, even on a log of several million entries.
        return await Filter(db.AuditLog.AsNoTracking(), query).OrderByDescending(a => a.Id).Take(Math.Max(1, limit) + 1).LongCountAsync(ct);
    }

    /// <summary>Search filters (search, correlation, user, period, modules, actions, types, datacenters), without the cursor.</summary>
    private static IQueryable<AuditEntryRow> Filter(IQueryable<AuditEntryRow> rows, AuditQuery query)
    {
        var search = query.Search?.Trim();
        if (!string.IsNullOrEmpty(search) && search.StartsWith(UpidPrefix, StringComparison.Ordinal))
        {
            // UPID pasted into the search: the Proxmox task itself (start of the UPID, literally).
            var upid = SqlLike.StartsWith(search);
            rows = rows.Where(a => a.Upid != null && EF.Functions.Like(a.Upid, upid, SqlLike.Escape));
        }
        else if (OperationNumber.SearchKey(search) is { } number)
        {
            // Operation number: full (equality), or its short form ("26A-42", end of the number); all the entries of the operation.
            // Full: equality; short form: the computed column (indexed), without scanning the log.
            rows = OperationNumber.IsFullKey(number) ? rows.Where(a => a.OperationNumber == number) : rows.Where(a => a.OperationShort == number);
        }
        else if (!string.IsNullOrEmpty(search))
        {
            var pattern = SqlLike.Contains(search);
            // Also the actions whose displayed label contains the searched word.
            var labelled = AuditDisplay.ActionsLabelled(search).ToList();
            // "12345" also finds operation "26B-12345" (end of the number).
            var sequence = OperationNumber.SequenceLikePattern(search);
            rows = rows.Where(a => labelled.Contains(a.Action) || (sequence != null && a.OperationShort != null && EF.Functions.Like(a.OperationShort, sequence)) || EF.Functions.ILike(a.UserEmail, pattern, SqlLike.Escape) || EF.Functions.ILike(a.EntityId, pattern, SqlLike.Escape)
                                   || (a.EntityName != null && EF.Functions.ILike(a.EntityName, pattern, SqlLike.Escape))
                                   // The identifier of a deleted account only remains in the detail of the row.
                                   || (a.Details != null && EF.Functions.ILike(a.Details, pattern, SqlLike.Escape))
                                   || (a.DatacenterName != null && EF.Functions.ILike(a.DatacenterName, pattern, SqlLike.Escape)));
        }

        if (!string.IsNullOrWhiteSpace(query.CorrelationId))
        {
            // The whole chain of an action: the request, its background operations, its job and its end share this identifier.
            var correlation = query.CorrelationId.Trim();
            rows = rows.Where(a => a.CorrelationId == correlation);
        }

        if (!string.IsNullOrWhiteSpace(query.User))
        {
            var pattern = SqlLike.Contains(query.User);
            rows = rows.Where(a => EF.Functions.ILike(a.UserEmail, pattern, SqlLike.Escape) || EF.Functions.ILike(a.UserId, pattern, SqlLike.Escape));
        }

        if (query.From is { } from)
        {
            var fromUtc = from.ToUniversalTime();
            rows = rows.Where(a => a.Timestamp >= fromUtc);
        }

        if (query.To is { } to)
        {
            var toUtc = to.ToUniversalTime();
            rows = rows.Where(a => a.Timestamp < toUtc);
        }

        // Multiple-choice filters: the old single-value parameter and the list add up; an entry passes if it carries one of the values.
        // Actions narrow down the modules (the interface only offers the actions of the ticked modules): they take precedence. An unknown
        // module filters nothing.
        var actions = FilterValues.Merge(query.Action, query.Actions);
        var moduleActions = FilterValues.Merge(query.Module, query.Modules)
            .SelectMany(module => AuditModules.Actions.TryGetValue(module, out var list) ? list : [])
            .Distinct(StringComparer.Ordinal)
            .ToList();
        if (actions.Count > 0)
            rows = rows.Where(a => actions.Contains(a.Action));
        else if (moduleActions.Count > 0)
            rows = rows.Where(a => moduleActions.Contains(a.Action));

        var entityTypes = FilterValues.Merge(query.EntityType, query.EntityTypes);
        if (entityTypes.Count > 0)
            rows = rows.Where(a => entityTypes.Contains(a.EntityType));
        var datacenters = FilterValues.Merge(query.DatacenterId, query.DatacenterIds);
        if (datacenters.Count > 0)
            rows = rows.Where(a => a.DatacenterId != null && datacenters.Contains(a.DatacenterId));
        if (query.AllowedDatacenters is { } allowed)
            rows = rows.Where(a => a.DatacenterId != null && allowed.Contains(a.DatacenterId));
        if (query.FailuresOnly)
            rows = rows.Where(a => !a.Success);
        // Origin (the screen also counts the older entries, without an origin) and hidden sign-ins.
        if (query.Origins is { Count: > 0 } origins)
        {
            var wanted = origins.Where(o => AuditOrigins.All.Contains(o)).ToList();
            var withUi = wanted.Contains(AuditOrigins.Ui);
            if (wanted.Count > 0)
                rows = rows.Where(a => (a.Origin != null && wanted.Contains(a.Origin)) || (withUi && a.Origin == null));
        }

        // Only successful sign-ins are left out: a sign-in failure stays visible.
        if (query.HideLogins)
            rows = rows.Where(a => a.Action != AuditActions.LocalLogin || !a.Success);
        if (!string.IsNullOrWhiteSpace(query.EntityId))
        {
            var entityId = query.EntityId.Trim();
            rows = rows.Where(a => a.EntityId == entityId);
        }

        if (query.Roles is { Count: > 0 } roles)
            rows = rows.Where(RolePredicate(roles, query.RoleNames ?? []));
        return rows;
    }

    /// <summary>
    ///     Role given or removed ("Role" filter): the detail starts with the name of the built-in role ("Bloqué sur tout"), or carries the identifier
    ///     of a custom role ("Support expert (equipe-support) sur …", AuditDisplay.RightDetails).
    /// </summary>
    private static Expression<Func<AuditEntryRow, bool>> RolePredicate(IReadOnlyList<string> roles, IReadOnlyList<string> names)
    {
        var patterns = roles.Select((id, i) => SqlLike.StartsWith($"{(i < names.Count ? names[i] : id)} sur "))
            .Concat(roles.Select(id => SqlLike.Contains($"({id}) sur ")))
            .ToList();
        var row = Expression.Parameter(typeof(AuditEntryRow), "a");
        Expression? any = null;
        foreach (var pattern in patterns)
        {
            Expression<Func<AuditEntryRow, bool>> one = a => a.Details != null && EF.Functions.ILike(a.Details, pattern, SqlLike.Escape);
            var body = new ParameterSwap(one.Parameters[0], row).Visit(one.Body);
            any = any is null ? body : Expression.OrElse(any, body);
        }

        Expression<Func<AuditEntryRow, bool>> granted = a => a.Action == AuditActions.RightGrant || a.Action == AuditActions.RightRevoke;
        return Expression.Lambda<Func<AuditEntryRow, bool>>(Expression.AndAlso(new ParameterSwap(granted.Parameters[0], row).Visit(granted.Body), any!), row);
    }

    private sealed class ParameterSwap(ParameterExpression from, ParameterExpression to) : ExpressionVisitor
    {
        protected override Expression VisitParameter(ParameterExpression node) => node == from ? to : base.VisitParameter(node);
    }
}
