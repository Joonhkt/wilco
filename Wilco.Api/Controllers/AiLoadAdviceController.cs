using Entities.Constants;
using Entities.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Services;

namespace Wilco.Api.Controllers;

/// <summary>
///     "Ask the AI" of the Load report: improvement suggestions by axis (configuration, CPU, RAM, storage, network, hardware)
///     from a numeric summary of the report, without secrets or real names. Same rights as "Explain"; nothing is applied.
/// </summary>
[ApiController]
[Route("api/ai/load-advice")]
[EnableRateLimiting("strict")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.ExplainAlerts)]
[Function(Capabilities.Infrastructure)]
public sealed class AiLoadAdviceController(ILoadAdviceService advice, ICurrentUserAccessor users) : ControllerBase
{
    /// <summary>Reads the requested report again, sends it summarized and masked to the AI, returns its suggestions by axis.</summary>
    /// <param name="request">Scope of the displayed report and checked axes.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Suggestions by axis (or refusal from the model).</response>
    /// <response code="400">No axis.</response>
    /// <response code="409">AI disabled or without a key.</response>
    /// <response code="502">Claude API unreachable, busy, or key refused.</response>
    [HttpPost]
    [ReadOnlyAction]
    [ProducesResponseType(typeof(ApiResponse<AiLoadAdviceDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<AiLoadAdviceDto>>> AdviseAsync([FromBody] AiLoadAdviceRequest request, CancellationToken ct) =>
        Ok(ApiResponse<AiLoadAdviceDto>.Ok(await advice.AdviseAsync(request, users.Current, ct)));

    /// <summary>AI opinion on the capacity of an axis (CPU, RAM, storage or IOwait tile) of a cluster, from the figures of <c>Dc.Capacity</c>.</summary>
    /// <param name="request">Cluster, period of the displayed report and axis.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">A few lines on the capacity (or refusal from the model).</response>
    /// <response code="400">Missing cluster or axis.</response>
    /// <response code="409">AI disabled or without a key.</response>
    /// <response code="502">Claude API unreachable, busy, or key refused.</response>
    [HttpPost("capacity")]
    [ReadOnlyAction]
    [ProducesResponseType(typeof(ApiResponse<AiCapacityAdviceDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<AiCapacityAdviceDto>>> AdviseCapacityAsync([FromBody] AiCapacityAdviceRequest request, CancellationToken ct) =>
        Ok(ApiResponse<AiCapacityAdviceDto>.Ok(await advice.AdviseCapacityAsync(request, users.Current, ct)));
}
