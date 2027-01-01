using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Services.Connexion;

namespace Wilco.Api.Controllers;

/// <summary>
///     Settings › Security › Connection: OpenID Connect providers (assistant, test) and Active Directory. Secrets are
///     encrypted in the database and never returned (<see cref="SignInProviderDto.HasSecret" />).
/// </summary>
[ApiController]
[Route("api/signin-methods")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.ManageSettings)]
[Function(Capabilities.SettingsManage)]
// Break-glass account (Infra admin, password in the response), provider, directory: never written by an API token, like Permissions.
[NotByToken(nameof(Messages.Error_ApiToken_NoAccounts), WritesOnly = true)]
public sealed class SignInMethodsController(ISignInMethodStore store, ISignInService signIn, IBreakGlassService breakGlass, ICurrentUserAccessor users)
    : ControllerBase
{
    /// <summary>Local accounts, providers and directory, without any secret.</summary>
    /// <response code="200">Sign-in methods.</response>
    [HttpGet]
    [ProducesResponseType(typeof(ApiResponse<SignInMethodsDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<SignInMethodsDto>>> GetAsync(CancellationToken ct) =>
        Ok(ApiResponse<SignInMethodsDto>.Ok(await store.GetAsync(ct)));

    /// <summary>Adds an OpenID Connect provider (encrypted secret).</summary>
    /// <response code="200">Provider added.</response>
    /// <response code="400">Invalid setting.</response>
    [HttpPost("providers")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<SignInProviderDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<SignInProviderDto>>> AddAsync([FromBody] SignInProviderRequest request, CancellationToken ct) =>
        Ok(ApiResponse<SignInProviderDto>.Ok(await store.AddProviderAsync(request, users.Current, ct)));

    /// <summary>Edits a provider; an empty secret keeps the saved one.</summary>
    /// <response code="200">Provider edited.</response>
    [HttpPut("providers/{id}")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<SignInProviderDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<SignInProviderDto>>> UpdateAsync(string id, [FromBody] SignInProviderRequest request, CancellationToken ct) =>
        Ok(ApiResponse<SignInProviderDto>.Ok(await store.UpdateProviderAsync(id, request, users.Current, ct)));

    /// <summary>Removes a provider: its button disappears from the login page.</summary>
    /// <response code="200">Provider removed.</response>
    [HttpDelete("providers/{id}")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<bool>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<bool>>> DeleteAsync(string id, CancellationToken ct)
    {
        await store.DeleteProviderAsync(id, users.Current, ct);
        return Ok(ApiResponse<bool>.Ok(true));
    }

    /// <summary>Tests a provider as it is in the assistant (discovery, secret, Graph permission for Entra ID), without saving it.</summary>
    /// <response code="200">Test result.</response>
    [HttpPost("providers/test")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<SignInTestResultDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<SignInTestResultDto>>> TestAsync([FromBody] SignInProviderTestRequest request, CancellationToken ct) =>
        Ok(ApiResponse<SignInTestResultDto>.Ok(await signIn.TestProviderAsync(request, users.Current, ct)));

    /// <summary>Sets up the directory; an empty password keeps the saved one; an authority can be added to the trust.</summary>
    /// <response code="200">Directory set up.</response>
    [HttpPut("directory")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<DirectorySettingsDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<DirectorySettingsDto>>> SetDirectoryAsync([FromBody] DirectorySettingsRequest request, CancellationToken ct) =>
        Ok(ApiResponse<DirectorySettingsDto>.Ok(await store.SetDirectoryAsync(request, users.Current, ct)));

    /// <summary>Removes the directory: the login page only accepts local accounts and providers.</summary>
    /// <response code="200">Directory removed.</response>
    [HttpDelete("directory")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<bool>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<bool>>> DeleteDirectoryAsync(CancellationToken ct)
    {
        await store.DeleteDirectoryAsync(users.Current, ct);
        return Ok(ApiResponse<bool>.Ok(true));
    }

    /// <summary>Creates a break-glass account: Infra admin on all, never Blocked; strong password returned only once.</summary>
    /// <response code="200">Account created, with its password.</response>
    /// <response code="400">Invalid username or name.</response>
    /// <response code="409">Username already taken or reserved.</response>
    [HttpPost("break-glass")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<BreakGlassPasswordDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<BreakGlassPasswordDto>>> CreateBreakGlassAsync([FromBody] BreakGlassRequest request, CancellationToken ct) =>
        Ok(ApiResponse<BreakGlassPasswordDto>.Ok(await breakGlass.CreateAsync(request, users.Current, ct)));

    /// <summary>Draws a new strong password for a break-glass account (returned only once); the old one is no longer valid.</summary>
    /// <response code="200">New password.</response>
    [HttpPost("break-glass/{id}/password")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<BreakGlassPasswordDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<BreakGlassPasswordDto>>> RenewBreakGlassAsync(string id, CancellationToken ct) =>
        Ok(ApiResponse<BreakGlassPasswordDto>.Ok(await breakGlass.RenewPasswordAsync(id, users.Current, ct)));

    /// <summary>Deletes a break-glass account; the last one stays.</summary>
    /// <response code="200">Account deleted.</response>
    /// <response code="409">Last break-glass account.</response>
    [HttpDelete("break-glass/{id}")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<bool>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<bool>>> DeleteBreakGlassAsync(string id, CancellationToken ct)
    {
        await breakGlass.DeleteAsync(id, users.Current, ct);
        return Ok(ApiResponse<bool>.Ok(true));
    }

    /// <summary>Tests the directory as it is in the window (encrypted connection, read account, people and groups read).</summary>
    /// <response code="200">Test result; a refused certificate describes the authority that issued it.</response>
    [HttpPost("directory/test")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<DirectoryTestResultDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<DirectoryTestResultDto>>> TestDirectoryAsync([FromBody] DirectorySettingsRequest request, CancellationToken ct) =>
        Ok(ApiResponse<DirectoryTestResultDto>.Ok(await signIn.TestDirectoryAsync(request, users.Current, ct)));
}

/// <summary>Sign-in through an OpenID provider or the directory: only the interface (technical token) calls these endpoints.</summary>
[ApiController]
[Route("api/auth")]
[EnableRateLimiting("strict")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.WilcoWeb)]
[AnyAuthenticated]
public sealed class SsoController(ISignInMethodStore store, ISignInService signIn) : ControllerBase
{
    /// <summary>Buttons of the login page and domain of the directory.</summary>
    /// <response code="200">What the login page displays.</response>
    [HttpGet("options")]
    [EnableRateLimiting("standard")]
    [ProducesResponseType(typeof(ApiResponse<SignInOptionsDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<SignInOptionsDto>>> OptionsAsync(CancellationToken ct) =>
        Ok(ApiResponse<SignInOptionsDto>.Ok(await store.OptionsAsync(ct)));

    /// <summary>Address of the provider to send the browser to (state, nonce and PKCE kept here).</summary>
    /// <response code="200">Address and state.</response>
    [HttpPost("sso/start")]
    [AllowedWithoutAudit]
    [ProducesResponseType(typeof(ApiResponse<SsoStartDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<SsoStartDto>>> StartAsync([FromBody] SsoStartRequest request, CancellationToken ct) =>
        Ok(ApiResponse<SsoStartDto>.Ok(await signIn.StartAsync(request, ct)));

    /// <summary>Return from the provider: the code is exchanged here, the identity token checked, the person registered with their groups.</summary>
    /// <response code="200">Person recognised.</response>
    /// <response code="401">Sign-in refused or stale.</response>
    /// <response code="503">Provider unreachable.</response>
    [HttpPost("sso/complete")]
    [AllowedWithoutAudit]
    [ProducesResponseType(typeof(ApiResponse<ExternalSignInDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ExternalSignInDto>>> CompleteAsync([FromBody] SsoCompleteRequest request, [FromQuery] string? ip, CancellationToken ct) =>
        Ok(ApiResponse<ExternalSignInDto>.Ok(await signIn.CompleteAsync(request, LocalLoginRules.Ip(ip), ct)));

    /// <summary>Directory account: password checked by the directory itself.</summary>
    /// <response code="200">Person recognised.</response>
    /// <response code="401">Wrong username or password.</response>
    /// <response code="503">Directory unreachable.</response>
    [HttpPost("directory/login")]
    [AllowedWithoutAudit]
    [ProducesResponseType(typeof(ApiResponse<ExternalSignInDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<ApiResponse<ExternalSignInDto>>> DirectoryLoginAsync([FromBody] DirectoryLoginRequest request, CancellationToken ct) =>
        await signIn.DirectoryLoginAsync(request, ct) is { } person
            ? Ok(ApiResponse<ExternalSignInDto>.Ok(person))
            : Unauthorized(ApiResponse<ExternalSignInDto>.Fail(ApiErrorCodes.Unauthorized, Messages.Error_Login_Invalid));
}

/// <summary>
///     Permissions page: people who came through OpenID or the directory, groups linked to a role and a scope, and "Test an account".
/// </summary>
[ApiController]
[Route("api/rights")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.ManageRights)]
[Function(Capabilities.RightsManage)]
public sealed class ConnexionRightsController(IExternalPeople people, ILinkedGroupsService groups, ICurrentUserAccessor users) : ControllerBase
{
    /// <summary>People who came through OpenID or the directory, with their groups (linked or not).</summary>
    /// <response code="200">People.</response>
    [HttpGet("people")]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<ExternalPersonDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<ExternalPersonDto>>>> PeopleAsync(CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<ExternalPersonDto>>.Ok(await people.ListAsync(ct)));

    /// <summary>Linked groups, with their roles and the number of people who came.</summary>
    /// <response code="200">Linked groups.</response>
    [HttpGet("linked-groups")]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<LinkedGroupDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<LinkedGroupDto>>>> LinkedGroupsAsync(CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<LinkedGroupDto>>.Ok(await groups.ListAsync(ct)));

    /// <summary>Members of each linked Entra ID group, counted in Microsoft Graph (nested groups included), kept for a short time.</summary>
    /// <response code="200">Counts per group.</response>
    [HttpGet("linked-groups/directory-counts")]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<LinkedGroupDirectoryCountDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<LinkedGroupDirectoryCountDto>>>> DirectoryCountsAsync(CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<LinkedGroupDirectoryCountDto>>.Ok(await groups.DirectoryCountsAsync(ct)));

    /// <summary>"See members" of a linked group: name, mail, already came or not, roles obtained.</summary>
    /// <response code="200">Members.</response>
    /// <response code="404">Linked group not found.</response>
    [HttpGet("linked-groups/{groupId}/directory-members")]
    [ProducesResponseType(typeof(ApiResponse<LinkedGroupMembersDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<LinkedGroupMembersDto>), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ApiResponse<LinkedGroupMembersDto>>> DirectoryMembersAsync(string groupId, CancellationToken ct) =>
        Ok(ApiResponse<LinkedGroupMembersDto>.Ok(await groups.DirectoryMembersAsync(groupId, ct)));

    /// <summary>
    ///     "Refresh" a linked Entra ID group: members read again right away in Graph; arrivals, departures, people held back
    ///     (access request to another admin, for a group that would make them admin) and members who never came. Logged (no. 92·79).
    /// </summary>
    /// <response code="200">What changed.</response>
    /// <response code="404">Linked group not found.</response>
    /// <response code="409">Group from a source other than Entra ID, or members not read.</response>
    [HttpPost("linked-groups/{groupId}/refresh")]
    [EnableRateLimiting("strict")]
    [NotByToken(nameof(Messages.Error_ApiToken_NoAccounts))]
    [ProducesResponseType(typeof(ApiResponse<LinkedGroupRefreshDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<LinkedGroupRefreshDto>), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiResponse<LinkedGroupRefreshDto>), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<ApiResponse<LinkedGroupRefreshDto>>> RefreshAsync(string groupId, CancellationToken ct) =>
        Ok(ApiResponse<LinkedGroupRefreshDto>.Ok(await groups.RefreshAsync(groupId, users.Current, ct)));

    /// <summary>Searches for a group by its name: Entra ID (Graph), directory, groups already seen at a sign-in.</summary>
    /// <response code="200">Groups found.</response>
    [HttpGet("group-search")]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<ExternalGroupDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<ExternalGroupDto>>>> SearchAsync([FromQuery] string? q, CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<ExternalGroupDto>>.Ok(await groups.SearchAsync(q ?? "", ct)));

    /// <summary>Links a group to a role over a scope (the wilco group is created if it does not exist).</summary>
    /// <response code="200">Group linked.</response>
    [HttpPost("linked-groups")]
    [EnableRateLimiting("strict")]
    [NotByToken(nameof(Messages.Error_ApiToken_NoAccounts))]
    [ProducesResponseType(typeof(ApiResponse<LinkedGroupDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<LinkedGroupDto>>> LinkAsync([FromBody] LinkGroupRequest request, CancellationToken ct) =>
        Ok(ApiResponse<LinkedGroupDto>.Ok(await groups.LinkAsync(request, users.Current, ct)));

    /// <summary>Changes the role and scope of a linked group.</summary>
    /// <response code="200">Group edited.</response>
    [HttpPut("linked-groups/{groupId}")]
    [EnableRateLimiting("strict")]
    [NotByToken(nameof(Messages.Error_ApiToken_NoAccounts))]
    [ProducesResponseType(typeof(ApiResponse<LinkedGroupDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<LinkedGroupDto>>> UpdateAsync(string groupId, [FromBody] LinkGroupRequest request, CancellationToken ct) =>
        Ok(ApiResponse<LinkedGroupDto>.Ok(await groups.UpdateAsync(groupId, request, users.Current, ct)));

    /// <summary>"What it changes" before changing the role or scope of a linked group: the people affected, before → after.</summary>
    /// <response code="200">Preview.</response>
    [HttpPost("linked-groups/{groupId}/preview")]
    [ReadOnlyAction]
    [ProducesResponseType(typeof(ApiResponse<LinkedGroupChangeDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<LinkedGroupChangeDto>>> PreviewChangeAsync(string groupId, [FromBody] LinkGroupRequest request, CancellationToken ct) =>
        Ok(ApiResponse<LinkedGroupChangeDto>.Ok(await groups.PreviewChangeAsync(groupId, request, ct)));

    /// <summary>"What it changes" before linking a group: the people who already came with it, before → after (full effective rights).</summary>
    /// <response code="200">Preview.</response>
    [HttpPost("linked-groups/preview")]
    [ReadOnlyAction]
    [ProducesResponseType(typeof(ApiResponse<LinkedGroupChangeDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<LinkedGroupChangeDto>>> PreviewLinkAsync([FromBody] LinkGroupRequest request, CancellationToken ct) =>
        Ok(ApiResponse<LinkedGroupChangeDto>.Ok(await groups.PreviewLinkAsync(request, ct)));

    /// <summary>What an account would get when signing in (directory, Entra ID through Graph, or person who already came).</summary>
    /// <response code="200">Preview of the rights.</response>
    [HttpPost("preview-account")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<AccountPreviewDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<AccountPreviewDto>>> PreviewAsync([FromBody] AccountPreviewRequest request, CancellationToken ct) =>
        Ok(ApiResponse<AccountPreviewDto>.Ok(await groups.PreviewAsync(request, users.Current, ct)));
}
