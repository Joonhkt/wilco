using Entities.Models;

namespace Wilco.Services;

public sealed partial class ProxmoxApiClient
{
    // --- AI: "Explain" an alert, Claude API key ---

    public Task<ApiResponse<AiStatusDto>> GetAiStatusAsync(CancellationToken ct = default) => GetAsync<AiStatusDto>("/ai/status", ct);

    public Task<ApiResponse<AiExplanationDto>> ExplainAsync(AiExplainRequest request, CancellationToken ct = default) =>
        PostAsync<AiExplanationDto>("/ai/explain", request, ct);

    public Task<ApiResponse<AiStatusDto>> GetAiKeyAsync(CancellationToken ct = default) => GetAsync<AiStatusDto>("/ai/key", ct);

    public Task<ApiResponse<AiStatusDto>> SetAiKeyAsync(AiKeyRequest request, CancellationToken ct = default) =>
        SendApiAsync<AiStatusDto>(() => http.PutAsJsonAsync(Url("/ai/key"), request, _PostOptions, ct), ct);

    public Task<ApiResponse<AiStatusDto>> DeleteAiKeyAsync(CancellationToken ct = default) =>
        SendApiAsync<AiStatusDto>(() => http.DeleteAsync(Url("/ai/key"), ct), ct);

    public Task<ApiResponse<AiExplanationDto>> RetryAiAsync(long conversationId, CancellationToken ct = default) =>
        PostAsync<AiExplanationDto>($"/ai/conversations/{conversationId}/retry", new { }, ct);

    public Task<ApiResponse<bool>> ReportAiGestureAsync(long conversationId, AiGestureReport report, CancellationToken ct = default) =>
        PostAsync<bool>($"/ai/conversations/{conversationId}/gesture", report, ct);

    public Task<ApiResponse<AiCommandRunDto>> RunAiCommandAsync(string datacenterId, int vmId, AiCommandRequest request, CancellationToken ct = default) =>
        PostAsync<AiCommandRunDto>($"{Guest(datacenterId, vmId)}/ai-command", request, ct);

    public Task<ApiResponse<List<AiConversationSummaryDto>>> GetAiConversationsAsync(CancellationToken ct = default) =>
        GetAsync<List<AiConversationSummaryDto>>("/ai/conversations", ct);

    public Task<ApiResponse<AiConversationDto>> GetAiConversationAsync(long conversationId, CancellationToken ct = default) =>
        GetAsync<AiConversationDto>($"/ai/conversations/{conversationId}", ct);

    public Task<ApiResponse<bool>> DeleteAiConversationAsync(long conversationId, CancellationToken ct = default) =>
        SendApiAsync<bool>(() => http.DeleteAsync(Url($"/ai/conversations/{conversationId}"), ct), ct);

    public Task<ApiResponse<int>> DeleteAiConversationsAsync(CancellationToken ct = default) =>
        SendApiAsync<int>(() => http.DeleteAsync(Url("/ai/conversations"), ct), ct);
}
