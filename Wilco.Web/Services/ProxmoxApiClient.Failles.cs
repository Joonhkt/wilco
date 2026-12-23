using Entities.Models;

namespace Wilco.Services;

public sealed partial class ProxmoxApiClient
{
    // --- Versions and vulnerabilities ---

    public Task<ApiResponse<VulnerabilityReportDto>> GetVulnerabilitiesAsync(bool refresh = false, CancellationToken ct = default) =>
        refresh ? PostAsync<VulnerabilityReportDto>("/vulnerabilities/refresh", new { }, ct) : GetAsync<VulnerabilityReportDto>("/vulnerabilities", ct);

    public Task<ApiResponse<VulnerabilityScanStartDto>> ScanVulnerabilitiesAsync(CancellationToken ct = default) => PostAsync<VulnerabilityScanStartDto>("/vulnerabilities/scan", new { }, ct);

    public Task<ApiResponse<MyGuestsDto>> GetMyGuestsAsync(CancellationToken ct = default) => GetAsync<MyGuestsDto>("/vulnerabilities/mine", ct);

    public Task<ApiResponse<IReadOnlyList<GuestPortsSoftwareDto>>> GetPortsSoftwareAsync(CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<GuestPortsSoftwareDto>>("/vulnerabilities/ports", ct);

    public Task<ApiResponse<InstalledSearchDto>> SearchInstalledAsync(string? query, IReadOnlyCollection<string>? datacenters = null,
        IReadOnlyCollection<string>? systems = null, CancellationToken ct = default) =>
        GetAsync<InstalledSearchDto>($"/installed?q={E(query ?? "")}" + string.Concat((datacenters ?? []).Select(d => $"&dc={E(d)}"))
                                     + string.Concat((systems ?? []).Select(s => $"&os={E(s)}")), ct);

    public Task<ApiResponse<GuestSoftwareDto>> GetGuestSoftwareAsync(string datacenterId, int vmId, CancellationToken ct = default) =>
        GetAsync<GuestSoftwareDto>($"{Guest(datacenterId, vmId)}/software", ct);

    public Task<ApiResponse<GuestCommandResultDto>> ReadGuestErrorsAsync(string datacenterId, int vmId, CancellationToken ct = default) =>
        GetAsync<GuestCommandResultDto>($"{Guest(datacenterId, vmId)}/errors", ct);

    public Task<ApiResponse<VulnerabilityPageDto>> GetGuestVulnerabilitiesAsync(string datacenterId, int vmId, VulnerabilityTableQuery query, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var url = string.Create(System.Globalization.CultureInfo.InvariantCulture,
            $"{Guest(datacenterId, vmId)}/software/vulnerabilities?q={E(query.Search ?? "")}{string.Concat(query.Severities.Select(s => "&severity=" + s))}&kev={query.Exploited}&fixable={query.Fixable}{string.Concat(query.Packages.Select(p => "&package=" + E(p)))}&sort={query.Sort}&desc={query.Descending}&page={query.Page}&size={query.Size}");
        return GetAsync<VulnerabilityPageDto>(url, ct);
    }

    public Task<ApiResponse<IReadOnlyList<VulnerabilityMuteDto>>> GetVulnerabilityMutesAsync(CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<VulnerabilityMuteDto>>("/vulnerabilities/mutes", ct);

    public Task<ApiResponse<VulnerabilityMuteDto>> MuteVulnerabilityAsync(VulnerabilityMuteRequest request, CancellationToken ct = default) =>
        PostAsync<VulnerabilityMuteDto>("/vulnerabilities/mutes", request, ct);

    public Task<ApiResponse<VulnerabilityMuteDto>> UnmuteVulnerabilityAsync(long id, CancellationToken ct = default) =>
        SendApiAsync<VulnerabilityMuteDto>(() => http.DeleteAsync(Url($"/vulnerabilities/mutes/{id.ToString(System.Globalization.CultureInfo.InvariantCulture)}"), ct), ct);
}
