using Entities.Constants;
using Entities.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;

namespace Wilco.Api.Controllers;

/// <summary>Certificates page (Administration): reserved for the infra admin; import and ACME armed (veto), import of wilco's audited.</summary>
[ApiController]
[Route("api/certificates")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.ManageCertificates)]
[Function(Capabilities.Certificates)]
public sealed class CertificatesController(ICertificatesService certificates, ICurrentUserAccessor users) : ControllerBase
{
    /// <summary>Node certificates and pinned fingerprints, with the thresholds of the Settings.</summary>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">List.</response>
    [HttpGet]
    [ProducesResponseType(typeof(ApiResponse<CertificatesOverviewDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<CertificatesOverviewDto>>> GetAsync(CancellationToken ct) =>
        Ok(ApiResponse<CertificatesOverviewDto>.Ok(await certificates.GetAsync(ct)));

    /// <summary>Imports a certificate (PEM chain and key) onto a node; pveproxy reloads.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="node">Node.</param>
    /// <param name="request">Certificate and key, never kept.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Imported.</response>
    [HttpPost("{datacenterId}/{node}/import")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<OperationResult>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<OperationResult>>> ImportNodeAsync(string datacenterId, string node, [FromBody] NodeCertificateImportRequest request,
        CancellationToken ct) =>
        Ok(ApiResponse<OperationResult>.Ok(await certificates.ImportNodeAsync(datacenterId, Valid(node), request, users.Current, ct)));

    /// <summary>Turns on ACME on a node: account, domain, HTTP or DNS challenge, then order of the certificate.</summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="node">Node.</param>
    /// <param name="request">Account, domain and challenge.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Order started.</response>
    [HttpPost("{datacenterId}/{node}/acme")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<OperationResult>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<OperationResult>>> ActivateAcmeAsync(string datacenterId, string node, [FromBody] AcmeActivationRequest request,
        CancellationToken ct) =>
        Ok(ApiResponse<OperationResult>.Ok(await certificates.ActivateAcmeAsync(datacenterId, Valid(node), request, users.Current, ct)));

    /// <summary>
    ///     "Accept the new fingerprint": the pinned fingerprint of the datacenter replaced by the one it presents, read again at the time of the action
    ///     and identical to the confirmed one; arming required, audited on success as on failure.
    /// </summary>
    /// <param name="datacenterId">Datacenter.</param>
    /// <param name="request">Old and new fingerprint, as shown.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Fingerprint pinned again.</response>
    [HttpPost("{datacenterId}/fingerprint")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<OperationResult>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<OperationResult>>> AcceptFingerprintAsync(string datacenterId, [FromBody] FingerprintAcceptRequest request,
        CancellationToken ct)
    {
        await certificates.AcceptFingerprintAsync(datacenterId, request, users.Current, ct);
        return Ok(ApiResponse<OperationResult>.Ok(new OperationResult()));
    }

    /// <summary>Audit trace of the import of wilco's certificate (the interface reloads its HTTPS binding itself).</summary>
    /// <param name="request">Subject, fingerprint, expiry date, and the refusal if there is one.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Audited.</response>
    [HttpPost("wilco/audit")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<bool>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<bool>>> AuditWilcoAsync([FromBody] WilcoCertificateAuditRequest request, CancellationToken ct)
    {
        await certificates.AuditWilcoAsync(request, users.Current, ct);
        return Ok(ApiResponse<bool>.Ok(true));
    }

    private static string Valid(string node) =>
        Entities.Validation.ProxmoxValidator.NodeName(node) is { } invalid ? throw ApiException.Validation(invalid) : node;
}
