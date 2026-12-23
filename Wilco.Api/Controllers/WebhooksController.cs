using Entities.Constants;
using Entities.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Services;

namespace Wilco.Api.Controllers;

/// <summary>
///     Outgoing webhooks (Integrations): name, address, format (JSON, Slack, Mattermost, GitLab trigger), signing secret.
///     The address and the secret are kept encrypted and never come out; each webhook is added to the systems of Settings › Notifications.
/// </summary>
[ApiController]
[Route("api/webhooks")]
[EnableRateLimiting("strict")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.ManageIntegrations)]
[Function(Capabilities.IntegrationsManage)]
public sealed class WebhooksController(IWebhookService webhooks, ICurrentUserAccessor users) : ControllerBase
{
    /// <summary>Declared webhooks, without address or secret.</summary>
    /// <response code="200">Webhooks, by name.</response>
    [HttpGet]
    [EnableRateLimiting("standard")]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<WebhookDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<WebhookDto>>>> GetAllAsync(CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<WebhookDto>>.Ok(await webhooks.GetAllAsync(ct)));

    /// <summary>Declares a webhook.</summary>
    /// <response code="200">Webhook saved (without address or secret).</response>
    /// <response code="400">Input refused.</response>
    [HttpPost]
    [ProducesResponseType(typeof(ApiResponse<WebhookDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<WebhookDto>>> AddAsync(WebhookRequest request, CancellationToken ct) =>
        Ok(ApiResponse<WebhookDto>.Ok(await webhooks.SaveAsync(null, request, users.Current, ct)));

    /// <summary>Edits a webhook; empty address or secret: the saved ones are kept.</summary>
    /// <response code="200">Webhook saved.</response>
    /// <response code="404">Unknown webhook.</response>
    [HttpPut("{id}")]
    [ProducesResponseType(typeof(ApiResponse<WebhookDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<WebhookDto>>> UpdateAsync(string id, WebhookRequest request, CancellationToken ct) =>
        Ok(ApiResponse<WebhookDto>.Ok(await webhooks.SaveAsync(id, request, users.Current, ct)));

    /// <summary>Removes a webhook (it disappears from the rows of Settings › Notifications).</summary>
    /// <response code="200">Webhook removed.</response>
    /// <response code="404">Unknown webhook.</response>
    [HttpDelete("{id}")]
    [ProducesResponseType(typeof(ApiResponse<bool>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<bool>>> DeleteAsync(string id, CancellationToken ct)
    {
        await webhooks.DeleteAsync(id, users.Current, ct);
        return Ok(ApiResponse<bool>.Ok(true));
    }

    /// <summary>"Send a test" of a webhook not saved yet, with the values of the form.</summary>
    /// <response code="200">Outcome of the test (recorded in the notification log).</response>
    /// <response code="400">Input refused.</response>
    [HttpPost("test")]
    [ProducesResponseType(typeof(ApiResponse<IntegrationTestResult>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IntegrationTestResult>>> TestNewAsync(WebhookRequest request, CancellationToken ct) =>
        Ok(ApiResponse<IntegrationTestResult>.Ok(await webhooks.TestAsync(null, request, users.Current, ct)));

    /// <summary>"Send a test" of a saved webhook; empty address or secret in the form: the saved ones.</summary>
    /// <response code="200">Outcome of the test (recorded in the notification log).</response>
    /// <response code="404">Unknown webhook.</response>
    [HttpPost("{id}/test")]
    [ProducesResponseType(typeof(ApiResponse<IntegrationTestResult>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IntegrationTestResult>>> TestAsync(string id, WebhookRequest request, CancellationToken ct) =>
        Ok(ApiResponse<IntegrationTestResult>.Ok(await webhooks.TestAsync(id, request, users.Current, ct)));
}
