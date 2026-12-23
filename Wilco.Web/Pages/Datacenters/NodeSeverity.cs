using Entities.Models;

namespace Wilco.Pages.Datacenters;

/// <summary>Colors of the views of a node (disks, services, certificates): edge stripe of the line and text color by severity.</summary>
internal static class NodeSeverity
{
    /// <summary>Edge stripe of a table line.</summary>
    public static string Row(HealthSeverity? severity) => severity switch
    {
        HealthSeverity.Critical => "node-row-critical",
        HealthSeverity.Warning => "node-row-warning",
        _ => ""
    };

    /// <summary>Color of a text.</summary>
    public static string Text(HealthSeverity? severity) => severity switch
    {
        HealthSeverity.Critical => "text-danger",
        HealthSeverity.Warning => "text-warning",
        _ => "text-muted"
    };
}
