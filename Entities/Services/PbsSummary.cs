using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>Cumulated usage of PBS datastores, in bytes.</summary>
public sealed record PbsCapacity(long Used, long Total)
{
    /// <summary>Taux d'occupation, fraction 0..1.</summary>
    public double Fraction => DisplayFormat.Ratio(Used, Total);
}

/// <summary>Saturation date estimated by PBS for a datastore of a server.</summary>
public sealed record PbsSaturation(string Server, string Store, DateTimeOffset Date);

/// <summary>Kind of a PBS failure: a scheduled job, or the last garbage collection of a datastore.</summary>
public enum PbsFailureKind
{
    Job,
    GarbageCollection
}

/// <summary>PBS failure: server, kind, name (of the job or of the datastore), job type, reason given by PBS.</summary>
public sealed record PbsFailure(string Server, PbsFailureKind Kind, string Name, string? JobType, string? Reason);

/// <summary>What the rights diagnostic says about the token of a PBS, in one word (pill of the server page).</summary>
public enum PbsTokenState
{
    /// <summary>Unreachable server: no diagnostic.</summary>
    Unknown,

    /// <summary>Rights not readable (old version, error): only the refused reads give information.</summary>
    Unverified,

    /// <summary>An essential read right is missing: the page would show empty lists.</summary>
    Missing,

    /// <summary>Full read (an optional right, action or sync, may be missing).</summary>
    Complete
}

/// <summary>
///     Figures of the PBS pages (banner of the server list and of a server page): cumulated usage of the datastores whose
///     usage is readable, closest estimated saturation, failed jobs and garbage collections, snapshots. A read
///     refused by the token's rights never counts as zero: the result is then absent (null).
/// </summary>
public static class PbsSummary
{
    /// <summary>
    ///     What the RAM of a PBS says, on hover: PBS counts it without disk cache; in a container (LXC), it is the RAM of the
    ///     container, often very low ("30,9 Mo / 2,0 Go") without anything being wrong.
    /// </summary>
    public static string MemoryNote => Messages.Pbs_MemoryNote;

    /// <summary>Outcome of the last GC when it is still running.</summary>
    public const string GcRunning = "running";

    private const string JobTypeGc = "gc";

    /// <summary>Cumulated usage of the readable datastores; null if none is.</summary>
    public static PbsCapacity? Capacity(IEnumerable<PbsDatastoreDto> stores)
    {
        ArgumentNullException.ThrowIfNull(stores);
        var readable = stores.Where(s => s.UsageReadable && s.Total > 0).ToList();
        return readable.Count == 0 ? null : new PbsCapacity(readable.Sum(s => s.Used), readable.Sum(s => s.Total));
    }

    /// <summary>Last GC failed: a known outcome, neither "OK", nor with warnings ("WARNINGS: n"), nor running.</summary>
    public static bool GcFailed(PbsDatastoreDto store)
    {
        ArgumentNullException.ThrowIfNull(store);
        return PbsJobDto.IsFailure(store.LastGcStatus) && !store.LastGcStatus!.Equals(GcRunning, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Last GC passed with warnings ("WARNINGS: n"): orange, not a failure.</summary>
    public static bool GcWarned(PbsDatastoreDto store)
    {
        ArgumentNullException.ThrowIfNull(store);
        return PbsJobDto.IsWarning(store.LastGcStatus);
    }

    /// <summary>
    ///     Estimated saturation within the next <paramref name="days" /> days (threshold of the pbs.saturation-jours setting). A date already past
    ///     (linear estimate frozen after a drop in usage) is not a forecast: never "soon".
    /// </summary>
    public static bool SaturatesSoon(DateTimeOffset? full, DateTimeOffset now, long days) => full is { } date && date > now && date < now.AddDays(days);

    /// <summary>
    ///     Health "PBS almost full": whole days before the estimated saturation if it falls in less than <paramref name="days" /> days
    ///     ; null without an estimate, past or later.
    /// </summary>
    public static int? FullSoonDays(DateTimeOffset? full, DateTimeOffset now, long days) =>
        SaturatesSoon(full, now, days) ? DaysUntil(full!.Value, now) : null;

    /// <summary>
    ///     Backup nights left before the datastore is full: free space divided by the average growth per day
    ///     of usage over the history (first to last point read). Null without a history of at least <paramref name="minHistoryDays" /> days
    ///     (pbs.historique.minimum setting), without growth or without
    ///     readable space.
    /// </summary>
    public static int? NightsLeft(IReadOnlyList<PbsUsagePointDto> points, long available, double minHistoryDays)
    {
        ArgumentNullException.ThrowIfNull(points);
        var read = points.Where(p => p.Used is not null).OrderBy(p => p.Time).ToList();
        if (read.Count < 2 || available < 0)
            return null;
        var days = (read[^1].Time - read[0].Time).TotalDays;
        var growth = read[^1].Used!.Value - read[0].Used!.Value;
        if (days < minHistoryDays || growth <= 0)
            return null;
        return (int)Math.Min(int.MaxValue, Math.Floor(available / (growth / days)));
    }

    /// <summary>
    ///     Days before the datastore is full: a single calculation for the list and the PBS page. The date estimated by PBS is authoritative (whole days
    ///     up to it, the same date gives the same number everywhere); without a date to come, fallback on the usage history (<see cref="NightsLeft" />).
    /// </summary>
    public static int? DaysToFull(DateTimeOffset? estimatedFull, IReadOnlyList<PbsUsagePointDto> points, long available, double minHistoryDays, DateTimeOffset now) =>
        estimatedFull is { } date && date > now ? DaysUntil(date, now) : NightsLeft(points, available, minHistoryDays);

    /// <summary>Whole days before a date, 0 if it is past.</summary>
    public static int DaysUntil(DateTimeOffset date, DateTimeOffset now) => (int)Math.Max(0, Math.Floor((date - now).TotalDays));

    /// <summary>Next estimated saturation (date to come) among the datastores of the reachable servers; null without an estimate to come.</summary>
    public static PbsSaturation? NextSaturation(IEnumerable<PbsOverviewDto> servers, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(servers);
        return servers.Where(s => s.Reachable)
            .SelectMany(s => s.Datastores.Where(d => d.EstimatedFull > now).Select(d => new PbsSaturation(s.Server.Name, d.Name, d.EstimatedFull!.Value)))
            .MinBy(s => s.Date);
    }

    /// <summary>
    ///     Failed jobs and garbage collections of the reachable servers, server by server: the jobs (except GC ones), then the datastores
    ///     whose last GC failed, then a failed GC job on a datastore that does not already say so (a failure is only counted once).
    ///     Jobs not readable (token rights): no job counted for this server.
    /// </summary>
    public static IReadOnlyList<PbsFailure> Failures(IEnumerable<PbsOverviewDto> servers)
    {
        ArgumentNullException.ThrowIfNull(servers);
        var failures = new List<PbsFailure>();
        foreach (var server in servers.Where(s => s.Reachable))
        {
            var name = server.Server.Name;
            var jobs = server.JobsReadable ? server.Jobs.Where(j => j.Failed).ToList() : [];
            failures.AddRange(jobs.Where(j => j.Type != JobTypeGc).Select(j => new PbsFailure(name, PbsFailureKind.Job, j.Id, j.Type, j.LastRunState)));
            var gcStores = server.Datastores.Where(GcFailed).ToList();
            failures.AddRange(gcStores.Select(d => new PbsFailure(name, PbsFailureKind.GarbageCollection, d.Name, null, d.LastGcStatus)));
            failures.AddRange(jobs.Where(j => j.Type == JobTypeGc && !gcStores.Any(d => d.Name == (j.Store ?? j.Id)))
                .Select(j => new PbsFailure(name, PbsFailureKind.GarbageCollection, j.Store ?? j.Id, j.Type, j.LastRunState)));
        }

        return failures;
    }

    /// <summary>
    ///     Recent tasks in error of a PBS server: counter of "Recent tasks" and "failed tasks" tile of its page (the
    ///     tile counted the jobs, the link the tasks).
    /// </summary>
    public static IReadOnlyList<TaskDto> FailedTasks(IEnumerable<TaskDto> tasks)
    {
        ArgumentNullException.ThrowIfNull(tasks);
        return tasks.Where(t => t.State == TaskState.Error).ToList();
    }

    /// <summary>Cumulated snapshots and groups of the datastores whose counters are read; null if none is.</summary>
    public static (int Snapshots, int Groups)? Snapshots(IEnumerable<PbsDatastoreDto> stores)
    {
        ArgumentNullException.ThrowIfNull(stores);
        var read = stores.Where(s => s.SnapshotCount is not null || s.GroupCount is not null).ToList();
        return read.Count == 0 ? null : (read.Sum(s => s.SnapshotCount ?? 0), read.Sum(s => s.GroupCount ?? 0));
    }

    /// <summary>
    ///     Datastore to look at: GC failed, estimated saturation below the threshold, or read error. Its tile gets the red outline.
    /// </summary>
    public static bool NeedsAttention(PbsDatastoreDto store, DateTimeOffset now, long saturationDays)
    {
        ArgumentNullException.ThrowIfNull(store);
        return GcFailed(store) || SaturatesSoon(store.EstimatedFull, now, saturationDays) || store.Error is not null;
    }

    /// <summary>Whole days of uptime ("40 j"); null under one day (the uptime is then written in hours).</summary>
    public static int? UptimeDays(long seconds) => seconds >= 86_400 ? (int)(seconds / 86_400) : null;

    /// <summary>
    ///     Job in plain words: its type, then what it targets ("Purge · Paris DC1" for the namespace of a declared datacenter, "Vérification ·
    ///     archive" for a whole datastore); the technical identifier stays for the tooltip.
    /// </summary>
    public static string JobLabel(PbsJobDto job, IEnumerable<PbsWriterDto> writers)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(writers);
        var type = job.Type switch
        {
            "gc" => Messages.Pbs_Job_Gc,
            "verify" => Messages.Pbs_Job_Verify,
            "prune" => Messages.Pbs_Job_Prune,
            "sync" => Messages.Pbs_Job_Sync,
            _ => job.Type
        };
        var target = job.Namespace is { Length: > 0 } ns
            ? writers.FirstOrDefault(w => w.Datastore == job.Store && PbsContentRules.Namespace(w.Namespace) == PbsContentRules.Namespace(ns))?.DatacenterName
              ?? PbsContentRules.NamespaceLabel(ns)
            : job.Namespace is not null && job.Store is { } root ? $"{root} ({PbsContentRules.NamespaceLabel("")})"
            : job.Store;
        return target is null ? type : $"{type} · {target}";
    }

    /// <summary>Essential privileges the token does not have, without duplicates ("Datastore.Audit", "Sys.Audit").</summary>
    public static IReadOnlyList<string> MissingPrivileges(PbsAccessDto? access) =>
        access is null ? [] : access.Checks.Where(c => c is { Granted: false, Optional: false }).Select(c => c.Privilege).Distinct(StringComparer.Ordinal).ToList();

    /// <summary>
    ///     Optional privileges the token does not have ("Sys.Audit": server state, certificate), without duplicates: the sentence "full rights"
    ///     is never said when Health or Certificates require one.
    /// </summary>
    public static IReadOnlyList<string> MissingOptional(PbsAccessDto? access) =>
        access is null ? [] : access.Checks.Where(c => c is { Granted: false, Optional: true }).Select(c => c.Privilege).Distinct(StringComparer.Ordinal).ToList();

    /// <summary>State of the token according to its rights diagnostic.</summary>
    public static PbsTokenState TokenState(PbsAccessDto? access) => access switch
    {
        null => PbsTokenState.Unknown,
        { PermissionsRead: false } => PbsTokenState.Unverified,
        { MissingRequired: true } => PbsTokenState.Missing,
        _ => PbsTokenState.Complete
    };
}
