using Entities.Models;

namespace Wilco.Api.Services;

/// <summary>
///     "Wall screen links of inactive accounts" alert seen by a restricted account (hidden walls): pure core. It names walls and
///     their creators; kept as is only if each named wall is a wall they see (<see cref="Entities.Services.WallScope.Sees" />),
///     otherwise removed entirely (no name, no account that would betray other people's walls).
/// </summary>
internal static class HealthWallScope
{
    private const string WallLinkPrefix = "/reports/walls/";

    /// <summary>Does the item stay for this reader? <paramref name="seesWall" />: name of a wall they see. The other checks always stay.</summary>
    public static bool Shows(HealthFindingDto finding, Func<string, bool> seesWall)
    {
        ArgumentNullException.ThrowIfNull(finding);
        ArgumentNullException.ThrowIfNull(seesWall);
        return finding.Check != HealthCheckIds.WallLinkCreatorIdle
               || finding.Items.All(i => i.Link is { } link && link.StartsWith(WallLinkPrefix, StringComparison.Ordinal)
                                         && seesWall(Uri.UnescapeDataString(link[WallLinkPrefix.Length..])));
    }

    /// <summary>The item for a recipient without an account (report mail, channel, screen by link): without wall names.</summary>
    public static HealthFindingDto Anonymous(HealthFindingDto finding)
    {
        ArgumentNullException.ThrowIfNull(finding);
        // Title and detail only say the number of links: they stay; the address and the elements name the walls and their creators.
        return finding.Check != HealthCheckIds.WallLinkCreatorIdle ? finding : finding with { Link = WallLinkPrefix.TrimEnd('/'), Items = [] };
    }
}
