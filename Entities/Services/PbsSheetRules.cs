using System.Globalization;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     Pure core of the page of a PBS: largest groups of all its datastores, orphan groups
///     of a datastore and the space they take, datacenters that back up to it, counter of the Jobs tab.
/// </summary>
public static class PbsSheetRules
{
    /// <summary>
    ///     Size of a group: that of its last backup, the same as the "Latest size" column of Content (the total of the snapshots before
    ///     deduplication exceeded the datastore); null if unknown.
    /// </summary>
    public static long? Size(PbsGroupDto group) => group.LastSize;

    /// <summary>The <paramref name="count" /> largest groups of all the datastores read, from largest to smallest (unknown size: left out).</summary>
    public static IReadOnlyList<(string Store, PbsGroupDto Group)> TopGroups(IEnumerable<PbsDatastoreContentDto> contents, int count) =>
    [
        .. contents.SelectMany(c => c.Groups.Select(g => (c.Store, Group: g)))
            .Where(x => Size(x.Group) is > 0)
            .OrderByDescending(x => Size(x.Group))
            .ThenBy(x => x.Group.Key, StringComparer.Ordinal)
            .Take(count)
    ];

    /// <summary>Groups whose VMID is carried by no VM of the declared datacenters.</summary>
    public static IReadOnlyList<PbsGroupDto> Orphans(PbsDatastoreContentDto content) => [.. content.Groups.Where(g => g.Match.Kind == PbsMatchKind.Orphan)];

    /// <summary>Datacenters that write to the PBS, by name, without duplicates ("sert Datacenter A et Datacenter B").</summary>
    public static IReadOnlyList<string> Served(IEnumerable<PbsWriterDto> writers) =>
        [.. writers.Select(w => w.DatacenterName).Distinct(StringComparer.Ordinal).Order(StringComparer.CurrentCulture)];

    /// <summary>"Datacenter A", "Datacenter A et Datacenter B", "Datacenter A, Lyon et Datacenter B".</summary>
    public static string Join(IReadOnlyList<string> names) => names.Count switch
    {
        0 => "",
        1 => names[0],
        _ => string.Format(CultureInfo.CurrentCulture, Messages.List_And, string.Join(", ", names.Take(names.Count - 1)), names[^1])
    };

    /// <summary>Badge of the Jobs tab: the failed jobs if there are any, otherwise the number of jobs; null without a job.</summary>
    public static (int Count, bool Failed)? JobsBadge(IReadOnlyList<PbsJobDto> jobs) =>
        jobs.Count == 0 ? null : jobs.Count(j => j.Failed) is > 0 and var failed ? (failed, true) : (jobs.Count, false);
}
