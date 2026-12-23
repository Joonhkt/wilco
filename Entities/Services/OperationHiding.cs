using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>A stored choice of the person: the key ("kind:…" a kind, "one:…" an operation) and whether it is hidden (false: shown again).</summary>
public sealed record HiddenOperationRow(string Key, bool Hidden);

/// <summary>
///     What the person has hidden from the "in progress" lists (pure core, tested): a kind of operation ("PBS verifications", always)
///     or a specific operation, while it runs. A finished operation is never hidden: a failure shows as before. PBS verifications
///     (very long, and rather a PBS matter) are hidden by default; the person can show them again.
/// </summary>
public sealed class OperationHiding
{
    /// <summary>Kind of PBS verifications (verify, verificationjob, verify_group, verify_snapshot tasks).</summary>
    public const string PbsVerifyKind = "pbs-verify";

    private const string KindPrefix = "kind:";
    private const string OnePrefix = "one:";
    private const string TaskKindPrefix = "task:";

    private static readonly string[] _PbsVerifyTypes = ["verify", "verificationjob", "verify_group", "verify_snapshot"];

    /// <summary>Kinds hidden by default.</summary>
    public static IReadOnlyList<string> DefaultKinds { get; } = [PbsVerifyKind];

    /// <summary>Without any choice from the person: the kinds hidden by default only.</summary>
    public static OperationHiding Default { get; } = From([]);

    /// <summary>Hidden kinds, default ones included (except those the person has shown again).</summary>
    public IReadOnlySet<string> Kinds { get; }

    /// <summary>Operations hidden one by one (UPID of a task, identifier of a job).</summary>
    public IReadOnlySet<string> Operations { get; }

    private OperationHiding(HashSet<string> kinds, HashSet<string> operations) => (Kinds, Operations) = (kinds, operations);

    public static string KindKey(string kind) => KindPrefix + kind;

    public static string OneKey(string operationId) => OnePrefix + operationId;

    /// <summary>Kind of a task: PBS verifications together, otherwise its Proxmox type ("task:vzdump").</summary>
    public static string KindOf(TaskDto task) =>
        Array.IndexOf(_PbsVerifyTypes, task.Type) >= 0 ? PbsVerifyKind : TaskKindPrefix + task.Type;

    /// <summary>Plain name of the kind ("PBS verifications", "Backup"); the kind as is if unknown.</summary>
    public static string Label(string kind) =>
        kind == PbsVerifyKind ? Messages.OperationHide_PbsVerify
        : kind.StartsWith(TaskKindPrefix, StringComparison.Ordinal) ? TaskDisplay.TypeLabel(kind[TaskKindPrefix.Length..]) ?? kind[TaskKindPrefix.Length..]
        : kind;

    /// <summary>The person's stored choices, on top of the kinds hidden by default; an unknown or empty key is ignored.</summary>
    public static OperationHiding From(IEnumerable<HiddenOperationRow> rows)
    {
        var kinds = new HashSet<string>(DefaultKinds, StringComparer.Ordinal);
        var operations = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in rows)
        {
            if (row.Key.StartsWith(KindPrefix, StringComparison.Ordinal) && row.Key.Length > KindPrefix.Length)
            {
                var kind = row.Key[KindPrefix.Length..];
                if (row.Hidden)
                    kinds.Add(kind);
                else
                    kinds.Remove(kind);
            }
            else if (row.Key.StartsWith(OnePrefix, StringComparison.Ordinal) && row.Key.Length > OnePrefix.Length && row.Hidden)
                operations.Add(row.Key[OnePrefix.Length..]);
        }

        return new OperationHiding(kinds, operations);
    }

    /// <summary>A running task, hidden on its own or through its kind.</summary>
    public bool Hides(TaskDto task) =>
        !task.IsFinished && (Operations.Contains(task.Upid) || Kinds.Contains(KindOf(task)));

    /// <summary>A job that is not finished, hidden on its own; it comes back when it waits for a person.</summary>
    public bool Hides(JobDto job) => job is { IsFinished: false, IsWaiting: false } && Operations.Contains(job.Id);

    /// <summary>The lists without what is hidden: a hidden job takes away all its tasks (its steps), finished or running.</summary>
    public (IReadOnlyList<TaskDto> Tasks, IReadOnlyList<JobDto> Jobs) Filter(IEnumerable<TaskDto> tasks, IEnumerable<JobDto> jobs)
    {
        var jobList = jobs.ToList();
        var hiddenJobs = jobList.Where(Hides).Select(j => j.Id).ToHashSet(StringComparer.Ordinal);
        return ([.. tasks.Where(t => !Hides(t) && !(t.JobId is { } id && hiddenJobs.Contains(id)))], [.. jobList.Where(j => !hiddenJobs.Contains(j.Id))]);
    }

    /// <summary>The tasks without what is hidden (lists without a job).</summary>
    public IReadOnlyList<TaskDto> Filter(IEnumerable<TaskDto> tasks) => Filter(tasks, []).Tasks;
}
