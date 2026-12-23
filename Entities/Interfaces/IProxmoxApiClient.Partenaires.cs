using Entities.Models;

namespace Entities.Interfaces;

public partial interface IProxmoxApiClient
{
    // --- Partners and classification of the clients' machines ---
    Task<ApiResponse<IReadOnlyList<PartnerDto>>> GetPartnersAsync(CancellationToken ct = default);
    Task<ApiResponse<PartnerDetailDto>> GetPartnerAsync(string code, CancellationToken ct = default);
    Task<ApiResponse<PartnerDto>> CreatePartnerAsync(PartnerUpsertRequest request, CancellationToken ct = default);
    Task<ApiResponse<PartnerDto>> UpdatePartnerAsync(string code, PartnerUpsertRequest request, CancellationToken ct = default);
    Task<ApiResponse<PartnerDto>> AttachPartnerClientsAsync(string code, PartnerAttachRequest request, CancellationToken ct = default);
    Task<ApiResponse<PartnerDto>> DetachPartnerClientAsync(string code, string client, CancellationToken ct = default);
    Task<ApiResponse<bool>> DeletePartnerAsync(string code, string confirm, CancellationToken ct = default);
    Task<ApiResponse<IReadOnlyList<ServerClassItem>>> SetClientServersAsync(string code, ServerClassesRequest request, CancellationToken ct = default);
}
