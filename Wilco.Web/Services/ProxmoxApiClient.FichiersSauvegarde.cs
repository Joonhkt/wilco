using System.Globalization;
using Entities.Models;

namespace Wilco.Services;

public sealed partial class ProxmoxApiClient
{
    // --- Files of a PBS backup ---

    public Task<ApiResponse<BackupFileListDto>> GetBackupFilesAsync(string datacenterId, int vmId, string volume, string path, CancellationToken ct = default) =>
        GetAsync<BackupFileListDto>($"{BackupFiles(datacenterId, vmId)}?volume={E(volume)}&path={E(path)}", ct);

    public Task<ApiResponse<BackupFileSearchDto>> SearchBackupFilesAsync(string datacenterId, int vmId, string volume, string path, string query,
        CancellationToken ct = default) =>
        GetAsync<BackupFileSearchDto>($"{BackupFiles(datacenterId, vmId)}/search?volume={E(volume)}&path={E(path)}&q={E(query)}", ct);

    public Task<ApiResponse<string?>> GetBackupFilesAccessAsync(string datacenterId, int vmId, IReadOnlyList<string> storages, CancellationToken ct = default) =>
        GetAsync<string?>($"{BackupFiles(datacenterId, vmId)}/access{(storages.Count == 0 ? "" : "?" + string.Join('&', storages.Select(s => $"storage={E(s)}")))}", ct);

    public Task<ApiResponse<BackupFileRestoreResult>> RestoreBackupFileAsync(string datacenterId, int vmId, BackupFileRestoreRequest request,
        CancellationToken ct = default) =>
        PostAsync<BackupFileRestoreResult>($"{BackupFiles(datacenterId, vmId)}/restore", request, ct);

    public Task<HttpResponseMessage> OpenBackupFilesDownloadAsync(string datacenterId, int vmId, string query, CancellationToken ct = default)
    {
        // No "view as" here: the header follows the circuit, a download is a browser request (the person themselves).
        var request = new HttpRequestMessage(HttpMethod.Get, Url($"{BackupFiles(datacenterId, vmId)}/download?{query}"));
        request.Options.Set(ApiTimeoutHandler.Streamed, true);
        return http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
    }

    private static string BackupFiles(string datacenterId, int vmId) =>
        $"/datacenters/{E(datacenterId)}/guests/{vmId.ToString(CultureInfo.InvariantCulture)}/backup-files";
}
