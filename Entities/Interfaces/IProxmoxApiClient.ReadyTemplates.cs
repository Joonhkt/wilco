using Entities.Models;

namespace Entities.Interfaces;

public partial interface IProxmoxApiClient
{
    // --- Ready-to-use templates ---

    Task<ApiResponse<ReadyTemplateOptionsDto>> GetReadyTemplateOptionsAsync(string datacenterId, CancellationToken ct = default);

    Task<ApiResponse<ReadyTemplateReviewDto>> ReviewReadyTemplateAsync(string datacenterId, ReadyTemplateRequest request, CancellationToken ct = default);

    Task<ApiResponse<JobDto>> StartReadyTemplateAsync(string datacenterId, ReadyTemplateRequest request, CancellationToken ct = default);

    Task<ApiResponse<JobDto>> UndoReadyTemplateAsync(string datacenterId, ReadyTemplateUndoRequest request, CancellationToken ct = default);

    /// <summary>"Allow snippets" on the storage suggested for this node (arming, audit); returns the choices read again.</summary>
    Task<ApiResponse<ReadyTemplateOptionsDto>> AllowReadySnippetsAsync(string datacenterId, ReadySnippetsRequest request, CancellationToken ct = default);
}
