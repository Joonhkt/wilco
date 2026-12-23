using Entities.Models;

namespace Wilco.Services;

public sealed partial class ProxmoxApiClient
{
    // --- Ready-to-use templates ---

    public Task<ApiResponse<ReadyTemplateOptionsDto>> GetReadyTemplateOptionsAsync(string datacenterId, CancellationToken ct = default) =>
        GetAsync<ReadyTemplateOptionsDto>($"/datacenters/{E(datacenterId)}/ready-templates/options", ct);

    public Task<ApiResponse<ReadyTemplateReviewDto>> ReviewReadyTemplateAsync(string datacenterId, ReadyTemplateRequest request, CancellationToken ct = default) =>
        PostAsync<ReadyTemplateReviewDto>($"/datacenters/{E(datacenterId)}/ready-templates/review", request, ct);

    public Task<ApiResponse<JobDto>> StartReadyTemplateAsync(string datacenterId, ReadyTemplateRequest request, CancellationToken ct = default) =>
        PostAsync<JobDto>($"/datacenters/{E(datacenterId)}/ready-templates", request, ct);

    public Task<ApiResponse<JobDto>> UndoReadyTemplateAsync(string datacenterId, ReadyTemplateUndoRequest request, CancellationToken ct = default) =>
        PostAsync<JobDto>($"/datacenters/{E(datacenterId)}/ready-templates/undo", request, ct);

    public Task<ApiResponse<ReadyTemplateOptionsDto>> AllowReadySnippetsAsync(string datacenterId, ReadySnippetsRequest request, CancellationToken ct = default) =>
        PostAsync<ReadyTemplateOptionsDto>($"/datacenters/{E(datacenterId)}/ready-templates/allow-snippets", request, ct);
}
