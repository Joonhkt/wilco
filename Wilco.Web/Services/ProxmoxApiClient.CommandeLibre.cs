using Entities.Models;

namespace Wilco.Services;

public sealed partial class ProxmoxApiClient
{
    // --- VM page: free-form command in the web interface ---

    public Task<ApiResponse<GuestCommandLimitsDto>> GetGuestCommandLimitsAsync(string datacenterId, int vmId, CancellationToken ct = default) =>
        GetAsync<GuestCommandLimitsDto>($"{Guest(datacenterId, vmId)}/command/limits", ct);

    /// <summary>Call as long as the longest allowed command (beyond the 5-minute timeout of the other calls).</summary>
    public Task<ApiResponse<GuestCommandResultDto>> RunGuestCommandAsync(string datacenterId, int vmId, GuestCommandRequest request, CancellationToken ct = default) =>
        SendApiAsync<GuestCommandResultDto>(() =>
        {
            var message = new HttpRequestMessage(HttpMethod.Post, Url($"{Guest(datacenterId, vmId)}/command"))
            {
                Content = System.Net.Http.Json.JsonContent.Create(request, options: _PostOptions)
            };
            message.Options.Set(ApiTimeoutHandler.Timeout, Entities.Services.GuestCommandRules.WebDeadline);
            return http.SendAsync(message, ct);
        }, ct);
}
