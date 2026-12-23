using Entities.Models;

namespace Entities.Interfaces;

public partial interface IProxmoxApiClient
{
    // --- Rights › Objects: object groups, "Where is it used?", object search (api/rights/objects) ---

    /// <summary>Object groups: automatic datacenter groups first, then by name.</summary>
    Task<ApiResponse<IReadOnlyList<ObjectGroupDto>>> GetObjectGroupsAsync(CancellationToken ct = default);

    /// <summary>A group, with its objects that the inventory no longer knows marked "not found".</summary>
    Task<ApiResponse<ObjectGroupDto>> GetObjectGroupAsync(string id, CancellationToken ct = default);

    Task<ApiResponse<ObjectGroupDto>> CreateObjectGroupAsync(ObjectGroupUpsertRequest request, CancellationToken ct = default);

    Task<ApiResponse<ObjectGroupDto>> UpdateObjectGroupAsync(string id, ObjectGroupUpsertRequest request, CancellationToken ct = default);

    /// <summary>"What it changes" before saving (<paramref name="id" /> null: new group).</summary>
    Task<ApiResponse<ObjectGroupChangeDto>> PreviewObjectGroupChangeAsync(string? id, ObjectGroupUpsertRequest request, CancellationToken ct = default);

    /// <summary>Before deleting: a named refusal, or the groups it will be removed from.</summary>
    Task<ApiResponse<ObjectGroupDeletePreviewDto>> PreviewObjectGroupDeleteAsync(string id, CancellationToken ct = default);

    Task<ApiResponse<ObjectGroupDeletePreviewDto>> DeleteObjectGroupAsync(string id, CancellationToken ct = default);

    /// <summary>"Where is it used?" for an object or a group.</summary>
    Task<ApiResponse<ObjectUsageDto>> GetObjectUsageAsync(ObjectMemberType type, string id, CancellationToken ct = default);

    /// <summary>"Given to" for all groups in one read: per group, those who hold it directly.</summary>
    Task<ApiResponse<IReadOnlyDictionary<string, IReadOnlyList<ObjectHolderDto>>>> GetObjectGroupsGivenAsync(CancellationToken ct = default);

    /// <summary>Inventory objects by name and kind (object picker).</summary>
    Task<ApiResponse<IReadOnlyList<ObjectSearchResultDto>>> SearchObjectsAsync(string? query, ObjectMemberType? type, string? datacenterId = null,
        bool fresh = false, CancellationToken ct = default);
}
