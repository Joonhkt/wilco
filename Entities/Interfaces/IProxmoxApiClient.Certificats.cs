using Entities.Models;

namespace Entities.Interfaces;

/// <summary>Certificates page (Administration): list, import on a node, "Enable ACME", audit of wilco's import.</summary>
public partial interface IProxmoxApiClient
{
    Task<ApiResponse<CertificatesOverviewDto>> GetCertificatesAsync(CancellationToken ct = default);

    Task<ApiResponse<OperationResult>> ImportNodeCertificateAsync(string datacenterId, string node, NodeCertificateImportRequest request, CancellationToken ct = default);

    Task<ApiResponse<OperationResult>> ActivateAcmeAsync(string datacenterId, string node, AcmeActivationRequest request, CancellationToken ct = default);

    /// <summary>"Accept the new fingerprint" of a datacenter (Certificates): read again at the time of the action, arming, no. 2156.</summary>
    Task<ApiResponse<OperationResult>> AcceptFingerprintAsync(string datacenterId, FingerprintAcceptRequest request, CancellationToken ct = default);

    Task<ApiResponse<bool>> AuditWilcoCertificateAsync(WilcoCertificateAuditRequest request, CancellationToken ct = default);
}
