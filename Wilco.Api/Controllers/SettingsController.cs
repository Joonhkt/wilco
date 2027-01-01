using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Settings;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;
using static Entities.Localization.Text;

namespace Wilco.Api.Controllers;

/// <summary>Settings page: delays, thresholds, limits and options of the application, adjustable without recompiling.</summary>
[ApiController]
[Route("api/settings")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.ManageSettings)]
[Function(Capabilities.SettingsManage)]
public sealed class SettingsController(ISettingsService settings, ICurrentUserAccessor users, IPasskeyService passkeys) : ControllerBase
{
    /// <summary>All the settings, with their value in use and where it comes from.</summary>
    /// <response code="200">Settings.</response>
    [HttpGet]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<SettingDto>>), StatusCodes.Status200OK)]
    public ActionResult<ApiResponse<IReadOnlyList<SettingDto>>> GetAll() => Ok(ApiResponse<IReadOnlyList<SettingDto>>.Ok(settings.List()));

    /// <summary>Saves the value of a setting (validated: type, bounds, choices).</summary>
    /// <response code="200">Setting saved.</response>
    /// <response code="400">Invalid value.</response>
    /// <response code="403">Production arming by passkey switched off without the signature of an administrator passkey.</response>
    /// <response code="404">Unknown setting.</response>
    [HttpPut("{key}")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<SettingDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<SettingDto>>> SetAsync(string key, [FromBody] SettingUpdateRequest request, CancellationToken ct) =>
        Ok(ApiResponse<SettingDto>.Ok(await settings.SetAsync(SettingsConcurrency.Checked(settings, Generic(key), request), request.Value, users.Current, ct,
            request.Signature)));

    /// <summary>
    ///     Challenge to switch off "Production arming by passkey": an administrator passkey of the caller signs this gesture, once; the answer
    ///     goes in the <c>signature</c> of the save.
    /// </summary>
    /// <response code="200">Challenge, valid two minutes.</response>
    /// <response code="403">No active administrator passkey for this person.</response>
    [NotByToken]
    [HttpPost("production-passkey/challenge")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<PasskeyChallengeDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<PasskeyChallengeDto>>> ProductionPasskeyOffChallengeAsync(CancellationToken ct) =>
        Ok(ApiResponse<PasskeyChallengeDto>.Ok(await passkeys.SwitchOffChallengeAsync(users.Current, ct)));

    /// <summary>What "Production arming by passkey" would change for the schedules already approved: how many go on, which ones have to be signed.</summary>
    /// <response code="200">Number and names.</response>
    [HttpGet("production-passkey/schedules")]
    [ProducesResponseType(typeof(ApiResponse<PasskeySchedulesDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<PasskeySchedulesDto>>> ProductionPasskeySchedulesAsync([FromServices] ISchedulePasskeys schedules, CancellationToken ct) =>
        Ok(ApiResponse<PasskeySchedulesDto>.Ok(await schedules.PreviewAsync(ct)));

    /// <summary>Goes back to the value of the server configuration, or to the default.</summary>
    /// <response code="200">Setting reset.</response>
    [HttpDelete("{key}")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<SettingDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<SettingDto>>> ResetAsync(string key, CancellationToken ct) =>
        Ok(ApiResponse<SettingDto>.Ok(await settings.ResetAsync(Generic(key), users.Current, ct)));

    /// <summary>The application address only goes through its own window (armed, audited under its number): never through the generic row.</summary>
    internal static string Generic(string key) =>
        key == Entities.Settings.SecuritySettings.PublicAddress.Key ? throw ApiException.Validation(Messages.Error_PublicAddress_Dedicated) : key;
}

/// <summary>
///     Settings of the Steering group (costs, typical node, assumptions, snapshots) for the "Set the costs" function, without "Set up
///     settings": the Settings page reduced to this group. Any other key is refused (403).
/// </summary>
[ApiController]
[Route("api/settings/pilotage")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.ManagePilotageCosts)]
[Function(Capabilities.PilotageCosts)]
public sealed class PilotageSettingsController(ISettingsService settings, ICurrentUserAccessor users) : ControllerBase
{
    /// <summary>Settings of the Steering group, with their value in use and where it comes from.</summary>
    /// <response code="200">Settings.</response>
    [HttpGet]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<SettingDto>>), StatusCodes.Status200OK)]
    public ActionResult<ApiResponse<IReadOnlyList<SettingDto>>> GetAll() =>
        Ok(ApiResponse<IReadOnlyList<SettingDto>>.Ok(settings.List().Where(s => s.Group == SettingGroups.Pilotage).ToList()));

    /// <summary>Saves the value of a setting of the Steering group.</summary>
    /// <response code="200">Setting saved.</response>
    /// <response code="400">Invalid value.</response>
    /// <response code="403">Setting of another group.</response>
    /// <response code="404">Unknown setting.</response>
    [HttpPut("{key}")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<SettingDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<SettingDto>>> SetAsync(string key, [FromBody] SettingUpdateRequest request, CancellationToken ct)
    {
        EnsurePilotage(key);
        return Ok(ApiResponse<SettingDto>.Ok(await settings.SetAsync(SettingsConcurrency.Checked(settings, key, request), request.Value, users.Current, ct)));
    }

    /// <summary>Goes back to the value of the server configuration, or to the default.</summary>
    /// <response code="200">Setting reset.</response>
    /// <response code="403">Setting of another group.</response>
    [HttpDelete("{key}")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<SettingDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<SettingDto>>> ResetAsync(string key, CancellationToken ct)
    {
        EnsurePilotage(key);
        return Ok(ApiResponse<SettingDto>.Ok(await settings.ResetAsync(key, users.Current, ct)));
    }

    /// <summary>A known key outside the Steering group is refused; an unknown key gets the usual refusal (404).</summary>
    internal static void EnsurePilotage(string key)
    {
        if (SettingsCatalog.Find(key) is { } definition && definition.Group != SettingGroups.Pilotage)
            throw ApiException.Forbidden(F(Messages.Settings_Error_NotPilotage, definition.Label));
    }
}

/// <summary>Values of the settings the interface needs for any signed-in person (nothing sensitive).</summary>
[ApiController]
[Route("api/settings/public")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize]
[AnyAuthenticated]
public sealed class PublicSettingsController(ISettingsService settings) : ControllerBase
{
    /// <summary>Key → value of the public settings.</summary>
    /// <response code="200">Values.</response>
    [HttpGet]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyDictionary<string, string>>), StatusCodes.Status200OK)]
    public ActionResult<ApiResponse<IReadOnlyDictionary<string, string>>> Get() =>
        Ok(ApiResponse<IReadOnlyDictionary<string, string>>.Ok(settings.PublicValues()));
}

/// <summary>Saving a setting over a stale value (other tab or other administrator): refused, never silently overwritten.</summary>
internal static class SettingsConcurrency
{
    /// <summary>The key if the value in use is the one the person was seeing (or if they gave none); otherwise 409 with the current value.</summary>
    public static string Checked(ISettingsService settings, string key, SettingUpdateRequest request)
    {
        if (request.ExpectedValue is null)
            return key;
        var current = settings.List().FirstOrDefault(s => s.Key == key);
        if (current is not null && !string.Equals(current.Value, request.ExpectedValue, StringComparison.Ordinal))
            throw new ApiException(ApiErrorCodes.SettingChanged, F(Messages.Settings_Error_Changed, current.Label, current.Value), StatusCodes.Status409Conflict);
        return key;
    }
}
