using Entities.Models;

namespace Entities.Interfaces;

/// <summary>Load and capacity report: target CPU of a node and "before / after" reference of a datacenter.</summary>
public partial interface IProxmoxApiClient
{
    Task<ApiResponse<LoadCpuTargetDto>> SaveLoadCpuTargetAsync(string datacenterId, string node, LoadCpuTargetRequest request, CancellationToken ct = default);
    Task<ApiResponse<bool>> RemoveLoadCpuTargetAsync(string datacenterId, string node, CancellationToken ct = default);
    Task<ApiResponse<bool>> SaveLoadReferenceAsync(string datacenterId, string timeframe, string cf, CancellationToken ct = default);
    Task<ApiResponse<bool>> RemoveLoadReferenceAsync(string datacenterId, CancellationToken ct = default);
}
