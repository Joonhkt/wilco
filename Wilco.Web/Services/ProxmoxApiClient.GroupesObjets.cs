using Entities.Models;

namespace Wilco.Services;

public sealed partial class ProxmoxApiClient
{
    // --- Permissions › Objects: object groups, "Where is it used?", object search ---

    public Task<ApiResponse<IReadOnlyList<ObjectGroupDto>>> GetObjectGroupsAsync(CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<ObjectGroupDto>>("/rights/objects/groups", ct);

    public Task<ApiResponse<ObjectGroupDto>> GetObjectGroupAsync(string id, CancellationToken ct = default) =>
        GetAsync<ObjectGroupDto>($"/rights/objects/groups/{E(id)}", ct);

    public Task<ApiResponse<ObjectGroupDto>> CreateObjectGroupAsync(ObjectGroupUpsertRequest request, CancellationToken ct = default) =>
        PostAsync<ObjectGroupDto>("/rights/objects/groups", request, ct);

    public Task<ApiResponse<ObjectGroupDto>> UpdateObjectGroupAsync(string id, ObjectGroupUpsertRequest request, CancellationToken ct = default) =>
        PutAsync<ObjectGroupDto>($"/rights/objects/groups/{E(id)}", request, ct);

    public Task<ApiResponse<ObjectGroupChangeDto>> PreviewObjectGroupChangeAsync(string? id, ObjectGroupUpsertRequest request, CancellationToken ct = default) =>
        PostAsync<ObjectGroupChangeDto>(id is null ? "/rights/objects/groups/changes" : $"/rights/objects/groups/changes?id={E(id)}", request, ct);

    public Task<ApiResponse<ObjectGroupDeletePreviewDto>> PreviewObjectGroupDeleteAsync(string id, CancellationToken ct = default) =>
        GetAsync<ObjectGroupDeletePreviewDto>($"/rights/objects/groups/{E(id)}/delete-preview", ct);

    public Task<ApiResponse<ObjectGroupDeletePreviewDto>> DeleteObjectGroupAsync(string id, CancellationToken ct = default) =>
        SendApiAsync<ObjectGroupDeletePreviewDto>(() => http.DeleteAsync(Url($"/rights/objects/groups/{E(id)}"), ct), ct);

    public Task<ApiResponse<IReadOnlyDictionary<string, IReadOnlyList<ObjectHolderDto>>>> GetObjectGroupsGivenAsync(CancellationToken ct = default) =>
        GetAsync<IReadOnlyDictionary<string, IReadOnlyList<ObjectHolderDto>>>("/rights/objects/given", ct);

    public Task<ApiResponse<ObjectUsageDto>> GetObjectUsageAsync(ObjectMemberType type, string id, CancellationToken ct = default) =>
        GetAsync<ObjectUsageDto>($"/rights/objects/usage?type={type}&id={E(id)}", ct);

    public Task<ApiResponse<IReadOnlyList<ObjectSearchResultDto>>> SearchObjectsAsync(string? query, ObjectMemberType? type, string? datacenterId = null,
        bool fresh = false, CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<ObjectSearchResultDto>>(
            $"/rights/objects/search?q={E(query ?? "")}{(type is { } t ? $"&type={t}" : "")}{(datacenterId is null ? "" : $"&datacenterId={E(datacenterId)}")}{(fresh ? "&fresh=true" : "")}", ct);
}
