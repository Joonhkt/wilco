using Entities.Models;

namespace Entities.Interfaces;

public partial interface IProxmoxApiClient
{
    // --- Versions and vulnerabilities: Reports › Vulnerabilities, Installed and Services, VM page › Software ---

    /// <summary>Vulnerabilities report, from the last reading; <paramref name="refresh" /> reads the databases again first ("Retry").</summary>
    Task<ApiResponse<VulnerabilityReportDto>> GetVulnerabilitiesAsync(bool refresh = false, CancellationToken ct = default);

    /// <summary>"Scan all VMs and LXCs": starts the scan (job), returns the number of VMs and LXCs read again and the job number.</summary>
    Task<ApiResponse<VulnerabilityScanStartDto>> ScanVulnerabilitiesAsync(CancellationToken ct = default);

    /// <summary>The visible running VMs that the person created with wilco, read from the audit log ("My VMs" in the Vulnerabilities report).</summary>
    Task<ApiResponse<MyGuestsDto>> GetMyGuestsAsync(CancellationToken ct = default);

    /// <summary>Engine and version, exposed version and risk of the VMs' ports (Reports › Services).</summary>
    Task<ApiResponse<IReadOnlyList<GuestPortsSoftwareDto>>> GetPortsSoftwareAsync(CancellationToken ct = default);

    /// <summary>A package searched on all VMs, sorted by version (Reports › Installed).</summary>
    Task<ApiResponse<InstalledSearchDto>> SearchInstalledAsync(string? query, IReadOnlyCollection<string>? datacenters = null, IReadOnlyCollection<string>? systems = null,
        CancellationToken ct = default);

    /// <summary>Software of a VM: what is running and the installed packages (VM page › Software).</summary>
    Task<ApiResponse<GuestSoftwareDto>> GetGuestSoftwareAsync(string datacenterId, int vmId, CancellationToken ct = default);

    /// <summary>"Last errors" from the log of a VM or container (page › Summary): read through the QEMU agent or pct exec.</summary>
    Task<ApiResponse<GuestCommandResultDto>> ReadGuestErrorsAsync(string datacenterId, int vmId, CancellationToken ct = default);

    /// <summary>All vulnerabilities of a VM, one filtered and sorted page (VM page › Software › More detail).</summary>
    Task<ApiResponse<VulnerabilityPageDto>> GetGuestVulnerabilitiesAsync(string datacenterId, int vmId, VulnerabilityTableQuery query, CancellationToken ct = default);

    /// <summary>Mutes a vulnerability with no published fix or a package (reason, review date), on all VMs.</summary>
    Task<ApiResponse<VulnerabilityMuteDto>> MuteVulnerabilityAsync(VulnerabilityMuteRequest request, CancellationToken ct = default);

    /// <summary>Lifts a mute: the vulnerability or package counts again.</summary>
    Task<ApiResponse<VulnerabilityMuteDto>> UnmuteVulnerabilityAsync(long id, CancellationToken ct = default);

    /// <summary>Vulnerability mutes, expired or not.</summary>
    Task<ApiResponse<IReadOnlyList<VulnerabilityMuteDto>>> GetVulnerabilityMutesAsync(CancellationToken ct = default);
}
