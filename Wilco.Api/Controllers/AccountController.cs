using Entities.Models;
using Entities.Resources;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Services;

namespace Wilco.Api.Controllers;

/// <summary>
///     "My account": identity, password and rights of the signed-in person. Open to any authenticated account, even with a temporary
///     password (only these routes and "api/me/access" answer it); in "view as", read-only.
/// </summary>
[ApiController]
[Route("api/me")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize]
[AnyAuthenticated]
public sealed class AccountController(IAccountService accounts, IAccessContext access, ICurrentUserAccessor users, ILanguageService languages,
    IBulkBarService bulkBars, IDisplayScaleService displayScales, ITileStyleService tileStyles, ISnapshotBeforeUpdateService snapshotPrefs,
    IThemeService themes, IHiddenOperationsService hiddenOperations) : ControllerBase
{
    /// <summary>Account of the caller (or of the person viewed in "view as"): identity, password state, profiles, spaces, groups.</summary>
    /// <response code="200">Account (never a password).</response>
    [HttpGet("account")]
    [ProducesResponseType(typeof(ApiResponse<MyAccountDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<MyAccountDto>>> GetAsync(CancellationToken ct) =>
        Ok(ApiResponse<MyAccountDto>.Ok(await accounts.GetAsync(Current, users.Current, User.FindFirst("name")?.Value ?? User.Identity?.Name,
            User.Claims.Where(c => c.Type == "groups").Select(c => c.Value).ToList(), ct)));

    /// <summary>Corrects one's displayed name and email (local accounts of the database; the identifier stays with an admin).</summary>
    /// <response code="200">Account modified.</response>
    /// <response code="403">Entra ID account, server configuration account or Dev mode account: managed elsewhere.</response>
    /// <response code="409">Temporary password not yet changed.</response>
    [HttpPut("account")]
    // The verified address receives a temporary password: a key moves neither it nor the account.
    [NotByToken(nameof(Messages.Error_ApiToken_NoAccounts))]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<MyAccountDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<MyAccountDto>>> UpdateAsync([FromBody] MyAccountUpdateRequest request, CancellationToken ct) =>
        Ok(ApiResponse<MyAccountDto>.Ok(await accounts.UpdateAsync(Current, request, users.Current, ct)));

    /// <summary>
    ///     Changes one's password: the current one (or the temporary one), then the new one (at least 12 characters, 3 types out of 4, without
    ///     the identifier, different from the current one). Replacing a temporary password gives the rights back immediately.
    /// </summary>
    /// <response code="200">Password changed.</response>
    /// <response code="400">Wrong current password, or new password outside the policy.</response>
    /// <response code="403">Entra ID account, server configuration account or Dev mode account, or disabled account.</response>
    /// <response code="429">Too many attempts with a wrong current password: blocked for 5 minutes.</response>
    [HttpPost("password")]
    [NotByToken(nameof(Messages.Error_ApiToken_NoAccounts))]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<bool>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<bool>>> ChangePasswordAsync([FromBody] PasswordChangeRequest request, CancellationToken ct)
    {
        await accounts.ChangePasswordAsync(Current, request, users.Current, ct);
        return Ok(ApiResponse<bool>.Ok(true));
    }

    /// <summary>Sends a code by email to the address to be verified (mandatory); a new code replaces the previous one. Never the code in return.</summary>
    /// <response code="200">Code sent: masked address, end of validity, attempts allowed.</response>
    /// <response code="400">Missing or invalid address, unknown sending method.</response>
    /// <response code="403">Account managed elsewhere (Entra ID, OpenID, directory, configuration, demo).</response>
    /// <response code="409">Code not sent (mail not set up, server unreachable), or temporary password not yet changed.</response>
    [HttpPost("email/code")]
    [NotByToken(nameof(Messages.Error_ApiToken_NoAccounts))]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<EmailCodeSentDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<EmailCodeSentDto>>> SendEmailCodeAsync([FromBody] EmailCodeRequest request, CancellationToken ct) =>
        Ok(ApiResponse<EmailCodeSentDto>.Ok(await accounts.SendEmailCodeAsync(Current, request, users.Current, ct)));

    /// <summary>Verifies the received code: the address becomes that of the account, verified.</summary>
    /// <response code="200">Address verified.</response>
    /// <response code="400">Wrong code (attempts left), expired, out of attempts, or no pending code.</response>
    [HttpPost("email/verify")]
    [NotByToken(nameof(Messages.Error_ApiToken_NoAccounts))]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<MyAccountDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<MyAccountDto>>> VerifyEmailAsync([FromBody] EmailVerifyRequest request, CancellationToken ct) =>
        Ok(ApiResponse<MyAccountDto>.Ok(await accounts.VerifyEmailAsync(Current, request, users.Current, ct)));

    /// <summary>Theme, language and display size of the caller in one read: the shell does it once per opening.</summary>
    /// <response code="200">Display preferences.</response>
    [HttpGet("preferences")]
    [ProducesResponseType(typeof(ApiResponse<MyPreferencesDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<MyPreferencesDto>>> GetPreferencesAsync(CancellationToken ct) =>
        Ok(ApiResponse<MyPreferencesDto>.Ok(new MyPreferencesDto
        {
            Theme = await themes.GetMineAsync(users.Current, ct),
            Language = await languages.GetAsync(users.Current, ct),
            DisplayScale = await displayScales.GetAsync(users.Current, ct)
        }));

    /// <summary>Language of the caller: their choice, the default language of the Settings and the one retained for the interface.</summary>
    /// <response code="200">Language of the person.</response>
    [HttpGet("language")]
    [ProducesResponseType(typeof(ApiResponse<MyLanguageDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<MyLanguageDto>>> GetLanguageAsync(CancellationToken ct) =>
        Ok(ApiResponse<MyLanguageDto>.Ok(await languages.GetAsync(users.Current, ct)));

    /// <summary>Chooses one's language (fr, en), for the interface on all their devices and the emails sent to them; empty: default language.</summary>
    /// <response code="200">Language saved.</response>
    /// <response code="400">Unknown language.</response>
    [HttpPut("language")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<MyLanguageDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<MyLanguageDto>>> SetLanguageAsync([FromBody] MyLanguageRequest request, CancellationToken ct) =>
        Ok(ApiResponse<MyLanguageDto>.Ok(await languages.SetAsync(users.Current, request.Language, ct)));

    /// <summary>Position of the caller's grouped actions bar: their choice, that of the Settings and the one retained.</summary>
    /// <response code="200">Position of the bar.</response>
    [HttpGet("bulk-bar")]
    [ProducesResponseType(typeof(ApiResponse<MyBulkBarDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<MyBulkBarDto>>> GetBulkBarAsync(CancellationToken ct) =>
        Ok(ApiResponse<MyBulkBarDto>.Ok(await bulkBars.GetAsync(users.Current, ct)));

    /// <summary>Chooses the position of one's grouped actions bar (bottom, top), on all pages; empty: that of the Settings.</summary>
    /// <response code="200">Position saved.</response>
    /// <response code="400">Unknown position.</response>
    [HttpPut("bulk-bar")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<MyBulkBarDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<MyBulkBarDto>>> SetBulkBarAsync([FromBody] MyBulkBarRequest request, CancellationToken ct) =>
        Ok(ApiResponse<MyBulkBarDto>.Ok(await bulkBars.SetAsync(users.Current, request.Position, ct)));

    /// <summary>Display size of the caller: their choice, the default one (medium) and the one retained.</summary>
    /// <response code="200">Display size.</response>
    [HttpGet("display-scale")]
    [ProducesResponseType(typeof(ApiResponse<MyDisplayScaleDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<MyDisplayScaleDto>>> GetDisplayScaleAsync(CancellationToken ct) =>
        Ok(ApiResponse<MyDisplayScaleDto>.Ok(await displayScales.GetAsync(users.Current, ct)));

    /// <summary>Chooses one's display size (small, medium, large, xlarge), on all pages; empty: medium.</summary>
    /// <response code="200">Size saved.</response>
    /// <response code="400">Unknown size.</response>
    [HttpPut("display-scale")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<MyDisplayScaleDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<MyDisplayScaleDto>>> SetDisplayScaleAsync([FromBody] MyDisplayScaleRequest request, CancellationToken ct) =>
        Ok(ApiResponse<MyDisplayScaleDto>.Ok(await displayScales.SetAsync(users.Current, request.Scale, ct)));

    /// <summary>Kinds of operations (PBS verifications by default) and operations that the caller has hidden from the "running" lists.</summary>
    /// <response code="200">What is hidden.</response>
    [HttpGet("hidden-operations")]
    [ProducesResponseType(typeof(ApiResponse<MyHiddenOperationsDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<MyHiddenOperationsDto>>> GetHiddenOperationsAsync(CancellationToken ct) =>
        Ok(ApiResponse<MyHiddenOperationsDto>.Ok(await hiddenOperations.GetAsync(users.Current, ct)));

    /// <summary>Hides or shows again a kind of operation (always) or an operation (as long as it runs) in the caller's "running" lists.</summary>
    /// <response code="200">What is hidden after the choice.</response>
    /// <response code="400">Neither a kind nor an operation, or both.</response>
    [HttpPut("hidden-operations")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<MyHiddenOperationsDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<MyHiddenOperationsDto>>> SetHiddenOperationsAsync([FromBody] MyHideOperationRequest request, CancellationToken ct) =>
        Ok(ApiResponse<MyHiddenOperationsDto>.Ok(await hiddenOperations.SetAsync(users.Current, request, ct)));

    /// <summary>Style of the CPU and RAM tiles of the caller's VM page: 1 to 4 and details under the circle.</summary>
    /// <response code="200">Style of the tiles.</response>
    [HttpGet("tile-style")]
    [ProducesResponseType(typeof(ApiResponse<MyTileStyleDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<MyTileStyleDto>>> GetTileStyleAsync(CancellationToken ct) =>
        Ok(ApiResponse<MyTileStyleDto>.Ok(await tileStyles.GetAsync(users.Current, ct)));

    /// <summary>Chooses the style of one's CPU and RAM tiles (1 to 4) and/or the details under the circle; an absent field stays as is.</summary>
    /// <response code="200">Style saved.</response>
    /// <response code="400">Unknown style.</response>
    [HttpPut("tile-style")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<MyTileStyleDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<MyTileStyleDto>>> SetTileStyleAsync([FromBody] MyTileStyleRequest request, CancellationToken ct) =>
        Ok(ApiResponse<MyTileStyleDto>.Ok(await tileStyles.SetAsync(users.Current, request.Style, request.ShowDetails, ct)));

    /// <summary>The caller's "Snapshot before a package update": Yes by default.</summary>
    /// <response code="200">Choice retained.</response>
    [HttpGet("snapshot-before-update")]
    [ProducesResponseType(typeof(ApiResponse<MySnapshotBeforeUpdateDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<MySnapshotBeforeUpdateDto>>> GetSnapshotBeforeUpdateAsync(CancellationToken ct) =>
        Ok(ApiResponse<MySnapshotBeforeUpdateDto>.Ok(await snapshotPrefs.GetAsync(users.Current, ct)));

    /// <summary>Remembers Yes or No for the "Snapshot before the update" box of the package windows.</summary>
    /// <response code="200">Choice saved.</response>
    [HttpPut("snapshot-before-update")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<MySnapshotBeforeUpdateDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<MySnapshotBeforeUpdateDto>>> SetSnapshotBeforeUpdateAsync([FromBody] MySnapshotBeforeUpdateRequest request, CancellationToken ct) =>
        Ok(ApiResponse<MySnapshotBeforeUpdateDto>.Ok(await snapshotPrefs.SetAsync(users.Current, request.Enabled, ct)));

    private EffectiveAccessDto Current => access.Required();
}
