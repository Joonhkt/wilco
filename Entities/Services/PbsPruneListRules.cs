using Entities.Models;
using static Entities.Localization.Text;

namespace Entities.Services;

/// <summary>"Show the list" of PBS pruning (pure core, tested): search in the groups and CSV export, one line per removed backup.</summary>
public static class PbsPruneListRules
{
    /// <summary>Groups whose name, "vm/101" or namespace contains the search (case insensitive); empty search: all.</summary>
    public static IReadOnlyList<PbsPruneGroupDto> Filter(IEnumerable<PbsPruneGroupDto> groups, string? query)
    {
        ArgumentNullException.ThrowIfNull(groups);
        var q = query?.Trim() ?? "";
        return q.Length == 0
            ? [.. groups]
            : [.. groups.Where(g => g.Group.Contains(q, StringComparison.OrdinalIgnoreCase) || g.Namespace.Contains(q, StringComparison.OrdinalIgnoreCase)
                                     || g.Name?.Contains(q, StringComparison.OrdinalIgnoreCase) == true)];
    }

    /// <summary>CSV of the list: namespace, group, name, time of the removed backup (empty when PBS gives one out of range).</summary>
    public static string Csv(IEnumerable<PbsPruneGroupDto> groups)
    {
        ArgumentNullException.ThrowIfNull(groups);
        var rows = groups.SelectMany(g => g.Removed.Select(t => (Group: g, Time: PbsUnixTime.FromSecondsOrNull(t))));
        return CsvExport.Build(rows,
        [
            new CsvColumn<(PbsPruneGroupDto Group, DateTimeOffset? Time)>(T("Namespace"), r => r.Group.Namespace),
            new(T("Groupe"), r => r.Group.Group),
            new(T("Nom"), r => r.Group.Name),
            new(T("Sauvegarde retirée"), r => r.Time)
        ]);
    }
}
