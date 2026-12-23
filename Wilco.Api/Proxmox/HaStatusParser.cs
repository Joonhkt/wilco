using System.Text.RegularExpressions;
using Entities.Models;

namespace Wilco.Api.Proxmox;

/// <summary>
///     HA summary of a cluster from cluster/ha/status/current: quorum, CRM master, state of the local agent (LRM) of each
///     node ("pve1 (active, Thu Oct  2 10:00:00 2026)" → active), and resources by state.
/// </summary>
internal static partial class HaStatusParser
{
    public static HaSummaryDto Summarize(IReadOnlyList<PveHaStatusItem> status, IReadOnlyList<HaResourceDto> resources)
    {
        var quorum = status.FirstOrDefault(s => s.Type == "quorum");
        var lrm = status.Where(s => s is { Type: "lrm", Node: not null })
            .GroupBy(s => s.Node!, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => State(g.First().Status), StringComparer.Ordinal);

        return new HaSummaryDto
        {
            Enabled = resources.Count > 0,
            Quorate = quorum is null ? null : quorum.Quorate == 1 || string.Equals(quorum.Status, "OK", StringComparison.OrdinalIgnoreCase),
            MasterNode = status.FirstOrDefault(s => s.Type == "master")?.Node,
            Lrm = lrm,
            Error = resources.Count(r => r.CrmState is "error" or "fence" or "recovery"),
            Started = resources.Count(r => r.CrmState is not ("error" or "fence" or "recovery") && r.State == "started"),
            Stopped = resources.Count(r => r.CrmState is not ("error" or "fence" or "recovery") && r.State is "stopped" or "disabled" or "ignored"),
            Groups = resources.Select(r => r.Group).OfType<string>().Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList()
        };
    }

    /// <summary>"pve1 (active, Thu …)" → "active"; "idle" → "idle"; "maintenance mode" → "maintenance".</summary>
    internal static string State(string? status)
    {
        if (string.IsNullOrWhiteSpace(status))
            return "unknown";
        var match = InParenthesesRegex().Match(status);
        var state = (match.Success ? match.Groups[1].Value : status).Trim();
        return state.StartsWith("maintenance", StringComparison.OrdinalIgnoreCase) ? "maintenance" : state.Split(' ')[0].ToLowerInvariant();
    }

    [GeneratedRegex(@"\(([^,)]+)", RegexOptions.CultureInvariant)]
    private static partial Regex InParenthesesRegex();
}
