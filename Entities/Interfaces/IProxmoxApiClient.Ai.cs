using Entities.Models;

namespace Entities.Interfaces;

public partial interface IProxmoxApiClient
{
    // --- AI: "Explain" an alert, Claude API key ---

    /// <summary>AI available (enabled and key found): otherwise no "Explain" button.</summary>
    Task<ApiResponse<AiStatusDto>> GetAiStatusAsync(CancellationToken ct = default);

    /// <summary>Explanation in three sentences at most (text masked by the API before sending).</summary>
    Task<ApiResponse<AiExplanationDto>> ExplainAsync(AiExplainRequest request, CancellationToken ct = default);

    /// <summary>Settings: where the key comes from (never the key).</summary>
    Task<ApiResponse<AiStatusDto>> GetAiKeyAsync(CancellationToken ct = default);

    Task<ApiResponse<AiStatusDto>> SetAiKeyAsync(AiKeyRequest request, CancellationToken ct = default);

    Task<ApiResponse<AiStatusDto>> DeleteAiKeyAsync(CancellationToken ct = default);

    // --- "It doesn't work" and history ---

    /// <summary>Other solutions, or the text to copy once the attempts are exhausted.</summary>
    Task<ApiResponse<AiExplanationDto>> RetryAiAsync(long conversationId, CancellationToken ct = default);

    /// <summary>Action started from a solution, and its outcome.</summary>
    Task<ApiResponse<bool>> ReportAiGestureAsync(long conversationId, AiGestureReport report, CancellationToken ct = default);

    /// <summary>"Run" a suggested read command in the VM, the container or on its node: masked output, 64 KB at most.</summary>
    Task<ApiResponse<AiCommandRunDto>> RunAiCommandAsync(string datacenterId, int vmId, AiCommandRequest request, CancellationToken ct = default);

    Task<ApiResponse<List<AiConversationSummaryDto>>> GetAiConversationsAsync(CancellationToken ct = default);

    Task<ApiResponse<AiConversationDto>> GetAiConversationAsync(long conversationId, CancellationToken ct = default);

    Task<ApiResponse<bool>> DeleteAiConversationAsync(long conversationId, CancellationToken ct = default);

    Task<ApiResponse<int>> DeleteAiConversationsAsync(CancellationToken ct = default);
}
