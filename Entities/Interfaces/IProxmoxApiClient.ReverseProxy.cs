using Entities.Models;

namespace Entities.Interfaces;

public partial interface IProxmoxApiClient
{
    // --- Reverse proxy page: proxies declared in Integrations, sites read by wilco ---

    /// <summary>Each proxy and its sites; <paramref name="refresh" />: read again at once.</summary>
    Task<ApiResponse<ReverseProxyPageDto>> GetReverseProxiesAsync(bool refresh = false, CancellationToken ct = default);

    /// <summary>Declared proxies, without reading them (Integrations).</summary>
    Task<ApiResponse<IReadOnlyList<ReverseProxyDto>>> GetReverseProxyConfigAsync(CancellationToken ct = default);

    /// <summary>Saves (<paramref name="id" /> null: new) a proxy; empty password: the saved one is kept.</summary>
    Task<ApiResponse<ReverseProxyDto>> SaveReverseProxyAsync(string? id, ReverseProxyRequest request, CancellationToken ct = default);

    Task<ApiResponse<bool>> DeleteReverseProxyAsync(string id, CancellationToken ct = default);

    /// <summary>Reads the proxy at once ("Try").</summary>
    Task<ApiResponse<ReverseProxyReadingDto>> ReadReverseProxyAsync(string id, CancellationToken ct = default);

    // --- Sites written by wilco ---

    /// <summary>Is "Install the write account" possible? The VM of the proxy's server and the exact command, or the reason; nothing is written.</summary>
    Task<ApiResponse<ReverseProxyAccountProbeDto>> ProbeReverseProxyAccountAsync(string id, CancellationToken ct = default);

    /// <summary>Runs the command that was read in the proxy's VM through the QEMU agent (armed), then the SSH test of the account.</summary>
    Task<ApiResponse<ReverseProxyAccountResultDto>> InstallReverseProxyAccountAsync(string id, ReverseProxyAccountRequest request, CancellationToken ct = default);

    /// <summary>"Connect": the action read (read, read and write, remove write), the VM and the exact command, or the reason; nothing is written.</summary>
    Task<ApiResponse<ReverseProxyAccountProbeDto>> ProbeReverseProxyAccessAsync(string id, ReverseProxyAccountStep step, CancellationToken ct = default);

    /// <summary>"Connect": runs the action's command that was read in the proxy's VM through the QEMU agent (armed), then the test.</summary>
    Task<ApiResponse<ReverseProxyAccountResultDto>> InstallReverseProxyAccessAsync(string id, ReverseProxyAccountStep step, ReverseProxyAccountRequest request, CancellationToken ct = default);

    /// <summary>What the window offers for the proxy; with <paramref name="site" />, the wilco site as written.</summary>
    Task<ApiResponse<ReverseProxyEditOptionsDto>> GetReverseProxySiteOptionsAsync(string id, string? site, CancellationToken ct = default);

    /// <summary>Preview of a change, without writing anything.</summary>
    Task<ApiResponse<ReverseProxySitePreviewDto>> PreviewReverseProxySiteAsync(string id, ReverseProxySiteRequest request, string? pageHost, CancellationToken ct = default);

    /// <summary>Preview of a bulk action (remove, change the target) on ticked wilco sites.</summary>
    Task<ApiResponse<ReverseProxySitePreviewDto>> PreviewReverseProxySitesAsync(string id, ReverseProxySiteBatchRequest request, string? pageHost, CancellationToken ct = default);

    /// <summary>Applies a preview (armed, audited, rolled back if the proxy refuses).</summary>
    Task<ApiResponse<ReverseProxySiteResultDto>> ApplyReverseProxySiteAsync(string id, ReverseProxySiteApplyRequest request, CancellationToken ct = default);
}
