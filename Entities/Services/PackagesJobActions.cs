using System.Globalization;
using System.Text.RegularExpressions;
using Entities.Models;

namespace Entities.Services;

/// <summary>
///     Actions of the page of a package update job, once finished (pure core, tested): the VMs to run again (those that failed, in a
///     new job) and the kept snapshots to delete, shown as a list first.
/// </summary>
public static partial class PackagesJobActions
{
    /// <summary>
    ///     Failed VMs of a finished job, on its datacenter: failed or interrupted steps of a bulk job ("web-01 (101)"), the VM of a
    ///     failed single job (its origin page), plus those the summary says failed. A Windows VM whose agent did not come back already
    ///     has "Resume tracking": excluded. Nothing while the job is running.
    /// </summary>
    public static IReadOnlyList<GuestTarget> FailedTargets(JobDto job, IReadOnlyList<GuestPackagesOutcomeDto> outcomes)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(outcomes);
        if (!job.IsFinished)
            return [];
        var ids = new List<int>();
        if (job.Tool == ToolIds.BulkGuestPackages)
        {
            foreach (var step in job.Steps.Where(s => s.State is JobState.Error or JobState.Interrupted))
            {
                if (StepGuestRegex().Match(step.Label) is { Success: true } match)
                    ids.Add(int.Parse(match.Groups["id"].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture));
            }
        }
        else if (job.Tool == ToolIds.GuestPackages && job.State is JobState.Error or JobState.Interrupted
                                                   && job.Origin is { } origin && GuestOriginRegex().Match(origin) is { Success: true } fromOrigin)
            ids.Add(int.Parse(fromOrigin.Groups["id"].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture));

        ids.AddRange(outcomes.Where(o => !o.Succeeded && o.DatacenterId == job.DatacenterId).Select(o => o.VmId));
        var lost = outcomes.Where(o => o.AgentLost is not null).Select(o => o.VmId).ToHashSet();
        return [.. ids.Where(id => id > 0 && !lost.Contains(id)).Distinct().Select(id => new GuestTarget { DatacenterId = job.DatacenterId, VmId = id })];
    }

    /// <summary>
    ///     Package update still running on this VM: unfinished job of a VM (its origin page), or bulk job whose step for the VM is not
    ///     finished; null otherwise. A second update started during the first is refused (otherwise, of two started 4 s apart on the same
    ///     CT, the second ends "OK" in 3 s without doing anything).
    /// </summary>
    public static JobDto? RunningOn(IReadOnlyList<JobDto> jobs, string datacenterId, int vmId)
    {
        ArgumentNullException.ThrowIfNull(jobs);
        return jobs.FirstOrDefault(job => !job.IsFinished && job.DatacenterId == datacenterId && (job.Tool == ToolIds.GuestPackages
            ? job.Origin is { } origin && GuestOriginRegex().Match(origin) is { Success: true } m && Id(m) == vmId
            : job.Tool == ToolIds.BulkGuestPackages && job.Steps.Any(s => s.State is JobState.Pending or JobState.Running or JobState.Waiting
                                                                          && StepGuestRegex().Match(s.Label) is { Success: true } m && Id(m) == vmId)));

        static int Id(Match match) => int.TryParse(match.Groups["id"].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? id : 0;
    }

    /// <summary>List shown before deletion: "web-01 : avant-maj-2310-1405", one line per VM.</summary>
    public static string SnapshotList(IReadOnlyList<GuestPackagesOutcomeDto> kept)
    {
        ArgumentNullException.ThrowIfNull(kept);
        return string.Join("\n", kept.Select(o => Words.Labeled(o.Name, o.Snapshot ?? "")));
    }

    // Step of a bulk job: "web-01 (101)" (like OperationPaths).
    [GeneratedRegex(@"^(?<name>[^\s()][^()]*?) \((?<id>\d{1,9})\)(?:\s|$)", RegexOptions.CultureInvariant)]
    private static partial Regex StepGuestRegex();

    // Page of an origin VM: "/datacenters/{dc}/vms/{vmid}".
    [GeneratedRegex(@"^/datacenters/[^/?#]+/vms/(?<id>\d{1,9})(?:[/?#]|$)", RegexOptions.CultureInvariant)]
    private static partial Regex GuestOriginRegex();
}
