using Entities.Models;

namespace Wilco.Services;

/// <summary>
///     Last reading of the Reports home, kept for the lifetime of the circuit: coming back shows it right away, all at once, then the
///     page is read again in the background. Nothing specific to a person is kept there beyond their session.
/// </summary>
internal sealed class ReportsHomeState
{
    public ReportsSummaryDto? Summary { get; set; }

    public IReadOnlyList<DatacenterServicesDto>? Services { get; set; }

    public BackupsReportDto? Backups { get; set; }

    public VulnerabilityReportDto? Vulnerabilities { get; set; }

    /// <summary>Last reading of the Load and optimization report with its opening filters (tile); the home does not read it again, the RRD is read from Proxmox.</summary>
    public LoadReportDto? Load { get; set; }
}
