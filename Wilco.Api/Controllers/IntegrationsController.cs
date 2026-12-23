using Entities.Constants;
using Entities.Localization;
using Entities.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Entities.Resources;
using Wilco.Api.Services;
using Wilco.Api.Services.Connexion;

namespace Wilco.Api.Controllers;

/// <summary>
///     Integrations: mail (SMTP), Microsoft Teams and Odoo, and connectors of the Clients space (Semaphore, Guacamole, Uptime Kuma).
///     Secrets are never sent back.
/// </summary>
[ApiController]
[Route("api/integrations")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.ManageIntegrations)]
[Function(Capabilities.IntegrationsManage)]
public sealed class IntegrationsController(IIntegrationService integrations, ICurrentUserAccessor users, ITeamsAppService teamsApp, IAuditService audit)
    : ControllerBase
{
    /// <summary>Settings of each integration (without secret: only HasSecret says whether there is one), with its state and last test.</summary>
    /// <response code="200">Mail, Teams, Odoo, Semaphore, Guacamole, Uptime Kuma.</response>
    [HttpGet]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<IntegrationDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<IntegrationDto>>>> GetAllAsync(CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<IntegrationDto>>.Ok(await integrations.GetAllAsync(ct)));

    /// <summary>Saves the settings of an integration. Empty secret = kept; audited without the secret.</summary>
    /// <param name="type">Smtp, Teams, Odoo, Semaphore, Guacamole or UptimeKuma.</param>
    /// <param name="request">Settings.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Settings saved.</response>
    /// <response code="400">Invalid settings.</response>
    [HttpPut("{type}")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<IntegrationDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IntegrationDto>>> SaveAsync(IntegrationType type, [FromBody] IntegrationUpsertRequest request,
        CancellationToken ct) =>
        Ok(ApiResponse<IntegrationDto>.Ok(await integrations.SaveAsync(type, request, users.Current, ct)));

    /// <summary>
    ///     Tests the form values (empty secret: the saved one): test mail (to the caller or to To), Teams test message,
    ///     Odoo connection (test ticket only if CreateTicket), or reading of a connector (Semaphore projects, Guacamole connections,
    ///     Uptime Kuma monitors, without running or changing anything, with what the connector's wizard gets from it); AddressOnly: does the
    ///     service answer at the address (without account or token, never retained as the last test)? A failure of the channel or the service
    ///     comes back as a result, not as an HTTP error.
    /// </summary>
    /// <param name="type">Smtp, Teams, Odoo, Semaphore, Guacamole or UptimeKuma.</param>
    /// <param name="request">Settings to test and test options.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Test result (success or detailed failure).</response>
    /// <response code="400">Incomplete settings or invalid test recipient.</response>
    [HttpPost("{type}/test")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<IntegrationTestResult>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IntegrationTestResult>>> TestAsync(IntegrationType type, [FromBody] IntegrationTestRequest request,
        CancellationToken ct) =>
        Ok(ApiResponse<IntegrationTestResult>.Ok(await integrations.TestAsync(type, request, users.Current, ct)));

    /// <summary>
    ///     Teams app for personal notifications (zip: manifest.json + two icons), to be uploaded once in the Teams admin
    ///     center. Application name and public address taken from the settings; audited.
    /// </summary>
    /// <response code="200">The package (content in base64 in the JSON response).</response>
    /// <response code="400">Entra ID not connected, or public address (https) absent.</response>
    [HttpGet("entra/teams-app")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<TeamsAppPackageDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<TeamsAppPackageDto>>> GetTeamsAppAsync(CancellationToken ct)
    {
        var package = await teamsApp.BuildAsync(ct);
        await audit.LogAsync(users.Current, AuditActions.SignInMethod, AuditEntityTypes.Integration, "connexion-entra",
            new AuditContext { EntityName = "Connexion à Entra ID", Detail = AuditDetail.Of(nameof(Messages.AuditText_TeamsAppDownloaded)) });
        return Ok(ApiResponse<TeamsAppPackageDto>.Ok(package));
    }
}

/// <summary>Notification log: mails, Teams messages and Odoo tickets, sent or not.</summary>
[ApiController]
[Route("api/notifications")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.ManageIntegrations)]
[Function(Capabilities.IntegrationsManage)]
public sealed class NotificationsController(IIntegrationService integrations) : ControllerBase
{
    /// <summary>
    ///     Page of the log, most recent first (channel, status, period, text filters). Next page: pass NextCursor back in before.
    ///     Channel and status accept several values, as repeated parameters (channels=Email&amp;channels=Teams, statuses=Failed&amp;
    ///     statuses=Disabled): a line passes if it carries one of them; the old channel and status parameters are added to them.
    /// </summary>
    /// <response code="200">Page.</response>
    [HttpGet]
    [ProducesResponseType(typeof(ApiResponse<NotificationPage>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<NotificationPage>>> GetAsync([FromQuery] NotificationQuery query, CancellationToken ct) =>
        Ok(ApiResponse<NotificationPage>.Ok(await integrations.GetNotificationsAsync(query, ct)));

    /// <summary>
    ///     Summary of the last days (setting "notifications.resume.jours", 30 by default): attempts sent, failed and
    ///     "channel inactive", per channel (mail, Teams, Odoo) and in total. Figures of the Integrations page.
    /// </summary>
    /// <response code="200">Summary, the three channels in order.</response>
    [HttpGet("summary")]
    [ProducesResponseType(typeof(ApiResponse<NotificationSummaryDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<NotificationSummaryDto>>> GetSummaryAsync(CancellationToken ct) =>
        Ok(ApiResponse<NotificationSummaryDto>.Ok(await integrations.GetNotificationSummaryAsync(ct)));
}
