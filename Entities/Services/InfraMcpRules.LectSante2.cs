using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     MCP tools "Reads: report email, reports and vulnerabilities": the text of a launched scan (the report is then read through the job)
///     and the list of "Installed" filters taken as the API does (50 values of 100 characters at most).
/// </summary>
public static partial class InfraMcpRules
{
    private const int InstalledFilterValues = 50;
    private const int InstalledFilterLength = 100;

    /// <summary>VM scan launched: the number of VMs read again and the number of the job to follow.</summary>
    public static string VulnerabilityScanStarted(VulnerabilityScanStartDto start)
    {
        ArgumentNullException.ThrowIfNull(start);
        return string.Format(C, Messages.Mcp_Lect_ScanStarted, start.Count, start.JobId);
    }

    /// <summary>"Installed" filters: without empty values, 50 values of 100 characters at most, like the API action.</summary>
    public static string[] InstalledFilter(IEnumerable<string>? values) =>
        [.. (values ?? []).Where(v => !string.IsNullOrWhiteSpace(v)).Take(InstalledFilterValues)
            .Select(v => v.Length > InstalledFilterLength ? v[..InstalledFilterLength] : v)];
}
