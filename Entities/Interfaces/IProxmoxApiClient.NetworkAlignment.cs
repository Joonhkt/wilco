using Entities.Models;

namespace Entities.Interfaces;

public partial interface IProxmoxApiClient
{
    // --- Alignment of the nodes' network names (Health, "Align names") ---
    Task<ApiResponse<NetworkAlignmentDto>> GetNetworkAlignmentAsync(string datacenterId, CancellationToken ct = default);
    Task<ApiResponse<JobDto>> ApplyNetworkAlignmentAsync(string datacenterId, NetworkAlignmentApplyRequest request, CancellationToken ct = default);
    Task<ApiResponse<JobDto>> PinNetworkCardsAsync(string datacenterId, NicPinRequest request, CancellationToken ct = default);

    /// <summary>"Pin and restart" these nodes: destination storages to choose per target node (read-only).</summary>
    Task<ApiResponse<IReadOnlyList<ArrivalChoiceDto>>> NicPinArrivalsAsync(string datacenterId, NicPinRequest request, CancellationToken ct = default);
}
