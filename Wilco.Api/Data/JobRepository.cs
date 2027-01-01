using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using Entities.Localization;
using Entities.Models;
using Entities.Services;
using Microsoft.EntityFrameworkCore;

namespace Wilco.Api.Data;

/// <summary>Job history in PostgreSQL. The JobRunner memory remains the real-time reference; the database survives restarts.</summary>
public interface IJobRepository
{
    /// <summary>Writes the whole job: creation, or update of its state, its subtasks and all its steps.</summary>
    Task SaveAsync(JobDto job, CancellationToken ct);

    /// <summary>Updates a step of an already written job (no effect otherwise).</summary>
    Task SaveStepAsync(string jobId, JobStepDto step, CancellationToken ct);

    /// <summary>Updates a subtask of an already written job (no effect otherwise).</summary>
    Task SavePhaseAsync(string jobId, JobPhaseDto phase, CancellationToken ct);

    /// <summary>Replaces the technical output of a step.</summary>
    Task SaveStepOutputAsync(string jobId, int index, IReadOnlyList<string> lines, CancellationToken ct);

    /// <summary>Technical output of a step (empty if it has none).</summary>
    Task<IReadOnlyList<string>> GetStepOutputAsync(string jobId, int index, CancellationToken ct);

    /// <summary>Adds an event to the log of a step (text already masked of secrets).</summary>
    Task AddStepEventAsync(string jobId, JobJournalEvent entry, CancellationToken ct);

    /// <summary>Log events of the steps of a job (oldest first), by step number.</summary>
    Task<IReadOnlyDictionary<int, IReadOnlyList<JobJournalEvent>>> GetStepEventsAsync(string jobId, CancellationToken ct);

    /// <summary>Technical output of each step of a job that has one, by step number.</summary>
    Task<IReadOnlyDictionary<int, IReadOnlyList<string>>> GetStepOutputsAsync(string jobId, CancellationToken ct);

    Task<JobDto?> GetAsync(string id, CancellationToken ct);

    /// <summary>Most recent jobs, steps included.</summary>
    Task<IReadOnlyList<JobDto>> GetRecentAsync(int count, CancellationToken ct);

    /// <summary>Jobs still "running" (or waiting for a person) in the database and started before <paramref name="startedBefore" />, steps included.</summary>
    Task<IReadOnlyList<JobDto>> GetUnfinishedAsync(DateTimeOffset startedBefore, CancellationToken ct);

    /// <summary>Page of the history, most recent first.</summary>
    Task<JobPage> SearchAsync(JobQuery query, CancellationToken ct);

    /// <summary>Jobs of which a step started one of these Proxmox tasks: UPID → (identifier, job title).</summary>
    Task<IReadOnlyDictionary<string, (string JobId, string Title, bool Passed)>> FindByUpidsAsync(IReadOnlyCollection<string> upids, CancellationToken ct);

    /// <summary>
    ///     Numbers of the operations that started these Proxmox tasks: that of the audit entry carrying the UPID, otherwise that of the job of
    ///     which the task is a step; UPID → number, for those that have one.
    /// </summary>
    Task<IReadOnlyDictionary<string, string>> FindOperationNumbersAsync(IReadOnlyCollection<string> upids, CancellationToken ct);

    /// <summary>Deletes the finished jobs started before <paramref name="cutoff" />, steps included; returns their number.</summary>
    Task<int> PurgeAsync(DateTimeOffset cutoff, CancellationToken ct);
}

internal sealed class JobRepository(IDbContextFactory<WilcoDbContext> contexts, IAuditRepository audit) : IJobRepository
{
    /// <summary>Beyond this, a requested page has no rows anyway (and the offset stays an integer).</summary>
    private const int MaxPage = 1_000_000;

    public async Task SaveAsync(JobDto job, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = await db.Jobs.Include(j => j.Steps).FirstOrDefaultAsync(j => j.Id == job.Id, ct);
        if (row is null)
            db.Jobs.Add(JobRows.ToRow(job));
        else
            JobRows.CopyTo(job, row);

        if (job.Phases.Count > 0)
        {
            var phases = await db.JobPhases.Where(p => p.JobId == job.Id).ToListAsync(ct);
            foreach (var phase in job.Phases.Select(JobRows.Clean))
            {
                var target = phases.FirstOrDefault(p => p.Index == phase.Index);
                if (target is null)
                {
                    target = new JobPhaseRow { JobId = job.Id, Index = phase.Index, Label = phase.Label };
                    db.JobPhases.Add(target);
                }

                JobRows.CopyTo(phase, target);
            }
        }

        await db.SaveChangesAsync(ct);
    }

    public async Task SaveStepAsync(string jobId, JobStepDto step, CancellationToken ct)
    {
        var clean = JobRows.Clean(step);
        var manual = JobRows.ManualJson(clean.Manual);
        await using var db = await contexts.CreateDbContextAsync(ct);
        await db.JobSteps.Where(s => s.JobId == jobId && s.Index == clean.Index)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.State, clean.State)
                .SetProperty(x => x.Upid, clean.Upid)
                .SetProperty(x => x.Message, clean.Message)
                .SetProperty(x => x.StartedAt, clean.StartedAt)
                .SetProperty(x => x.EndedAt, clean.EndedAt)
                .SetProperty(x => x.Manual, manual)
                .SetProperty(x => x.HasOutput, clean.HasOutput)
                .SetProperty(x => x.Texts, JobRows.TextsJson(clean)), ct);
    }

    public async Task SavePhaseAsync(string jobId, JobPhaseDto phase, CancellationToken ct)
    {
        var clean = JobRows.Clean(phase);
        await using var db = await contexts.CreateDbContextAsync(ct);
        await db.JobPhases.Where(p => p.JobId == jobId && p.Index == clean.Index)
            .ExecuteUpdateAsync(p => p.SetProperty(x => x.State, clean.State)
                .SetProperty(x => x.Planned, clean.Planned)
                .SetProperty(x => x.AwaitingDecision, clean.AwaitingDecision)
                .SetProperty(x => x.ContinuedBy, clean.ContinuedBy)
                .SetProperty(x => x.Message, clean.Message)
                .SetProperty(x => x.StartedAt, clean.StartedAt)
                .SetProperty(x => x.EndedAt, clean.EndedAt)
                .SetProperty(x => x.Texts, JobRows.TextsJson(clean)), ct);
    }

    public async Task SaveStepOutputAsync(string jobId, int index, IReadOnlyList<string> lines, CancellationToken ct)
    {
        var text = TextRules.Storable(string.Join('\n', lines));
        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = await db.JobStepOutputs.FirstOrDefaultAsync(o => o.JobId == jobId && o.Index == index, ct);
        if (row is null)
            db.JobStepOutputs.Add(new JobStepOutputRow { JobId = jobId, Index = index, Text = text });
        else
            row.Text = text;
        await db.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyList<string>> GetStepOutputAsync(string jobId, int index, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var text = await db.JobStepOutputs.AsNoTracking().Where(o => o.JobId == jobId && o.Index == index).Select(o => o.Text).FirstOrDefaultAsync(ct);
        return string.IsNullOrEmpty(text) ? [] : text.Split('\n');
    }

    public async Task AddStepEventAsync(string jobId, JobJournalEvent entry, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        db.JobStepEvents.Add(new JobStepEventRow
        {
            JobId = jobId, Index = entry.Step, At = AuditChain.StoredTime(entry.At), Kind = entry.Kind,
            Text = JobRows.Truncate(entry.Text, JobRows.MessageMaxLength), Upid = JobRows.Truncate(entry.Upid, JobRows.UpidMaxLength)
        });
        await db.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyDictionary<int, IReadOnlyList<JobJournalEvent>>> GetStepEventsAsync(string jobId, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var rows = await db.JobStepEvents.AsNoTracking().Where(e => e.JobId == jobId).OrderBy(e => e.At).ThenBy(e => e.Id).ToListAsync(ct);
        return rows.GroupBy(e => e.Index).ToDictionary(g => g.Key,
            g => (IReadOnlyList<JobJournalEvent>)g.Select(e => new JobJournalEvent(e.Index, e.At, e.Kind, e.Text, e.Upid)).ToList());
    }

    public async Task<IReadOnlyDictionary<int, IReadOnlyList<string>>> GetStepOutputsAsync(string jobId, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var rows = await db.JobStepOutputs.AsNoTracking().Where(o => o.JobId == jobId).ToListAsync(ct);
        return rows.Where(r => r.Text.Length > 0).ToDictionary(r => r.Index, r => (IReadOnlyList<string>)r.Text.Split('\n'));
    }

    public async Task<JobDto?> GetAsync(string id, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = await db.Jobs.AsNoTracking().Include(j => j.Steps).FirstOrDefaultAsync(j => j.Id == id, ct);
        if (row is null)
            return null;
        var phases = await db.JobPhases.AsNoTracking().Where(p => p.JobId == id).ToListAsync(ct);
        return JobRows.ToDto(row, phases);
    }

    public async Task<IReadOnlyList<JobDto>> GetRecentAsync(int count, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        await using var view = await OneViewAsync(db, ct);
        var rows = await db.Jobs.AsNoTracking().OrderByDescending(j => j.StartedAt).ThenByDescending(j => j.Id).Take(count)
            .Include(j => j.Steps).AsSplitQuery().ToListAsync(ct);
        return await WithPhasesAsync(db, rows, ct);
    }

    public async Task<IReadOnlyList<JobDto>> GetUnfinishedAsync(DateTimeOffset startedBefore, CancellationToken ct)
    {
        var before = startedBefore.ToUniversalTime();
        await using var db = await contexts.CreateDbContextAsync(ct);
        await using var view = await OneViewAsync(db, ct);
        var rows = await db.Jobs.AsNoTracking().Include(j => j.Steps)
            .Where(j => (j.State == JobState.Running || j.State == JobState.Pending || j.State == JobState.Waiting) && j.StartedAt < before)
            .AsSplitQuery().ToListAsync(ct);
        return await WithPhasesAsync(db, rows, ct);
    }

    public async Task<JobPage> SearchAsync(JobQuery query, CancellationToken ct)
    {
        var pageSize = Math.Clamp(query.PageSize, 1, JobQuery.MaxPageSize);
        var page = Math.Clamp(query.Page, 1, MaxPage);
        await using var db = await contexts.CreateDbContextAsync(ct);
        await using var view = await OneViewAsync(db, ct);
        var rows = db.Jobs.AsNoTracking();

        // Multiple-choice filters: the old single-value parameter and the list add up; a job passes if it carries one of the values.
        var tools = FilterValues.Merge(query.Tool, query.Tools);
        if (tools.Count > 0)
            rows = rows.Where(j => tools.Contains(j.Tool));

        // Without "includeReads" ("Report reads" filter of the Tasks page): report re-readings excluded, except when failed.
        if (JobRules.HidesReads(query.IncludeReads, tools))
        {
            var visibleReads = JobRules.VisibleReadStates.ToList();
            rows = rows.Where(j => j.Tool != ToolIds.ReportRead || visibleReads.Contains(j.State));
        }

        var states = FilterValues.Merge(query.State, query.States);
        if (states.Count > 0)
            rows = rows.Where(j => states.Contains(j.State));

        // Restricted person (Permissions page): jobs of the datacenters they read entirely, and their own.
        if (query.Scope is { } scope)
        {
            var visible = scope.DatacenterIds.ToList();
            var mine = scope.RequestedById;
            rows = rows.Where(j => visible.Contains(j.DatacenterId) || (mine != null && j.RequestedById == mine));
        }

        var datacenters = FilterValues.Merge(query.DatacenterId, query.DatacenterIds);
        if (datacenters.Count > 0)
            rows = rows.Where(j => datacenters.Contains(j.DatacenterId));

        if (!string.IsNullOrWhiteSpace(query.RequestedBy))
        {
            var pattern = SqlLike.Contains(query.RequestedBy);
            rows = rows.Where(j => EF.Functions.ILike(j.RequestedBy, pattern, SqlLike.Escape)
                                   || (j.RequestedById != null && EF.Functions.ILike(j.RequestedById, pattern, SqlLike.Escape)));
        }

        if (OperationNumber.SearchKey(query.Search) is { } number)
        {
            // Operation number: full (equality), or its short form ("26A-42", end of the number).
            // Full: equality; short form: the computed column (indexed).
            rows = OperationNumber.IsFullKey(number) ? rows.Where(j => j.OperationNumber == number) : rows.Where(j => j.OperationShort == number);
        }
        else if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var pattern = SqlLike.Contains(query.Search);
            // Title, or the step of a VM ("Start compta2"): a grouped job is found by the name of one of its VMs.
            // The texts in each language too: a job started in French is found by its English title.
            // "12345" also finds operation "26B-12345" (end of the number).
            var sequence = OperationNumber.SequenceLikePattern(query.Search);
            rows = rows.Where(j => (sequence != null && j.OperationShort != null && EF.Functions.Like(j.OperationShort, sequence))
                                   || EF.Functions.ILike(j.Title, pattern, SqlLike.Escape) || (j.Texts != null && EF.Functions.ILike(j.Texts, pattern, SqlLike.Escape))
                                   || j.Steps.Any(s => EF.Functions.ILike(s.Label, pattern, SqlLike.Escape)
                                                       || (s.Texts != null && EF.Functions.ILike(s.Texts, pattern, SqlLike.Escape))));
        }

        if (query.From is { } from)
        {
            var fromUtc = from.ToUniversalTime();
            rows = rows.Where(j => j.StartedAt >= fromUtc);
        }

        if (query.To is { } to)
        {
            var toUtc = to.ToUniversalTime();
            rows = rows.Where(j => j.StartedAt < toUtc);
        }

        var total = await rows.CountAsync(ct);
        // The steps only serve the counts of the row: read with the page, without duplicating its jobs (separate query).
        // Running jobs always on top, even if they started before others already finished.
        var items = await rows
            .OrderBy(j => j.State == JobState.Running || j.State == JobState.Pending || j.State == JobState.Waiting ? 0 : 1)
            .ThenByDescending(j => j.StartedAt).ThenByDescending(j => j.Id)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Include(j => j.Steps).AsSplitQuery().ToListAsync(ct);
        var jobs = await WithPhasesAsync(db, items, ct);
        return new JobPage { Items = jobs.Select(JobRules.Summary).ToList(), Total = total, Page = page, PageSize = pageSize };
    }

    public async Task<IReadOnlyDictionary<string, string>> FindOperationNumbersAsync(IReadOnlyCollection<string> upids, CancellationToken ct)
    {
        var wanted = upids.Where(u => !string.IsNullOrEmpty(u) && u.Length <= JobRows.UpidMaxLength).Distinct(StringComparer.Ordinal).ToList();
        if (wanted.Count == 0)
            return new Dictionary<string, string>(StringComparer.Ordinal);

        // Log read through the audit (separate accounts): first entry of the task, that of its start; job steps with the application account.
        var numbers = new Dictionary<string, string>(await audit.FindNumbersByUpidsAsync(wanted, ct), StringComparer.Ordinal);

        var rest = wanted.Where(u => !numbers.ContainsKey(u)).ToList();
        if (rest.Count == 0)
            return numbers;
        await using var db = await contexts.CreateDbContextAsync(ct);
        var steps = await db.JobSteps.AsNoTracking()
            .Where(s => s.Upid != null && rest.Contains(s.Upid))
            .Join(db.Jobs.AsNoTracking().Where(j => j.OperationNumber != null), s => s.JobId, j => j.Id, (s, j) => new { s.Upid, j.OperationNumber })
            .ToListAsync(ct);
        foreach (var step in steps)
            numbers.TryAdd(step.Upid!, step.OperationNumber!);
        return numbers;
    }

    public async Task<IReadOnlyDictionary<string, (string JobId, string Title, bool Passed)>> FindByUpidsAsync(IReadOnlyCollection<string> upids, CancellationToken ct)
    {
        var wanted = upids.Where(u => !string.IsNullOrEmpty(u) && u.Length <= JobRows.UpidMaxLength).Distinct(StringComparer.Ordinal).ToList();
        if (wanted.Count == 0)
            return new Dictionary<string, (string, string, bool)>(StringComparer.Ordinal);

        await using var db = await contexts.CreateDbContextAsync(ct);
        var links = await db.JobSteps.AsNoTracking()
            .Where(s => s.Upid != null && wanted.Contains(s.Upid))
            .Join(db.Jobs.AsNoTracking(), s => s.JobId, j => j.Id, (s, j) => new { s.Upid, s.State, StepTexts = s.Texts, j.Id, j.Title, j.Texts })
            .ToListAsync(ct);
        // Title in the reader's language; "skipped" step (its stopped task is not a failure).
        return links.GroupBy(l => l.Upid!, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => (g.First().Id, ResourceTexts.Pick(g.First().Title, JobRows.Texts(g.First().Texts, "title")),
                g.First().State == JobState.Skipped && JobRows.Texts(g.First().StepTexts, "passed") is not null), StringComparer.Ordinal);
    }

    public async Task<int> PurgeAsync(DateTimeOffset cutoff, CancellationToken ct)
    {
        var before = cutoff.ToUniversalTime();
        await using var db = await contexts.CreateDbContextAsync(ct);
        // Steps, subtasks and outputs deleted by the database (cascading foreign keys); a running job is never purged.
        return await db.Jobs
            .Where(j => j.State != JobState.Running && j.State != JobState.Pending && j.State != JobState.Waiting && j.StartedAt < before)
            .ExecuteDeleteAsync(ct);
    }

    /// <summary>
    ///     Jobs, then steps, then subtasks: queries of the same view of the database. Otherwise a job that starts between two of them moves the page
    ///     under the second, and the others lose their steps. Read only: left without a commit.
    /// </summary>
    private static Task<Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction> OneViewAsync(WilcoDbContext db, CancellationToken ct) =>
        db.Database.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, ct);

    /// <summary>Subtasks of the read jobs (one query for all), then DTOs.</summary>
    private static async Task<IReadOnlyList<JobDto>> WithPhasesAsync(WilcoDbContext db, IReadOnlyList<JobRow> rows, CancellationToken ct)
    {
        if (rows.Count == 0)
            return [];
        var ids = rows.Select(r => r.Id).ToList();
        var phases = (await db.JobPhases.AsNoTracking().Where(p => ids.Contains(p.JobId)).ToListAsync(ct))
            .ToLookup(p => p.JobId, StringComparer.Ordinal);
        return rows.Select(r => JobRows.ToDto(r, phases[r.Id].ToList())).ToList();
    }
}

/// <summary>
///     Rows ↔ DTOs of the jobs (pure core, tested). Dates brought back to UTC (timestamptz); texts longer than their column truncated,
///     without U+0000, so that a write is never refused.
/// </summary>
internal static class JobRows
{
    public const int TitleMaxLength = 300;
    public const int LabelMaxLength = 300;
    public const int MessageMaxLength = 2000;
    public const int UpidMaxLength = 300;
    public const int NameMaxLength = 100;
    public const int UserMaxLength = 200;
    public const int CorrelationMaxLength = 100;
    public const int OriginMaxLength = JobRules.MaxOriginLength;

    /// <summary>Resume data of a job (maintenance request and its machines, in JSON; unlimited column): beyond that, the job is not resumed.</summary>
    public const int ResumeDataMaxLength = 2_000_000;

    /// <summary>Context of a manual action kept (end of the output that caused it).</summary>
    public const int ManualContextMaxLength = 8000;

    private static readonly JsonSerializerOptions _Json = new(JsonSerializerDefaults.Web) { Converters = { new StorableTextConverter() } };

    public static JobRow ToRow(JobDto job)
    {
        var row = new JobRow { Id = job.Id, Tool = job.Tool, Title = "", DatacenterId = job.DatacenterId };
        CopyTo(job, row);
        return row;
    }

    /// <summary>Copies the job onto its row (new, or tracked by EF): job fields, steps updated or added.</summary>
    public static void CopyTo(JobDto job, JobRow row)
    {
        row.Tool = job.Tool;
        row.Title = Truncate(job.Title, TitleMaxLength);
        row.DatacenterId = job.DatacenterId;
        row.DatacenterName = Truncate(job.DatacenterName, NameMaxLength);
        row.RequestedBy = Truncate(job.RequestedBy, UserMaxLength);
        row.RequestedById = Truncate(job.RequestedById, UserMaxLength);
        row.CorrelationId = Truncate(job.CorrelationId, CorrelationMaxLength);
        row.StartedAt = AuditChain.StoredTime(job.StartedAt);
        row.EndedAt = Stored(job.EndedAt);
        row.State = job.State;
        row.Parallelism = job.Parallelism;
        row.Origin = JobRules.SafeOrigin(job.Origin);
        // Given at start, never changed or erased.
        row.OperationNumber ??= job.OperationNumber;
        row.ResumedBy = Truncate(job.ResumedBy, UserMaxLength);
        row.ResumedAt = Stored(job.ResumedAt);
        row.ArmedUntil = Stored(job.ArmedUntil);
        row.ResumeData = job.ResumeData is { Length: <= ResumeDataMaxLength } data ? TextRules.Storable(data) : null;
        row.Texts = TextsJson(("title", job.TitleTexts));

        foreach (var step in job.Steps.Select(Clean))
        {
            var target = row.Steps.FirstOrDefault(s => s.Index == step.Index);
            if (target is null)
            {
                target = new JobStepRow { JobId = job.Id, Index = step.Index, Label = step.Label };
                row.Steps.Add(target);
            }

            target.Label = step.Label;
            target.State = step.State;
            target.Upid = step.Upid;
            target.Message = step.Message;
            target.StartedAt = step.StartedAt;
            target.EndedAt = step.EndedAt;
            target.Phase = step.Phase;
            target.Manual = ManualJson(step.Manual);
            target.HasOutput = step.HasOutput;
            target.Texts = TextsJson(step);
        }
    }

    /// <summary>Copies a subtask (already cleaned) onto its row.</summary>
    public static void CopyTo(JobPhaseDto phase, JobPhaseRow row)
    {
        row.Label = phase.Label;
        row.Description = phase.Description;
        row.Group = phase.Group;
        row.State = phase.State;
        row.Parallelism = phase.Parallelism;
        row.Blocking = phase.Blocking;
        row.Planned = phase.Planned;
        row.AwaitingDecision = phase.AwaitingDecision;
        row.ContinuedBy = phase.ContinuedBy;
        row.Message = phase.Message;
        row.StartedAt = phase.StartedAt;
        row.EndedAt = phase.EndedAt;
        row.Texts = TextsJson(phase);
    }

    public static JobDto ToDto(JobRow row) => ToDto(row, []);

    public static JobDto ToDto(JobRow row, IReadOnlyList<JobPhaseRow> phases) => new()
    {
        Id = row.Id,
        Tool = row.Tool,
        Title = row.Title,
        DatacenterId = row.DatacenterId,
        DatacenterName = row.DatacenterName,
        RequestedBy = row.RequestedBy,
        RequestedById = row.RequestedById,
        CorrelationId = row.CorrelationId,
        StartedAt = row.StartedAt,
        EndedAt = row.EndedAt,
        State = row.State,
        Parallelism = row.Parallelism,
        Origin = row.Origin,
        OperationNumber = row.OperationNumber,
        ResumedBy = row.ResumedBy,
        ResumedAt = row.ResumedAt,
        ArmedUntil = row.ArmedUntil,
        ResumeData = row.ResumeData,
        TitleTexts = Texts(row.Texts, "title"),
        Steps = row.Steps.OrderBy(s => s.Index).Select(s =>
        {
            var texts = Fields(s.Texts);
            return new JobStepDto
            {
                Index = s.Index, Label = s.Label, State = s.State, Upid = s.Upid, Message = s.Message, StartedAt = s.StartedAt, EndedAt = s.EndedAt,
                Phase = s.Phase, Manual = Manual(s.Manual), HasOutput = s.HasOutput, LabelTexts = texts?.GetValueOrDefault("label"),
                MessageTexts = texts?.GetValueOrDefault("message"), Passed = texts?.GetValueOrDefault("passed") is not null
            };
        }).ToList(),
        Phases = phases.Count == 0 ? (IReadOnlyList<JobPhaseDto>)[] : phases.OrderBy(p => p.Index).Select(p =>
        {
            var texts = Fields(p.Texts);
            return new JobPhaseDto
            {
                Index = p.Index, Label = p.Label, Description = p.Description, Group = p.Group, State = p.State, Parallelism = p.Parallelism,
                Blocking = p.Blocking, Planned = p.Planned, AwaitingDecision = p.AwaitingDecision, ContinuedBy = p.ContinuedBy, Message = p.Message,
                StartedAt = p.StartedAt, EndedAt = p.EndedAt, LabelTexts = texts?.GetValueOrDefault("label"),
                DescriptionTexts = texts?.GetValueOrDefault("description"), MessageTexts = texts?.GetValueOrDefault("message")
            };
        }).ToList()
    };

    /// <summary>The last <paramref name="length" /> characters, without the second half of a character cut in two.</summary>
    private static string End(string text, int length) => char.IsLowSurrogate(text[^length]) ? text[^(length - 1)..] : text[^length..];

    /// <summary>Step ready to write: texts at the size of their column, dates in UTC.</summary>
    public static JobStepDto Clean(JobStepDto step) => step with
    {
        Label = Truncate(step.Label, LabelMaxLength),
        Upid = Truncate(step.Upid, UpidMaxLength),
        Message = Truncate(step.Message, MessageMaxLength),
        StartedAt = Stored(step.StartedAt),
        EndedAt = Stored(step.EndedAt),
        Manual = step.Manual is null ? null : step.Manual with
        {
            Instruction = Truncate(step.Manual.Instruction, MessageMaxLength),
            Command = Truncate(step.Manual.Command, MessageMaxLength),
            // The end of the output is the useful part: the question asked.
            Context = step.Manual.Context is { Length: > ManualContextMaxLength } context ? "…" + End(context, ManualContextMaxLength - 1) : step.Manual.Context,
            ResolvedBy = Truncate(step.Manual.ResolvedBy, UserMaxLength),
            RequestedAt = step.Manual.RequestedAt?.ToUniversalTime(),
            ResolvedAt = step.Manual.ResolvedAt?.ToUniversalTime()
        }
    };

    /// <summary>Subtask ready to write: texts at the size of their column, dates in UTC.</summary>
    public static JobPhaseDto Clean(JobPhaseDto phase) => phase with
    {
        Label = Truncate(phase.Label, LabelMaxLength),
        Description = Truncate(phase.Description, MessageMaxLength),
        Group = Truncate(phase.Group, LabelMaxLength),
        ContinuedBy = Truncate(phase.ContinuedBy, UserMaxLength),
        Message = Truncate(phase.Message, MessageMaxLength),
        StartedAt = Stored(phase.StartedAt),
        EndedAt = Stored(phase.EndedAt)
    };

    /// <summary>Label and message of a step in each language ("Texts" column), null if they have none.</summary>
    public static string? TextsJson(JobStepDto step) =>
        TextsJson(("label", step.LabelTexts), ("message", step.MessageTexts), ("passed", step.Passed ? _PassedMarker : null));

    /// <summary>
    ///     "Step skipped" (<see cref="JobStepDto.Passed" />) kept in the "Texts" column under the "passed" field (avoids a column and
    ///     its migration); the value is not used.
    /// </summary>
    private static readonly IReadOnlyDictionary<string, string> _PassedMarker = new Dictionary<string, string> { ["fr"] = "1" };

    /// <summary>Label, description and result of a subtask in each language ("Texts" column), null if they have none.</summary>
    public static string? TextsJson(JobPhaseDto phase) =>
        TextsJson(("label", phase.LabelTexts), ("description", phase.DescriptionTexts), ("message", phase.MessageTexts));

    /// <summary>Texts in each language, by field ("title", "label"…), in JSON; null if no field has any.</summary>
    public static string? TextsJson(params (string Field, IReadOnlyDictionary<string, string>? Texts)[] fields)
    {
        var present = fields.Where(f => f.Texts is { Count: > 0 }).ToDictionary(f => f.Field, f => f.Texts!, StringComparer.Ordinal);
        return present.Count == 0 ? null : JsonSerializer.Serialize(present, _Json);
    }

    /// <summary>Texts of a field read back; unreadable JSON or an absent field gives null (the text alone).</summary>
    public static IReadOnlyDictionary<string, string>? Texts(string? json, string field) => Fields(json)?.GetValueOrDefault(field);

    /// <summary>All the fields of a "Texts" column read back once; null if empty or unreadable.</summary>
    private static Dictionary<string, Dictionary<string, string>>? Fields(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;
        try
        {
            return JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, string>>>(json, _Json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Manual action in JSON ("Manual" column), null for an ordinary step.</summary>
    public static string? ManualJson(JobManualActionDto? manual) => manual is null ? null : JsonSerializer.Serialize(manual, _Json);

    /// <summary>Manual action read back; unreadable JSON (column edited by hand) does not prevent reading the job.</summary>
    public static JobManualActionDto? Manual(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;
        try
        {
            return JsonSerializer.Deserialize<JobManualActionDto>(json, _Json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Text the database accepts, cut at <paramref name="max" /> characters, final "…" included.</summary>
    [return: NotNullIfNotNull(nameof(value))]
    public static string? Truncate(string? value, int max) =>
        value is null || value.Length <= max ? TextRules.Storable(value) : string.Concat(TextRules.Storable(value).AsSpan(0, TextRules.SafeCut(value, max - 1)), "…");

    /// <summary>Date as the database keeps it: a finer one would count as a change at each save.</summary>
    private static DateTimeOffset? Stored(DateTimeOffset? value) => value is { } date ? AuditChain.StoredTime(date) : null;
}
