using Entities.Models;

namespace Wilco.Services;

public sealed partial class ProxmoxApiClient
{
    public Task<ApiResponse<NetworkAlignmentDto>> GetNetworkAlignmentAsync(string datacenterId, CancellationToken ct = default) =>
        GetAsync<NetworkAlignmentDto>($"/datacenters/{E(datacenterId)}/network-alignment", ct);

    public Task<ApiResponse<JobDto>> ApplyNetworkAlignmentAsync(string datacenterId, NetworkAlignmentApplyRequest request, CancellationToken ct = default) =>
        PostAsync<JobDto>($"/datacenters/{E(datacenterId)}/network-alignment/apply", request, ct);

    public Task<ApiResponse<JobDto>> PinNetworkCardsAsync(string datacenterId, NicPinRequest request, CancellationToken ct = default) =>
        PostAsync<JobDto>($"/datacenters/{E(datacenterId)}/network-alignment/nic-pin", request, ct);

    public Task<ApiResponse<IReadOnlyList<ArrivalChoiceDto>>> NicPinArrivalsAsync(string datacenterId, NicPinRequest request, CancellationToken ct = default) =>
        PostAsync<IReadOnlyList<ArrivalChoiceDto>>($"/datacenters/{E(datacenterId)}/network-alignment/nic-pin/arrivals", request, ct);
}
