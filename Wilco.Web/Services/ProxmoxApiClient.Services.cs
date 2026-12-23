using System.Globalization;
using Entities.Models;

namespace Wilco.Services;

public sealed partial class ProxmoxApiClient
{
    // --- VM services (inventory, VM page, Services page) and QEMU agent ---

    public Task<ApiResponse<IReadOnlyList<DatacenterServicesDto>>> GetServicesAsync(CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<DatacenterServicesDto>>("/services", ct);

    public Task<ApiResponse<IReadOnlyList<DatacenterServicesDto>>> GetServicesAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<DatacenterServicesDto>>(
            $"/services?from={E(from.ToString("O", CultureInfo.InvariantCulture))}&to={E(to.ToString("O", CultureInfo.InvariantCulture))}", ct);

    public Task<ApiResponse<ServicesProgressDto>> GetServicesProgressAsync(CancellationToken ct = default) =>
        GetAsync<ServicesProgressDto>("/services/progress", ct);

    public Task<ApiResponse<ServicesDetectStartDto>> DetectServicesAsync(CancellationToken ct = default) =>
        PostAsync<ServicesDetectStartDto>("/services/detect", new { }, ct);

    public Task<ApiResponse<DatacenterServicesDto>> GetDatacenterServicesAsync(string datacenterId, CancellationToken ct = default) =>
        GetAsync<DatacenterServicesDto>($"/datacenters/{E(datacenterId)}/services", ct);

    public Task<ApiResponse<GuestServicesDto?>> GetGuestServicesAsync(string datacenterId, int vmId, CancellationToken ct = default) =>
        GetAsync<GuestServicesDto?>($"{Guest(datacenterId, vmId)}/services", ct);

    public Task<ApiResponse<GuestServicesDto>> RefreshGuestServicesAsync(string datacenterId, int vmId, CancellationToken ct = default) =>
        PostAsync<GuestServicesDto>($"{Guest(datacenterId, vmId)}/services/refresh", new { }, ct);

    public Task<ApiResponse<OperationResult>> SetAgentAsync(string datacenterId, int vmId, bool enabled, CancellationToken ct = default) =>
        SendApiAsync<OperationResult>(() => http.PutAsJsonAsync(Url($"{Guest(datacenterId, vmId)}/agent"), new GuestAgentRequest { Enabled = enabled },
            _PostOptions, ct), ct);

    public Task<ApiResponse<GuestBalloonDto>> GetGuestBalloonAsync(string datacenterId, int vmId, CancellationToken ct = default) =>
        GetAsync<GuestBalloonDto>($"{Guest(datacenterId, vmId)}/balloon", ct);

    public Task<ApiResponse<OperationResult>> SetGuestBalloonAsync(string datacenterId, int vmId, long minimumMb, CancellationToken ct = default) =>
        SendApiAsync<OperationResult>(() => http.PutAsJsonAsync(Url($"{Guest(datacenterId, vmId)}/balloon"), new GuestBalloonRequest(minimumMb), _PostOptions, ct), ct);

    public Task<ApiResponse<OperationResult>> BalloonNowAsync(string datacenterId, int vmId, long targetMb, CancellationToken ct = default) =>
        SendApiAsync<OperationResult>(() => http.PostAsJsonAsync(Url($"{Guest(datacenterId, vmId)}/balloon/now"), new GuestBalloonNowRequest(targetMb), _PostOptions, ct), ct);

    public Task<ApiResponse<GuestCpuTypeDto>> GetGuestCpuTypeAsync(string datacenterId, int vmId, CancellationToken ct = default) =>
        GetAsync<GuestCpuTypeDto>($"{Guest(datacenterId, vmId)}/cpu-type", ct);

    public Task<ApiResponse<OperationResult>> SetGuestCpuTypeAsync(string datacenterId, int vmId, string cpuType, CancellationToken ct = default) =>
        SendApiAsync<OperationResult>(() => http.PutAsJsonAsync(Url($"{Guest(datacenterId, vmId)}/cpu-type"), new GuestCpuTypeRequest(cpuType), _PostOptions, ct), ct);

    public Task<ApiResponse<OperationResult>> SetGuestNotesAsync(string datacenterId, int vmId, string notes, CancellationToken ct = default) =>
        SendApiAsync<OperationResult>(() => http.PutAsJsonAsync(Url($"{Guest(datacenterId, vmId)}/notes"), new GuestNotesRequest { Notes = notes },
            _PostOptions, ct), ct);

    public Task<ApiResponse<OperationResult>> SetGuestTagsAsync(string datacenterId, int vmId, IReadOnlyList<string> tags, CancellationToken ct = default) =>
        SendApiAsync<OperationResult>(() => http.PutAsJsonAsync(Url($"{Guest(datacenterId, vmId)}/tags"), new GuestTagsRequest { Tags = tags }, _PostOptions, ct), ct);

    public Task<ApiResponse<OperationResult>> SetGuestPoolAsync(string datacenterId, int vmId, string pool, CancellationToken ct = default) =>
        SendApiAsync<OperationResult>(() => http.PutAsJsonAsync(Url($"{Guest(datacenterId, vmId)}/pool"), new GuestPoolRequest { Pool = pool }, _PostOptions, ct), ct);

    public Task<ApiResponse<GuestPoolTagsOptionsDto>> GetGuestPoolTagsOptionsAsync(string datacenterId, int vmId, CancellationToken ct = default) =>
        GetAsync<GuestPoolTagsOptionsDto>($"{Guest(datacenterId, vmId)}/pool-tags-options", ct);

    public Task<ApiResponse<GuestFirewallDto>> GetGuestFirewallAsync(string datacenterId, int vmId, CancellationToken ct = default) =>
        GetAsync<GuestFirewallDto>($"{Guest(datacenterId, vmId)}/firewall", ct);

    public Task<ApiResponse<OperationResult>> SetGuestFirewallAsync(string datacenterId, int vmId, bool enabled, CancellationToken ct = default) =>
        SendApiAsync<OperationResult>(() => http.PutAsJsonAsync(Url($"{Guest(datacenterId, vmId)}/firewall"), new GuestFirewallEnableRequest { Enabled = enabled },
            _PostOptions, ct), ct);

    public Task<ApiResponse<OperationResult>> AddGuestFirewallRuleAsync(string datacenterId, int vmId, FirewallRuleRequest request, CancellationToken ct = default) =>
        PostAsync<OperationResult>($"{Guest(datacenterId, vmId)}/firewall/rules", request, ct);

    public Task<ApiResponse<OperationResult>> UpdateGuestFirewallRuleAsync(string datacenterId, int vmId, int pos, FirewallRuleRequest request,
        CancellationToken ct = default) =>
        SendApiAsync<OperationResult>(() => http.PutAsJsonAsync(Url($"{Guest(datacenterId, vmId)}/firewall/rules/{pos.ToString(CultureInfo.InvariantCulture)}"), request,
            _PostOptions, ct), ct);

    public Task<ApiResponse<OperationResult>> DeleteGuestFirewallRuleAsync(string datacenterId, int vmId, int pos, string? digest, CancellationToken ct = default) =>
        SendApiAsync<OperationResult>(() => http.DeleteAsync(Url($"{Guest(datacenterId, vmId)}/firewall/rules/{pos.ToString(CultureInfo.InvariantCulture)}"
                                                                + (digest is null ? "" : $"?digest={E(digest)}")), ct), ct);

    public Task<ApiResponse<LinksDto>> GetLinksAsync(CancellationToken ct = default) => GetAsync<LinksDto>("/service-links", ct);

    public Task<ApiResponse<LinksDto>> GetGuestLinksAsync(string datacenterId, int vmId, CancellationToken ct = default) =>
        GetAsync<LinksDto>($"{Guest(datacenterId, vmId)}/service-links", ct);
}
