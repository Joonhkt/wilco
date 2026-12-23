using Entities.Constants;
using Entities.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Services;

namespace Wilco.Api.Controllers;

/// <summary>Report mail: layout, keywords and their values, preview, trial.</summary>
[ApiController]
[Route("api/report-mail")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.ManageSettings)]
[Function(Capabilities.SettingsManage)]
public sealed class ReportMailController(IReportMailService reports, ICurrentUserAccessor users) : ControllerBase
{
    /// <summary>Saved layout (otherwise the default one), keyword values on the latest figures, places, last send.</summary>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Configuration.</response>
    [HttpGet]
    [ProducesResponseType(typeof(ApiResponse<ReportMailConfigDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ReportMailConfigDto>>> GetAsync(CancellationToken ct) =>
        Ok(ApiResponse<ReportMailConfigDto>.Ok(await reports.GetAsync(ct)));

    /// <summary>Saves the layout and the created keywords.</summary>
    /// <param name="layout">Subjects and keywords.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Saved.</response>
    /// <response code="400">Layout or keyword refused.</response>
    [HttpPut]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<ReportMailConfigDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ReportMailConfigDto>>> SaveAsync([FromBody] ReportLayoutDto layout, CancellationToken ct) =>
        Ok(ApiResponse<ReportMailConfigDto>.Ok(await reports.SaveAsync(layout, users.Current, ct)));

    /// <summary>Preview of a layout (not saved) on the latest figures.</summary>
    /// <param name="layout">Subjects and keywords.</param>
    /// <param name="shortVersion">Short version (otherwise the saved setting).</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Subject and HTML.</response>
    /// <response code="400">Layout refused.</response>
    [HttpPost("preview")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<ReportPreviewDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ReportPreviewDto>>> PreviewAsync([FromBody] ReportLayoutDto layout, [FromQuery(Name = "short")] bool? shortVersion,
        CancellationToken ct) =>
        Ok(ApiResponse<ReportPreviewDto>.Ok(await reports.PreviewAsync(layout, shortVersion, ct)));

    /// <summary>Values of the keywords of a layout (not saved) on the latest figures.</summary>
    /// <param name="layout">Subjects and keywords.</param>
    /// <response code="200">Values (empty: figures not read yet).</response>
    [HttpPost("values")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<ReportKeywordValueDto>>), StatusCodes.Status200OK)]
    public ActionResult<ApiResponse<IReadOnlyList<ReportKeywordValueDto>>> Values([FromBody] ReportLayoutDto layout) =>
        Ok(ApiResponse<IReadOnlyList<ReportKeywordValueDto>>.Ok(reports.Values(layout)));

    /// <summary>Sends a trial of the layout to the signed-in person, or to the given test recipient.</summary>
    /// <param name="layout">Subjects and keywords.</param>
    /// <param name="shortVersion">Short version (otherwise the saved setting).</param>
    /// <param name="recipient">Test recipient (otherwise the account address).</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Result of the trial.</response>
    /// <response code="400">Layout refused.</response>
    [HttpPost("test")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<ReportTestResultDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ReportTestResultDto>>> TestAsync([FromBody] ReportLayoutDto layout, [FromQuery(Name = "short")] bool? shortVersion,
        [FromQuery(Name = "to")] string? recipient, CancellationToken ct) =>
        Ok(ApiResponse<ReportTestResultDto>.Ok(await reports.TestAsync(layout, shortVersion, recipient, users.Current, ct)));
}
