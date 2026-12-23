using System.Text.RegularExpressions;
using Entities.Models;
using Entities.Services;
using Wilco.Api.Data;

namespace Wilco.Api.Services;

/// <summary>Request to run the checks: all blocks (<see cref="Targets" /> null) or some datacenters / PBS servers.</summary>
internal sealed record HealthRunRequest(HealthTrigger Trigger, string? RequestedBy, IReadOnlySet<string>? Targets)
{
    public static HealthRunRequest All(HealthTrigger trigger, string? requestedBy = null) => new(trigger, requestedBy, null);

    /// <summary>Is this request already covered by <paramref name="running" /> (same blocks, or more)?</summary>
    public bool CoveredBy(HealthRunRequest running) =>
        running.Targets is null || (Targets is not null && Targets.IsSubsetOf(running.Targets));

    /// <summary>Request that covers both (trigger and requester of the first).</summary>
    public HealthRunRequest Merge(HealthRunRequest other) =>
        Targets is null || other.Targets is null ? this with { Targets = null } : this with { Targets = Targets.Union(other.Targets, StringComparer.Ordinal).ToHashSet(StringComparer.Ordinal) };
}

/// <summary>
///     Scheduling of the checks (pure core): the next automatic run falls one interval after the start of the last
///     complete run (automatic or manual), or after the API startup if there has never been one; with a "Check
///     time", at that time at the latest (the first that follows). Read again at each wait: a changed setting applies at once, and
///     a deadline already passed starts the run right away.
/// </summary>
internal static class HealthSchedule
{
    public static DateTimeOffset NextRun(DateTimeOffset? lastFullStartedAt, DateTimeOffset apiStartedAt, long intervalHours, TimeOnly? at = null,
        TimeZoneInfo? zone = null)
    {
        var from = lastFullStartedAt ?? apiStartedAt;
        var next = from + TimeSpan.FromHours(Math.Max(1, intervalHours));
        return at is { } time && zone is not null && HostBackupRules.NextSlot(from, zone, time) is var slot && slot < next ? slot : next;
    }

    /// <summary>Wait until the deadline (zero if it has passed).</summary>
    public static TimeSpan Delay(DateTimeOffset now, DateTimeOffset next) => next > now ? next - now : TimeSpan.Zero;
}

/// <summary>
///     A single run at a time (core without input/output): a request already covered by the run in progress joins it (same
///     result); otherwise it waits for the end of that one, grouped with the other pending requests into a single following run.
/// </summary>
internal sealed class HealthRunQueue<TResult>(Func<HealthRunRequest, Task<TResult>> execute)
{
    private readonly Lock _Lock = new();
    private (HealthRunRequest Request, Task<TResult> Task)? _Current;
    private (HealthRunRequest Request, TaskCompletionSource<TResult> Completion)? _Next;

    /// <summary>Request being run, null if nothing is running.</summary>
    public HealthRunRequest? Running
    {
        get
        {
            lock (_Lock)
                return _Current?.Request;
        }
    }

    /// <param name="request">Blocks to check.</param>
    /// <param name="fresh">Never covered by the run in progress (it read the previous state): queued next, merged with the following one.</param>
    public Task<TResult> RunAsync(HealthRunRequest request, bool fresh = false)
    {
        lock (_Lock)
        {
            if (!fresh && _Current is { } current && request.CoveredBy(current.Request))
                return current.Task;
            if (_Current is null)
                return Start(request);
            if (_Next is { } next)
            {
                _Next = (next.Request.Merge(request), next.Completion);
                return next.Completion.Task;
            }

            var completion = new TaskCompletionSource<TResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            _Next = (request, completion);
            return completion.Task;
        }
    }

    // Under lock. Task.Run: the run never starts under the lock (it may itself consult the queue).
    private Task<TResult> Start(HealthRunRequest request)
    {
        var task = Task.Run(() => execute(request));
        _Current = (request, task);
        _ = task.ContinueWith(OnFinished, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        return task;
    }

    private void OnFinished(Task<TResult> finished)
    {
        lock (_Lock)
        {
            if (_Current is { } current && current.Task == finished)
                _Current = null;
            if (_Current is not null || _Next is not { } next)
                return;

            _Next = null;
            var task = Start(next.Request);
            _ = task.ContinueWith(t =>
            {
                if (t.IsFaulted)
                    next.Completion.TrySetException(t.Exception!.InnerExceptions);
                else if (t.IsCanceled)
                    next.Completion.TrySetCanceled();
                else
                    next.Completion.TrySetResult(t.Result);
            }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }
    }
}

/// <summary>Last result, flattening and comparison between two runs (pure core).</summary>
internal static partial class HealthResults
{
    /// <summary>
    ///     Blocks in page order (rings, "Block" filter): production datacenters, then lab ones, then PBS servers, by name within
    ///     each group; production is read first, like the items.
    /// </summary>
    public static IReadOnlyList<(HealthTargetDto Target, DatacenterRecord Record)> Targets(IEnumerable<DatacenterRecord> datacenters,
        IEnumerable<DatacenterRecord> servers) =>
        InPageOrder(datacenters)
            .Select(d => (Target(HealthSectionKind.Datacenter, d), d))
            .Concat(servers.OrderBy(s => s.Name, StringComparer.CurrentCulture).Select(s => (Target(HealthSectionKind.Pbs, s), s)))
            .ToList();

    /// <summary>
    ///     Does this datacenter carry the first block of the page? The items unique to the whole application (Gatus, interface certificate,
    ///     state of wilco…) are only placed on it.
    /// </summary>
    public static bool IsFirst(IEnumerable<DatacenterRecord> datacenters, DatacenterRecord dc) =>
        InPageOrder(datacenters).FirstOrDefault() is { } first && first.Id == dc.Id;

    private static IOrderedEnumerable<DatacenterRecord> InPageOrder(IEnumerable<DatacenterRecord> datacenters) =>
        datacenters.OrderBy(d => d.Protection == DatacenterProtection.Production ? 0 : 1).ThenBy(d => d.Name, StringComparer.CurrentCulture);

    private static HealthTargetDto Target(HealthSectionKind kind, DatacenterRecord record) => new() { Kind = kind, Id = record.Id, Name = record.Name };

    /// <summary>
    ///     Last state of each block from the kept runs, from oldest to most recent: a complete run
    ///     replaces everything, a run of a single block only replaces that one.
    /// </summary>
    public static Dictionary<string, HealthSectionDto> Latest(IEnumerable<(bool Full, IReadOnlyList<HealthSectionDto> Sections)> runsOldestFirst)
    {
        var latest = new Dictionary<string, HealthSectionDto>(StringComparer.Ordinal);
        foreach (var (full, sections) in runsOldestFirst)
        {
            if (full)
                latest.Clear();
            foreach (var section in sections)
                latest[section.Id] = section;
        }

        return latest;
    }

    /// <summary>Identifier of the first block of the page (the one that carries the whole-application items), null without a datacenter.</summary>
    public static string? FirstId(IEnumerable<DatacenterRecord> datacenters) => InPageOrder(datacenters).FirstOrDefault()?.Id;

    /// <summary>
    ///     Last blocks without the whole-application items placed elsewhere than on the first block: after a partial pass that changes
    ///     the first block (production added, name changed), the former first one otherwise keeps its items and the new one places them too
    ///     (duplicated items). PBS servers never carry these items. Without a first block read after the other, nothing changes (the items stay
    ///     displayed once).
    /// </summary>
    public static IReadOnlyDictionary<string, HealthSectionDto> WithoutAppWideOutsideFirst(IReadOnlyDictionary<string, HealthSectionDto> sections, string? firstId,
        IReadOnlySet<string> appWide)
    {
        ArgumentNullException.ThrowIfNull(sections);
        ArgumentNullException.ThrowIfNull(appWide);
        // The first block must be there and have been read after the other: otherwise it does not carry these items yet and the former one keeps them.
        if (firstId is null || !sections.TryGetValue(firstId, out var first))
            return sections;
        return sections.ToDictionary(s => s.Key,
            s => s.Value.Kind == HealthSectionKind.Datacenter && s.Value.Id != firstId && first.StartedAt >= s.Value.StartedAt && s.Value.Findings.Any(f => f.Check is not null && appWide.Contains(f.Check))
                ? s.Value with { Findings = [.. s.Value.Findings.Where(f => f.Check is null || !appWide.Contains(f.Check))] }
                : s.Value, StringComparer.Ordinal);
    }

    /// <summary>Items of all the blocks, in page order (<see cref="HealthOverview.Order{T}" />); <paramref name="production" />: identifiers of
    /// the production blocks.</summary>
    public static IReadOnlyList<HealthFindingDto> Flatten(IEnumerable<HealthSectionDto> sections, IReadOnlySet<string>? production = null) =>
        [.. HealthOverview.Order(sections.SelectMany(s => s.Findings.Select(f => (Production: production?.Contains(s.Id) == true, Finding: f))),
            x => x.Finding, x => x.Production).Select(x => x.Finding)];

    /// <summary>
    ///     Critical items of <paramref name="current" /> absent from the same block in <paramref name="previous" /> (family and title, apart from
    ///     percentages: "96 % full" then "at 97 %" remains the same item). A new block brings all its critical items.
    /// </summary>
    public static IReadOnlyList<(HealthSectionDto Section, HealthFindingDto Finding)> NewCritical(IReadOnlyDictionary<string, HealthSectionDto> previous,
        IEnumerable<HealthSectionDto> current)
    {
        var result = new List<(HealthSectionDto, HealthFindingDto)>();
        foreach (var section in current)
        {
            var critical = previous.TryGetValue(section.Id, out var before) ? before.Findings.Where(f => f.Severity == HealthSeverity.Critical).ToList() : [];
            var known = critical.Select(Key).ToHashSet(StringComparer.Ordinal);
            // Stable key of the alert (block, check, object): a title that changes (counters, Ceph text) remains the same item.
            var knownKeys = critical.Where(f => f.Key is not null).Select(f => f.Key!).ToHashSet(StringComparer.Ordinal);
            result.AddRange(section.Findings
                .Where(f => f.Severity == HealthSeverity.Critical && !known.Contains(Key(f)) && !(f.Key is { } key && knownKeys.Contains(key)))
                .Select(f => (section, f)));
        }

        return result;
    }

    /// <summary>Key of an item for comparison: family and title, percentages erased.</summary>
    public static string Key(HealthFindingDto finding) => $"{finding.Category}|{PercentRegex().Replace(finding.Title, "%")}";

    public static HealthSummaryDto Summary(HealthSectionDto section) => new()
    {
        Kind = section.Kind, Id = section.Id, Name = section.Name, CheckedAt = section.FinishedAt, Critical = section.Critical, Warnings = section.Warnings,
        Infos = section.Infos, Failed = section.Error is not null
    };

    /// <summary>"96 %", "96,5 %", "96.5%".</summary>
    [GeneratedRegex(@"\d+(?:[.,]\d+)?\s?%", RegexOptions.CultureInvariant)]
    private static partial Regex PercentRegex();
}
