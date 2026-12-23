using Entities.Constants;
using Entities.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Services;

namespace Wilco.Api.Controllers;

/// <summary>
///     AI: "Explain" a Health alert or a failed task (those who see Health); Claude API key entered in
///     Settings (never sent back).
/// </summary>
[ApiController]
[Route("api/ai")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.ExplainAlerts)]
[Function(Capabilities.Infrastructure)]
public sealed class AiController(IAiExplainService ai, ICurrentUserAccessor users) : ControllerBase
{
    /// <summary>AI available (enabled and key found): otherwise, the "Explain" button does not appear.</summary>
    /// <response code="200">State of the AI.</response>
    [HttpGet("status")]
    [ProducesResponseType(typeof(ApiResponse<AiStatusDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<AiStatusDto>>> GetStatusAsync(CancellationToken ct) =>
        Ok(ApiResponse<AiStatusDto>.Ok(await ai.GetStatusAsync(ct)));

    /// <summary>Explains an alert in three sentences at most (text masked before sending, response kept in cache).</summary>
    /// <response code="200">Explanation (or "Explanation unavailable" if the model refuses).</response>
    /// <response code="400">Text missing or too long.</response>
    /// <response code="409">AI disabled or without a key.</response>
    /// <response code="502">Claude API unreachable, busy, or key refused.</response>
    [HttpPost("explain")]
    [ReadOnlyAction]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<AiExplanationDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<AiExplanationDto>>> ExplainAsync([FromBody] AiExplainRequest request, CancellationToken ct) =>
        Ok(ApiResponse<AiExplanationDto>.Ok(await ai.ExplainAsync(request, users.Current, ct)));

    /// <summary>"It doesn't work": other solutions (one call), then, once the attempts are used up, the text ready to copy (without a call).</summary>
    /// <response code="200">New solutions, or the text to copy.</response>
    /// <response code="404">Unknown conversation or another person's.</response>
    [HttpPost("conversations/{id:long}/retry")]
    [ReadOnlyAction]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<AiExplanationDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<AiExplanationDto>>> RetryAsync(long id, CancellationToken ct) =>
        Ok(ApiResponse<AiExplanationDto>.Ok(await ai.RetryAsync(id, users.Current, ct)));

    /// <summary>Action started from a solution and its outcome (the action itself goes through its usual route, arming and audit).</summary>
    /// <response code="200">Noted.</response>
    /// <response code="404">Unknown conversation or another person's.</response>
    [HttpPost("conversations/{id:long}/gesture")]
    // Writes (a read key does not erase it). The role and function of the class still apply; the attribute only tells
    // the coverage guards that this is one's own conversation, not an action on the infrastructure.
    [AnyAuthenticated]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<bool>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<bool>>> ReportGestureAsync(long id, [FromBody] AiGestureReport report, CancellationToken ct)
    {
        await ai.ReportGestureAsync(id, report, users.Current, ct);
        return Ok(ApiResponse<bool>.Ok(true));
    }

    /// <summary>History of the person ("Conversations" tab of Tasks), most recent first.</summary>
    /// <response code="200">Their conversations.</response>
    [HttpGet("conversations")]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<AiConversationSummaryDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<AiConversationSummaryDto>>>> ListAsync(CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<AiConversationSummaryDto>>.Ok(await ai.ListConversationsAsync(users.Current, ct)));

    /// <summary>A conversation, reopened as a page.</summary>
    /// <response code="200">The conversation.</response>
    /// <response code="404">Unknown conversation or another person's.</response>
    [HttpGet("conversations/{id:long}")]
    [ProducesResponseType(typeof(ApiResponse<AiConversationDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<AiConversationDto>>> GetAsync(long id, CancellationToken ct) =>
        Ok(ApiResponse<AiConversationDto>.Ok(await ai.GetConversationAsync(id, users.Current, ct)));

    /// <summary>Deletes one of one's conversations.</summary>
    /// <response code="200">Deleted.</response>
    /// <response code="404">Unknown conversation or another person's.</response>
    [HttpDelete("conversations/{id:long}")]
    // Writes (a read key does not erase it). The role and function of the class still apply; the attribute only tells
    // the coverage guards that this is one's own conversation, not an action on the infrastructure.
    [AnyAuthenticated]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<bool>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<bool>>> DeleteAsync(long id, CancellationToken ct)
    {
        await ai.DeleteConversationAsync(id, users.Current, ct);
        return Ok(ApiResponse<bool>.Ok(true));
    }

    /// <summary>Deletes all one's conversations.</summary>
    /// <response code="200">Number deleted.</response>
    [HttpDelete("conversations")]
    // Writes (a read key does not erase it). The role and function of the class still apply; the attribute only tells
    // the coverage guards that this is one's own conversation, not an action on the infrastructure.
    [AnyAuthenticated]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<int>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<int>>> DeleteAllAsync(CancellationToken ct) =>
        Ok(ApiResponse<int>.Ok(await ai.DeleteConversationsAsync(users.Current, ct)));
}

/// <summary>Template of the backup email proposed by the AI (Settings): reviewed in the preview before being saved.</summary>
[ApiController]
[Route("api/ai/mail-template")]
[EnableRateLimiting("strict")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.ManageSettings)]
[Function(Capabilities.SettingsManage)]
public sealed class AiMailTemplateController(IAiExplainService ai, ICurrentUserAccessor users) : ControllerBase
{
    /// <summary>Proposes an HTML template from a wish (nothing is saved).</summary>
    /// <param name="request">Wish and current template.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Proposed template (empty if the model refuses).</response>
    /// <response code="400">Wish missing or too long.</response>
    /// <response code="409">AI disabled or without a key.</response>
    /// <response code="502">Claude API unreachable, busy, or key refused.</response>
    [HttpPost]
    [ReadOnlyAction]
    [ProducesResponseType(typeof(ApiResponse<AiMailTemplateDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<AiMailTemplateDto>>> ProposeAsync([FromBody] AiMailTemplateRequest request, CancellationToken ct) =>
        Ok(ApiResponse<AiMailTemplateDto>.Ok(await ai.ProposeMailTemplateAsync(request, users.Current, ct)));
}

/// <summary>Claude API key entered in Settings (Health theme): saved encrypted or removed, never sent back.</summary>
[ApiController]
[Route("api/ai/key")]
[EnableRateLimiting("strict")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.ManageSettings)]
[Function(Capabilities.SettingsManage)]
public sealed class AiKeyController(IAiExplainService ai, ICurrentUserAccessor users) : ControllerBase
{
    /// <summary>Where the key comes from (Settings, environment variable, simulated demo, none): never the key itself.</summary>
    /// <response code="200">State of the AI.</response>
    [HttpGet]
    [EnableRateLimiting("standard")]
    [ProducesResponseType(typeof(ApiResponse<AiStatusDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<AiStatusDto>>> GetAsync(CancellationToken ct) =>
        Ok(ApiResponse<AiStatusDto>.Ok(await ai.GetStatusAsync(ct)));

    /// <summary>Saves the Claude API key (encrypted in the database, never sent back); audited without the key.</summary>
    /// <response code="200">State of the AI.</response>
    /// <response code="400">Invalid key.</response>
    [HttpPut]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<AiStatusDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<AiStatusDto>>> SetKeyAsync([FromBody] AiKeyRequest request, CancellationToken ct) =>
        Ok(ApiResponse<AiStatusDto>.Ok(await ai.SetKeyAsync(request.Key, users.Current, ct)));

    /// <summary>Removes the entered key (the ANTHROPIC_API_KEY variable of the server is still read); audited.</summary>
    /// <response code="200">State of the AI.</response>
    [HttpDelete]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<AiStatusDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<AiStatusDto>>> DeleteKeyAsync(CancellationToken ct) =>
        Ok(ApiResponse<AiStatusDto>.Ok(await ai.DeleteKeyAsync(users.Current, ct)));
}
