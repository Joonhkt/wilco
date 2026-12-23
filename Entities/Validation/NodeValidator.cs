using Entities.Resources;

namespace Entities.Validation;

/// <summary>Node page: name and period of the charts, shared by the UI and the API (which always revalidates).</summary>
public static class NodeValidator
{
    /// <summary>Periods of a node's charts (timeframe of GET /nodes/{node}/rrddata), in the order offered by the page.</summary>
    public static IReadOnlyList<string> Timeframes { get; } = ["hour", "day", "week", "month", "year"];

    /// <summary>Proxmox host name (it goes into the path of requests).</summary>
    public static string? Name(string? node) => ProxmoxValidator.NodeName(node);

    public static string? Timeframe(string? timeframe) =>
        timeframe is not null && Timeframes.Contains(timeframe, StringComparer.Ordinal) ? null : Messages.Validation_Timeframe;

    /// <summary>CPU governor to set ("CPU governor" tool): a kernel name, lowercase; it is passed as an argument of the node script.</summary>
    public static string? Governor(string? governor) =>
        governor is not null && RegexPatterns.GovernorName().IsMatch(governor) ? null : Messages.Validation_Governor;
}
