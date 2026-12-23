using Entities.Models;

namespace Wilco.Services;

public sealed partial class ProxmoxApiClient
{
    // --- Partners and classification of the clients' machines ---

    public Task<ApiResponse<IReadOnlyList<PartnerDto>>> GetPartnersAsync(CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<PartnerDto>>("/clients-registry/partners", ct);

    public Task<ApiResponse<PartnerDetailDto>> GetPartnerAsync(string code, CancellationToken ct = default) =>
        GetAsync<PartnerDetailDto>($"/clients-registry/partners/{E(code)}", ct);

    public Task<ApiResponse<PartnerDto>> CreatePartnerAsync(PartnerUpsertRequest request, CancellationToken ct = default) =>
        PostAsync<PartnerDto>("/clients-registry/partners", request, ct);

    public Task<ApiResponse<PartnerDto>> UpdatePartnerAsync(string code, PartnerUpsertRequest request, CancellationToken ct = default) =>
        SendApiAsync<PartnerDto>(() => http.PutAsJsonAsync(Url($"/clients-registry/partners/{E(code)}"), request, _PostOptions, ct), ct);

    public Task<ApiResponse<PartnerDto>> AttachPartnerClientsAsync(string code, PartnerAttachRequest request, CancellationToken ct = default) =>
        PostAsync<PartnerDto>($"/clients-registry/partners/{E(code)}/clients", request, ct);

    public Task<ApiResponse<PartnerDto>> DetachPartnerClientAsync(string code, string client, CancellationToken ct = default) =>
        SendApiAsync<PartnerDto>(() => http.DeleteAsync(Url($"/clients-registry/partners/{E(code)}/clients/{E(client)}"), ct), ct);

    public Task<ApiResponse<bool>> DeletePartnerAsync(string code, string confirm, CancellationToken ct = default) =>
        SendApiAsync<bool>(() => http.DeleteAsync(Url($"/clients-registry/partners/{E(code)}?confirm={E(confirm)}"), ct), ct);

    public Task<ApiResponse<IReadOnlyList<ServerClassItem>>> SetClientServersAsync(string code, ServerClassesRequest request, CancellationToken ct = default) =>
        SendApiAsync<IReadOnlyList<ServerClassItem>>(() => http.PutAsJsonAsync(Url($"/clients-registry/{E(code)}/servers"), request, _PostOptions, ct), ct);
}
