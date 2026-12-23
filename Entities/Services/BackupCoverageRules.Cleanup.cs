using Entities.Models;

namespace Entities.Services;

public static partial class BackupCoverageRules
{
    /// <summary>
    ///     Job without the deleted VMs ("Clean up the jobs"): its list and its exclusions keep the VMs that still exist. Null if
    ///     there is nothing to remove, or if its list would end up empty (job left as is, to be looked at by a person).
    /// </summary>
    public static (IReadOnlyList<int> VmIds, IReadOnlyList<int> Excluded)? Cleaned(BackupJobDto job, IReadOnlySet<int> existing)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(existing);
        var vmIds = job.Selection == BackupSelection.VmIds ? job.VmIds.Where(existing.Contains).ToList() : job.VmIds.ToList();
        var excluded = job.Excluded.Where(existing.Contains).ToList();
        if (vmIds.Count == job.VmIds.Count && excluded.Count == job.Excluded.Count)
            return null;
        return job.Selection == BackupSelection.VmIds && vmIds.Count == 0 ? null : (vmIds, excluded);
    }
}
