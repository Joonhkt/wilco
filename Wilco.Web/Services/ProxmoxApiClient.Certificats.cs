using Entities.Models;

namespace Wilco.Services;

/// <summary>Certificates page (Administration): list, import on a node, "Enable ACME", audit of wilco's import.</summary>
public sealed partial class ProxmoxApiClient
{
    public Task<ApiResponse<CertificatesOverviewDto>> GetCertificatesAsync(CancellationToken ct = default) => GetAsync<CertificatesOverviewDto>("/certificates", ct);

    public Task<ApiResponse<OperationResult>> ImportNodeCertificateAsync(string datacenterId, string node, NodeCertificateImportRequest request, CancellationToken ct = default) =>
        PostAsync<OperationResult>($"/certificates/{Uri.EscapeDataString(datacenterId)}/{Uri.EscapeDataString(node)}/import", request, ct);

    public Task<ApiResponse<OperationResult>> ActivateAcmeAsync(string datacenterId, string node, AcmeActivationRequest request, CancellationToken ct = default) =>
        PostAsync<OperationResult>($"/certificates/{Uri.EscapeDataString(datacenterId)}/{Uri.EscapeDataString(node)}/acme", request, ct);

    public Task<ApiResponse<OperationResult>> AcceptFingerprintAsync(string datacenterId, FingerprintAcceptRequest request, CancellationToken ct = default) =>
        PostAsync<OperationResult>($"/certificates/{Uri.EscapeDataString(datacenterId)}/fingerprint", request, ct);

    public Task<ApiResponse<bool>> AuditWilcoCertificateAsync(WilcoCertificateAuditRequest request, CancellationToken ct = default) =>
        PostAsync<bool>("/certificates/wilco/audit", request, ct);
}
