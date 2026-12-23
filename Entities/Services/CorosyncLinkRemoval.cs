using Entities.Models;
using static Entities.Localization.Text;

namespace Entities.Services;

/// <summary>
///     "Remove link N" dialog (pure core, tested): the remaining links with their reachability ("not read" when it could not be
///     read, never 0), and the loss of the backup path mentioned only when a single link remains.
/// </summary>
public static class CorosyncLinkRemoval
{
    /// <summary>Links that remain after removing <paramref name="removed" />, in number order.</summary>
    public static IReadOnlyList<CorosyncLinkDto> Remaining(IReadOnlyList<CorosyncLinkDto> links, int removed)
    {
        ArgumentNullException.ThrowIfNull(links);
        return [.. links.Where(l => l.Number != removed).OrderBy(l => l.Number)];
    }

    /// <summary>"link 0 (3 nodes reachable), link 1 (not read)".</summary>
    public static string RemainingText(IReadOnlyList<CorosyncLinkDto> links, int removed) =>
        ObjectList.Values(Remaining(links, removed).Select(l => l.Reachable is { } reach
            ? T("lien {0} ({1})", l.Number, Words.N(reach, T("nœud joignable"), T("nœuds joignables")))
            : T("lien {0} (non lu)", l.Number)));

    /// <summary>Only one link remains: the nodes lose their backup path; otherwise null.</summary>
    public static string? BackupLost(IReadOnlyList<CorosyncLinkDto> links, int removed) => Remaining(links, removed) is [var only]
        ? T("Les nœuds perdent leur chemin de secours : une panne du réseau du lien {0} coupera le cluster.", only.Number)
        : null;
}
