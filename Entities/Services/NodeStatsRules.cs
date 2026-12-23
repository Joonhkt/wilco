using System.Globalization;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     Nodes with unreadable statistics (<see cref="NodeSummary.StatsUnavailable" />): Proxmox returns them online but without CPU
///     or RAM, because the token does not have <c>Sys.Audit</c> on <c>/nodes/&lt;node&gt;</c>. Pure core shared by the Health page
///     (API) and the node load map (front end).
/// </summary>
public static class NodeStatsRules
{
    /// <summary>Online nodes with unreadable statistics, by name.</summary>
    public static IReadOnlyList<NodeSummary> Unreadable(IEnumerable<NodeSummary> nodes) =>
        nodes.Where(n => n is { Online: true, StatsUnavailable: true }).OrderBy(n => n.Name, StringComparer.Ordinal).ToList();

    /// <summary>All online nodes (at least one) are without statistics: nothing their bars show is measured.</summary>
    public static bool AllUnreadable(IEnumerable<NodeSummary> nodes)
    {
        var online = nodes.Where(n => n.Online).ToList();
        return online.Count > 0 && online.All(n => n.StatsUnavailable);
    }

    /// <summary>
    ///     Number of unreadable nodes when only some online nodes are (the total is then computed on the readable nodes); 0 if all are
    ///     readable or if all are unreadable (the total is then "Unreadable").
    /// </summary>
    public static int PartialCount(IEnumerable<NodeSummary> nodes)
    {
        var list = nodes.ToList();
        return AllUnreadable(list) ? 0 : Unreadable(list).Count;
    }

    /// <summary>
    ///     Cause and fix of the Health item "Node statistics unreadable", with the commands to run for this token ("wilco@pve!wilco" →
    ///     user "wilco@pve", token "wilco") and the first node concerned.
    /// </summary>
    public static string Detail(string? tokenId, string node)
    {
        var (user, token) = SplitToken(tokenId);
        return string.Format(CultureInfo.CurrentCulture, Messages.Sante_NodeStatsUnreadableDetail, user, token, node);
    }

    /// <summary>User and name of a Proxmox token ("user@realm!name"); failing that, labels to replace.</summary>
    public static (string User, string Token) SplitToken(string? tokenId)
    {
        var value = tokenId?.Trim() ?? "";
        var bang = value.LastIndexOf('!');
        if (bang > 0 && bang < value.Length - 1)
            return (value[..bang], value[(bang + 1)..]);
        return (value.Length > 0 ? value : Messages.Sante_TokenUserPlaceholder, Messages.Sante_TokenNamePlaceholder);
    }
}
