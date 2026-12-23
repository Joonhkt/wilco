using System.Net.Http.Headers;
using Entities.Models;

namespace Wilco.Services;

public sealed partial class ProxmoxApiClient
{
    // --- Application templates ---

    public Task<ApiResponse<IReadOnlyList<AppTemplateDto>>> GetAppTemplatesAsync(CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<AppTemplateDto>>("/app-templates", ct);

    public Task<ApiResponse<AppTemplateDto>> SaveAppTemplateAsync(long? id, AppTemplateSaveRequest request, CancellationToken ct = default) =>
        id is { } existing ? PutAsync<AppTemplateDto>($"/app-templates/{existing}", request, ct) : PostAsync<AppTemplateDto>("/app-templates", request, ct);

    public Task<ApiResponse<bool>> DeleteAppTemplateAsync(long id, CancellationToken ct = default) =>
        SendApiAsync<bool>(() => http.DeleteAsync(Url($"/app-templates/{id}"), ct), ct);

    public Task<ApiResponse<AppTemplateDto>> UploadAppTemplateFileAsync(long id, string fileName, Stream content, long length, CancellationToken ct = default) =>
        SendApiAsync<AppTemplateDto>(() =>
        {
            var request = new HttpRequestMessage(HttpMethod.Post, Url($"/app-templates/{id}/file?fileName={E(fileName)}"));
            var body = new StreamContent(content, 81920);
            body.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            body.Headers.ContentLength = length;
            request.Content = body;
            request.Options.Set(ApiTimeoutHandler.Timeout, TimeSpan.FromHours(1));
            return http.SendAsync(request, ct);
        }, ct);

    public Task<ApiResponse<IReadOnlyList<AppTemplateLaunchDto>>> GetLaunchableAppTemplatesAsync(CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<AppTemplateLaunchDto>>("/app-templates/launchable", ct);

    public Task<ApiResponse<AppInstallChoicesDto>> GetAppInstallChoicesAsync(string datacenterId, int vmId, CancellationToken ct = default) =>
        GetAsync<AppInstallChoicesDto>($"/app-templates/choices?datacenterId={E(datacenterId)}&vmId={vmId}", ct);

    public Task<ApiResponse<JobDto>> InstallAppAsync(AppInstallRequest request, CancellationToken ct = default) =>
        PostAsync<JobDto>("/app-templates/install", request, ct);

    public Task<ApiResponse<AppInstallPlanDto>> PlanAppInstallAsync(AppInstallRequest request, CancellationToken ct = default) =>
        PostAsync<AppInstallPlanDto>("/app-templates/install/plan", request, ct);
}
