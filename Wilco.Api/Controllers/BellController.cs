using Entities.Constants;
using Entities.Services;
using Entities.Models;
using Entities.Resources;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Services;

namespace Wilco.Api.Controllers;

/// <summary>
///     Header bell: one notification center per person. Each family follows the rights of the page
///     it opens: Clients (scope of the clients), Tasks (one's own; Move reminders with inventory reading), Admin
///     (rights management on all), Vulnerabilities and Nodes (inventory reading). Read / unread per person, on all their devices; under
///     "View as", the bell of the person viewed, read-only (any write is refused by ViewAsGuard).
/// </summary>
[ApiController]
[Route("api/bell")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize]
[AnyAuthenticated]
public sealed class BellController(IBellService bell, IAccessContext access, ICurrentUserAccessor users, ILaboService labo, INotificationChoices choices,
    INotificationDestinations destinations, IPersonalChannels channels, IAccountService accounts)
    : ControllerBase
{
    /// <summary>
    ///     My notifications: for each family opened by my rights, each channel (bell, email, Teams, webhook): chosen or not, by
    ///     me or by default (my profiles, otherwise wilco), and usable (email: an address; Teams and webhook: my destination set).
    /// </summary>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">My choices.</response>
    [HttpGet("choices")]
    [ProducesResponseType(typeof(ApiResponse<NotificationChoicesDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<NotificationChoicesDto>>> GetChoicesAsync(CancellationToken ct) =>
        Ok(ApiResponse<NotificationChoicesDto>.Ok(await choices.GetMineAsync(await ViewerAsync(ct), ct)));

    /// <summary>Saves my choices (bell, email, Teams, webhook; families opened by my rights), audited.</summary>
    /// <param name="request">Family × channel rows to change.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">My updated choices.</response>
    /// <response code="400">Channel or family refused.</response>
    [HttpPut("choices")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<NotificationChoicesDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<NotificationChoicesDto>>> SetChoicesAsync([FromBody] NotificationChoicesRequest request, CancellationToken ct) =>
        Ok(ApiResponse<NotificationChoicesDto>.Ok(await choices.SetMineAsync(await ViewerAsync(ct), request?.Choices ?? [], ct)));

    /// <summary>"Back to my profile's values": erases my choices (bell, email, Teams, webhook), audited; my destinations remain.</summary>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">My choices, those of my profiles.</response>
    [HttpDelete("choices")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<NotificationChoicesDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<NotificationChoicesDto>>> ResetChoicesAsync(CancellationToken ct) =>
        Ok(ApiResponse<NotificationChoicesDto>.Ok(await choices.ResetMineAsync(await ViewerAsync(ct), ct)));

    /// <summary>My destinations (My account › Notifications): my email address, my Teams, my webhook (its address never comes out).</summary>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">My destinations.</response>
    [HttpGet("destinations")]
    [ProducesResponseType(typeof(ApiResponse<NotificationDestinationsDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<NotificationDestinationsDto>>> GetDestinationsAsync(CancellationToken ct) =>
        Ok(ApiResponse<NotificationDestinationsDto>.Ok(await destinations.GetAsync(await ViewerAsync(ct), ct)));

    /// <summary>Saves my webhook (address and format), audited; the address is encrypted and never read back.</summary>
    /// <param name="request">Address and format.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">My updated destinations.</response>
    /// <response code="400">Address or format refused.</response>
    [HttpPut("destinations/webhook")]
    [NotByToken(nameof(Messages.Error_ApiToken_NoDestinations))]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<NotificationDestinationsDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<NotificationDestinationsDto>>> SetWebhookAsync([FromBody] PersonalWebhookRequest request, CancellationToken ct) =>
        Ok(ApiResponse<NotificationDestinationsDto>.Ok(await destinations.SaveWebhookAsync(await ViewerAsync(ct), request, ct)));

    /// <summary>"Link my Teams": finds me in Entra ID by the address of my account, audited.</summary>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">My updated destinations.</response>
    /// <response code="400">No address, Entra ID not connected, person not found or missing permission.</response>
    [HttpPut("destinations/teams")]
    [NotByToken(nameof(Messages.Error_ApiToken_NoDestinations))]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<NotificationDestinationsDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<NotificationDestinationsDto>>> LinkTeamsAsync(CancellationToken ct) =>
        Ok(ApiResponse<NotificationDestinationsDto>.Ok(await destinations.LinkTeamsAsync(await ViewerAsync(ct), ct)));

    /// <summary>Removes my Teams or webhook destination, audited.</summary>
    /// <param name="route">Teams or Webhook.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">My updated destinations.</response>
    [HttpDelete("destinations/{route}")]
    [NotByToken(nameof(Messages.Error_ApiToken_NoDestinations))]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<NotificationDestinationsDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<NotificationDestinationsDto>>> RemoveDestinationAsync(NotificationRoute route, CancellationToken ct) =>
        Ok(ApiResponse<NotificationDestinationsDto>.Ok(await destinations.RemoveAsync(await ViewerAsync(ct), route, ct)));

    /// <summary>"Test": sends a test message to my Teams or my webhook; the result is written to the notification log.</summary>
    /// <param name="route">Teams or Webhook.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Result of the test.</response>
    /// <response code="400">Destination not set.</response>
    [HttpPost("destinations/{route}/test")]
    [NotByToken(nameof(Messages.Error_ApiToken_NoDestinations))]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<IntegrationTestResult>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IntegrationTestResult>>> TestDestinationAsync(NotificationRoute route, CancellationToken ct) =>
        Ok(ApiResponse<IntegrationTestResult>.Ok(await channels.TestAsync(await ViewerAsync(ct), route, ct)));

    /// <summary>Panel of the person: new then read ones (kept for the configured time), families and their counts, unreadable sources.</summary>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Bell of the person.</response>
    [HttpGet]
    [ProducesResponseType(typeof(ApiResponse<BellDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<BellDto>>> GetAsync(CancellationToken ct) =>
        Ok(ApiResponse<BellDto>.Ok(await bell.GetAsync(await ViewerAsync(ct), ct)));

    /// <summary>My account › Notifications: the families, opened by the rights or not, followed or muted.</summary>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Families of the person.</response>
    [HttpGet("families")]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<BellFamilyDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<BellFamilyDto>>>> GetFamiliesAsync(CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<BellFamilyDto>>.Ok(await bell.GetFamiliesAsync(await ViewerAsync(ct), ct)));

    /// <summary>Mutes or unmutes families (the others stay followed): a muted family no longer rings, its pages remain.</summary>
    /// <param name="request">Muted families.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Updated families.</response>
    [HttpPut("families")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<BellFamilyDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<BellFamilyDto>>>> SetFamiliesAsync([FromBody] BellFamiliesRequest request, CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<BellFamilyDto>>.Ok(await bell.SetMutedAsync(await ViewerAsync(ct), request?.Muted ?? [], ct)));

    /// <summary>
    ///     Marks lines as read ("Mark read" on hover, or line opened): the person's state only, nothing is modified elsewhere.
    /// </summary>
    /// <param name="request">Keys of the lines.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Reads saved.</response>
    [HttpPost("read")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<bool>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<bool>>> ReadAsync([FromBody] BellReadRequest request, CancellationToken ct)
    {
        await bell.MarkReadAsync(Owner, request?.Keys ?? [], ct);
        return Ok(ApiResponse<bool>.Ok(true));
    }

    /// <summary>"Mark all read": the new ones of the chosen filter (none: all families).</summary>
    /// <param name="request">Chosen filter.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Updated bell.</response>
    [HttpPost("read-all")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<BellDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<BellDto>>> ReadAllAsync([FromBody] BellReadAllRequest request, CancellationToken ct) =>
        Ok(ApiResponse<BellDto>.Ok(await bell.MarkAllReadAsync(await ViewerAsync(ct), request?.Family, ct)));

    /// <summary>The person of the bell: the one viewed under "View as" (read-only), otherwise the caller.</summary>
    private string Owner => HttpContext.Items[WilcoClaimsTransformation.ViewAsItem] as string ?? users.Current.Id;

    private async Task<BellViewer> ViewerAsync(CancellationToken ct)
    {
        var viewingAs = HttpContext.Items.ContainsKey(WilcoClaimsTransformation.ViewAsItem);
        var inventory = InRole(UserRoles.ReadInventory) && !access.Scope(Capabilities.Infrastructure).IsEmpty;
        var allowed = new HashSet<BellFamily> { BellFamily.Tasks };
        var useClients = InRole(UserRoles.UseClients);
        if (useClients && !access.Scope(Capabilities.ClientsView).IsEmpty)
            allowed.Add(BellFamily.Clients);
        if (access.Allows(Capabilities.RightsManage))
            allowed.Add(BellFamily.Admin);
        if (inventory)
        {
            allowed.Add(BellFamily.Vulnerabilities);
            allowed.Add(BellFamily.Nodes);
            allowed.Add(BellFamily.Backups);
            allowed.Add(BellFamily.Operations);
        }

        if (!access.Scope(Capabilities.LaboUse).IsEmpty || !access.Scope(Capabilities.LaboExtensions).IsEmpty)
            allowed.Add(BellFamily.Labo);

        return new BellViewer(Owner, viewingAs ? null : await accounts.VerifiedMailAsync(access.Current, users.Current, ct), allowed, inventory && !viewingAs,
            await ConnectivityController.ViewerAsync(access, labo, ct), access.Current, users.Current,
            UiAccess.ClientsFirst(useClients, InRole(UserRoles.ManageSettings)), !viewingAs && users.Current.TokenId is null);
    }

    private bool InRole(string roles) => roles.Split(',', StringSplitOptions.TrimEntries).Any(User.IsInRole);
}
