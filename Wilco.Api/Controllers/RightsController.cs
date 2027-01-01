using Entities.Constants;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Services;
using Wilco.Api.Services.Connexion;

namespace Wilco.Api.Controllers;

/// <summary>Permissions page: local accounts, groups, roles, assignments (role × scope), and what each person sees.</summary>
[ApiController]
[Route("api/rights")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.ManageRights)]
// "Close everything": no write of accounts, roles, groups and assignments by an API token (reads are open).
[NotByToken(nameof(Messages.Error_ApiToken_NoAccounts), WritesOnly = true)]
[Function(Capabilities.RightsManage)]
public sealed class RightsController(IRightsService rights, IAccessResolver access, IDatacenterRepository datacenters, IClientRegistry clients,
    ICurrentUserAccessor users, IAccessExplainService explain, INotificationChoices notificationChoices,
    IProxmoxIdentityTrigger? identities = null) : ControllerBase
{
    /// <summary>
    ///     Creates a local account with a generated temporary password, returned in this response only (never read back afterwards): the
    ///     person will have to change it at their first sign-in.
    /// </summary>
    /// <response code="200">Account created and its temporary password.</response>
    /// <response code="409">Login already in use, or reserved to an account from the server configuration.</response>
    [HttpPost("users")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<TemporaryPasswordDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<TemporaryPasswordDto>>> CreateUserAsync([FromBody] UserUpsertRequest request, CancellationToken ct) =>
        Ok(ApiResponse<TemporaryPasswordDto>.Ok(await rights.CreateUserAsync(request, users.Current, ct)));

    /// <summary>Changes an account (login, name, e-mail, active).</summary>
    /// <response code="200">Account changed.</response>
    [HttpPut("users/{id}")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<UserDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<UserDto>>> UpdateUserAsync(string id, [FromBody] UserUpsertRequest request, CancellationToken ct) =>
        Ok(ApiResponse<UserDto>.Ok(await rights.UpdateUserAsync(id, request, users.Current, ct)));

    /// <summary>
    ///     Resets the password: new temporary password, returned in this response only; the person no longer has any
    ///     right until they have changed it.
    /// </summary>
    /// <response code="200">Account and its temporary password.</response>
    /// <response code="409">Your own account: change your password from "My account".</response>
    [HttpPost("users/{id}/password-reset")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<TemporaryPasswordDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<TemporaryPasswordDto>>> ResetPasswordAsync(string id, CancellationToken ct) =>
        Ok(ApiResponse<TemporaryPasswordDto>.Ok(await rights.ResetPasswordAsync(id, users.Current, ct)));

    /// <summary>Deletes an account and its assignments.</summary>
    /// <response code="200">Account deleted.</response>
    [HttpDelete("users/{id}")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<bool>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<bool>>> DeleteUserAsync(string id, CancellationToken ct)
    {
        await rights.DeleteUserAsync(id, users.Current, ct);
        return Ok(ApiResponse<bool>.Ok(true));
    }

    /// <summary>Groups.</summary>
    /// <response code="200">Groups and their members.</response>
    [HttpGet("groups")]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<GroupDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<GroupDto>>>> GetGroupsAsync(CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<GroupDto>>.Ok(await rights.GetGroupsAsync(ct)));

    /// <summary>Creates a group.</summary>
    /// <response code="200">Group created.</response>
    [HttpPost("groups")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<GroupDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<GroupDto>>> CreateGroupAsync([FromBody] GroupUpsertRequest request, CancellationToken ct) =>
        Ok(ApiResponse<GroupDto>.Ok(await rights.CreateGroupAsync(request, users.Current, ct)));

    /// <summary>Changes a group (name, description, linked Entra group).</summary>
    /// <response code="200">Group changed.</response>
    [HttpPut("groups/{id}")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<GroupDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<GroupDto>>> UpdateGroupAsync(string id, [FromBody] GroupUpsertRequest request, CancellationToken ct) =>
        Ok(ApiResponse<GroupDto>.Ok(await rights.UpdateGroupAsync(id, request, users.Current, ct)));

    /// <summary>Replaces the members of a group.</summary>
    /// <response code="200">Group and its members.</response>
    [HttpPut("groups/{id}/members")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<GroupDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<GroupDto>>> SetMembersAsync(string id, [FromBody] GroupMembersRequest request, CancellationToken ct) =>
        Ok(ApiResponse<GroupDto>.Ok(await rights.SetMembersAsync(id, request, users.Current, ct)));

    /// <summary>Deletes a group and its assignments (the accounts stay).</summary>
    /// <response code="200">Group deleted.</response>
    [HttpDelete("groups/{id}")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<bool>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<bool>>> DeleteGroupAsync(string id, CancellationToken ct)
    {
        await rights.DeleteGroupAsync(id, users.Current, ct);
        return Ok(ApiResponse<bool>.Ok(true));
    }

    /// <summary>Function catalog: label, description, group, scopes that make sense, implied functions, derived role.</summary>
    /// <response code="200">Functions, in catalog order.</response>
    [HttpGet("functions")]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<FunctionDto>>), StatusCodes.Status200OK)]
    public ActionResult<ApiResponse<IReadOnlyList<FunctionDto>>> GetFunctions() =>
        Ok(ApiResponse<IReadOnlyList<FunctionDto>>.Ok(FunctionCatalog.All));

    /// <summary>Built-in then custom roles, with their functions and number of assignments.</summary>
    /// <response code="200">Roles.</response>
    [HttpGet("roles")]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<RoleDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<RoleDto>>>> GetRolesAsync(CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<RoleDto>>.Ok(await rights.GetRolesAsync(ct)));

    /// <summary>Creates a custom role (unique name, at least one function).</summary>
    /// <response code="200">Role created.</response>
    /// <response code="400">Invalid name, no function, or unknown function.</response>
    /// <response code="409">Name already taken.</response>
    [HttpPost("roles")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<RoleDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<RoleDto>>> CreateRoleAsync([FromBody] RoleUpsertRequest request, CancellationToken ct) =>
        Ok(ApiResponse<RoleDto>.Ok(await rights.CreateRoleAsync(request, users.Current, ct)));

    /// <summary>
    ///     Changes a role: functions and description (and name, for a custom role). Infra admin is locked; a change that would
    ///     remove your own right to manage rights is refused. Audited with the functions before → after.
    /// </summary>
    /// <response code="200">Role changed.</response>
    /// <response code="409">Infra admin, or your own administration right.</response>
    [HttpPut("roles/{id}")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<RoleDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<RoleDto>>> UpdateRoleAsync(string id, [FromBody] RoleUpsertRequest request, CancellationToken ct) =>
        Ok(ApiResponse<RoleDto>.Ok(await rights.UpdateRoleAsync(id, request, users.Current, ct)));

    /// <summary>
    ///     Default notifications of a profile: for each family, bell and mail; a person without choices of their own takes those of their
    ///     profiles (several: the most open), otherwise those of wilco (bell yes, mail no).
    /// </summary>
    /// <response code="200">Profile defaults.</response>
    /// <response code="404">Unknown profile.</response>
    [HttpGet("roles/{id}/notifications")]
    [ProducesResponseType(typeof(ApiResponse<NotificationChoicesDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<NotificationChoicesDto>>> GetRoleNotificationsAsync(string id, CancellationToken ct) =>
        Ok(ApiResponse<NotificationChoicesDto>.Ok(await notificationChoices.GetProfileAsync(id, ct)));

    /// <summary>Saves default notifications of a profile (bell, mail, Teams, webhook; the last two only go to a person who has set their destination), audited.</summary>
    /// <response code="200">Profile defaults up to date.</response>
    /// <response code="400">Channel or family refused.</response>
    /// <response code="404">Unknown profile.</response>
    [HttpPut("roles/{id}/notifications")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<NotificationChoicesDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<NotificationChoicesDto>>> SetRoleNotificationsAsync(string id, [FromBody] NotificationChoicesRequest request,
        CancellationToken ct) =>
        Ok(ApiResponse<NotificationChoicesDto>.Ok(await notificationChoices.SetProfileAsync(id, request?.Choices ?? [], users.Current, ct)));

    /// <summary>Restores the original functions and description of a built-in role.</summary>
    /// <response code="200">Role restored.</response>
    [HttpPost("roles/{id}/reset")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<RoleDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<RoleDto>>> ResetRoleAsync(string id, CancellationToken ct) =>
        Ok(ApiResponse<RoleDto>.Ok(await rights.ResetRoleAsync(id, users.Current, ct)));

    /// <summary>Deletes a custom role; refused as long as it is given (the message lists the assignments to remove).</summary>
    /// <response code="200">Role deleted.</response>
    /// <response code="409">Built-in role, or still given.</response>
    [HttpDelete("roles/{id}")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<bool>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<bool>>> DeleteRoleAsync(string id, CancellationToken ct)
    {
        await rights.DeleteRoleAsync(id, users.Current, ct);
        return Ok(ApiResponse<bool>.Ok(true));
    }

    /// <summary>Datacenters, to choose a scope (without reading Proxmox).</summary>
    /// <response code="200">Datacenters (identifier, name, protection).</response>
    [HttpGet("datacenters")]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<DatacenterRef>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<DatacenterRef>>>> GetDatacentersAsync(CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<DatacenterRef>>.Ok([.. (await datacenters.GetAllAsync(ct)).Select(d => d.ToRef())]));

    /// <summary>
    ///     Registry clients, for an "A client" scope (empty list: the registry is not filled in yet, the page then offers
    ///     free entry of the code). Readable with rights management alone.
    /// </summary>
    /// <response code="200">Clients (code, company name, datacenter, active).</response>
    [HttpGet("clients")]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<ClientChoiceDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<ClientChoiceDto>>>> GetClientsAsync(CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<ClientChoiceDto>>.Ok(await clients.GetChoicesAsync(ct)));

    /// <summary>Pools (the datacenter's GET /pools, and those of the inventory) and VMs of a datacenter, for a "pool" or "VM" scope.</summary>
    /// <response code="200">Pools, their VMs, and the datacenter's VMs (Error if Proxmox did not respond).</response>
    /// <response code="404">Unknown datacenter.</response>
    [HttpGet("datacenters/{datacenterId}/scopes")]
    [ProducesResponseType(typeof(ApiResponse<ScopeOptionsDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ScopeOptionsDto>>> GetScopeOptionsAsync(string datacenterId, CancellationToken ct) =>
        Ok(ApiResponse<ScopeOptionsDto>.Ok(await rights.GetScopeOptionsAsync(datacenterId, ct)));

    /// <summary>All assignments.</summary>
    /// <response code="200">Assignments.</response>
    [HttpGet("assignments")]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<AssignmentDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<AssignmentDto>>>> GetAssignmentsAsync(CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<AssignmentDto>>.Ok(await rights.GetAssignmentsAsync(ct)));

    /// <summary>Gives a role (Profile: its identifier) to a person or a group, on a scope (all, datacenter, pool, VM, client, lab).</summary>
    /// <response code="200">Assignment created.</response>
    /// <response code="400">Unknown role, or role that grants nothing on this scope.</response>
    [HttpPost("assignments")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<AssignmentDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<AssignmentDto>>> GrantAsync([FromBody] AssignmentRequest request, CancellationToken ct) =>
        Ok(ApiResponse<AssignmentDto>.Ok(await rights.GrantAsync(request, users.Current, ct)));

    /// <summary>
    ///     Removes an assignment. An admin role ("Permissions and accounts" on all) is not removed at once: a request goes to the other
    ///     admins (Pending, with the request), and only another admin confirms it.
    /// </summary>
    /// <response code="200">Assignment removed, or removal request pending.</response>
    /// <response code="409">Your own administration right: another admin must remove it.</response>
    [HttpDelete("assignments/{id:long}")]
    [AllowedWithoutAudit]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<RevokeResultDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<RevokeResultDto>>> RevokeAsync(long id, CancellationToken ct) =>
        Ok(ApiResponse<RevokeResultDto>.Ok(await rights.RevokeAsync(id, users.Current, ct)));

    /// <summary>Pending requests to remove an admin role (Mine: requested by the caller, who cannot handle it).</summary>
    /// <response code="200">Pending requests.</response>
    [HttpGet("admin-revocations")]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<AdminRevocationDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<AdminRevocationDto>>>> GetAdminRevocationsAsync(CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<AdminRevocationDto>>.Ok(await rights.GetAdminRevocationsAsync(users.Current, ct)));

    /// <summary>Confirms an admin removal request: the role is removed. Never by the person who requested it.</summary>
    /// <response code="200">Request confirmed, role removed.</response>
    /// <response code="409">Requested by you, already handled, or expired.</response>
    [HttpPost("admin-revocations/{id}/confirm")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<AdminRevocationDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<AdminRevocationDto>>> ConfirmAdminRevocationAsync(string id, [FromBody] ArmRequest? code, CancellationToken ct) =>
        Ok(ApiResponse<AdminRevocationDto>.Ok(Accepted(await rights.DecideAdminRevocationAsync(id, true, users.Current, code, ct))));

    /// <summary>
    ///     4-digit code to type back to accept an access request (giving admin; single use, short lifetime, limited attempts: the
    ///     arming code settings). <c>Required = false</c> if the code is disabled in Settings.
    /// </summary>
    /// <response code="200">The code to type back.</response>
    /// <response code="409">Request handled, expired, or made by you.</response>
    [HttpPost("admin-revocations/{id}/code")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<ArmingChallengeDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ArmingChallengeDto>>> AccessRequestCodeAsync(string id, CancellationToken ct) =>
        Ok(ApiResponse<ArmingChallengeDto>.Ok(await rights.AccessRequestCodeAsync(id, users.Current, ct)));

    /// <summary>Access request accepted: the person's Proxmox and PBS identities follow right away.</summary>
    private AdminRevocationDto Accepted(AdminRevocationDto request)
    {
        if (request is { Gesture: AdminGesture.GroupArrival, Status: AdminRevocationStatus.Confirmed })
            identities?.Trigger(users.Current.Email);
        return request;
    }

    /// <summary>Rejects an admin removal request: the role stays.</summary>
    /// <response code="200">Request rejected.</response>
    /// <response code="409">Requested by you, already handled, or expired.</response>
    [HttpPost("admin-revocations/{id}/refuse")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<AdminRevocationDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<AdminRevocationDto>>> RefuseAdminRevocationAsync(string id, CancellationToken ct) =>
        Ok(ApiResponse<AdminRevocationDto>.Ok(await rights.DecideAdminRevocationAsync(id, false, users.Current, null, ct)));

    /// <summary>Cancels one's own pending request: nothing changes, it is logged. Only by the person who made it.</summary>
    /// <response code="200">Request cancelled.</response>
    /// <response code="409">Requested by another admin, already handled, or expired.</response>
    [HttpPost("admin-revocations/{id}/cancel")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<AdminRevocationDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<AdminRevocationDto>>> CancelAdminRevocationAsync(string id, CancellationToken ct) =>
        Ok(ApiResponse<AdminRevocationDto>.Ok(await rights.CancelAdminRevocationAsync(id, users.Current, ct)));

    /// <summary>Request behind a link received by mail (the token in the body, never in the address): only for the admin it was sent to.</summary>
    /// <response code="200">The request.</response>
    /// <response code="404">Unknown link, or meant for another admin.</response>
    [HttpPost("admin-revocations/link")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<AdminRevocationDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<AdminRevocationDto>>> GetAdminRevocationLinkAsync([FromBody] AdminRevocationLinkRequest request, CancellationToken ct) =>
        Ok(ApiResponse<AdminRevocationDto>.Ok(await rights.GetAdminRevocationLinkAsync(request.Token, users.Current, ct)));

    /// <summary>Confirms through the link received by mail (single use).</summary>
    /// <response code="200">Request confirmed, role removed.</response>
    /// <response code="409">Link already used, another admin's, request handled or expired, or requested by you.</response>
    [HttpPost("admin-revocations/link/confirm")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<AdminRevocationDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<AdminRevocationDto>>> ConfirmAdminRevocationLinkAsync([FromBody] AdminRevocationLinkRequest request,
        CancellationToken ct) =>
        Ok(ApiResponse<AdminRevocationDto>.Ok(Accepted(await rights.DecideAdminRevocationLinkAsync(request.Token, true, users.Current, new ArmRequest { ChallengeId = request.ChallengeId, Code = request.Code }, ct))));

    /// <summary>Rejects through the link received by mail (single use).</summary>
    /// <response code="200">Request rejected.</response>
    /// <response code="409">Link already used, another admin's, request handled or expired, or requested by you.</response>
    [HttpPost("admin-revocations/link/refuse")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<AdminRevocationDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<AdminRevocationDto>>> RefuseAdminRevocationLinkAsync([FromBody] AdminRevocationLinkRequest request,
        CancellationToken ct) =>
        Ok(ApiResponse<AdminRevocationDto>.Ok(await rights.DecideAdminRevocationLinkAsync(request.Token, false, users.Current, null, ct)));

    /// <summary>
    ///     What a person (local account: "user:&lt;id&gt;") or a group ("group:&lt;id&gt;") sees; for an account with a temporary
    ///     password, the rights that will apply after the change (MustChangePassword signals it).
    /// </summary>
    /// <response code="200">Effective rights.</response>
    [HttpGet("access/{principal}")]
    [ProducesResponseType(typeof(ApiResponse<EffectiveAccessDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<EffectiveAccessDto>>> GetAccessAsync(string principal, CancellationToken ct) =>
        Ok(ApiResponse<EffectiveAccessDto>.Ok(await access.PreviewAsync(principal, ct)));

    /// <summary>
    ///     "What … is entitled to": for a person ("user:&lt;id&gt;") or a group ("group:&lt;id&gt;"), per datacenter, what they see and
    ///     do, in French, with the reason (role, object group and its chain, group of people) and what stays closed.
    /// </summary>
    /// <response code="200">Explanation of the rights.</response>
    [HttpGet("explain/{principal}")]
    [ProducesResponseType(typeof(ApiResponse<AccessExplanationDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<AccessExplanationDto>>> ExplainAsync(string principal, CancellationToken ct) =>
        Ok(ApiResponse<AccessExplanationDto>.Ok(await explain.ExplainAsync(principal, ct)));

    /// <summary>
    ///     "Give rights" assistant: from a chosen VM pool, its storages, networks and ISOs. Same name as the pool: ticked; used by its VMs:
    ///     suggested unticked. Reads the configuration of the pool's VMs (read-only, at most the number set by the "VMs read by the rights assistant"
    ///     setting).
    /// </summary>
    /// <response code="200">Suggested objects.</response>
    /// <response code="404">Unknown datacenter.</response>
    [HttpGet("datacenters/{datacenterId}/pools/{pool}/suggestions")]
    [ProducesResponseType(typeof(ApiResponse<SuggestionsDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<SuggestionsDto>>> SuggestAsync(string datacenterId, string pool, CancellationToken ct) =>
        Ok(ApiResponse<SuggestionsDto>.Ok(await explain.SuggestAsync(datacenterId, pool, ct)));
}

/// <summary>
///     List of the accounts of the Permissions page, read-only: for whoever manages rights, and for whoever may only "view as" (they pick
///     the person there, without being able to change anything). Outside <see cref="RightsController" />, where everything requires "Manage rights".
/// </summary>
[ApiController]
[Route("api/rights")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.ReadAccounts)]
[Function(Capabilities.ViewAs)]
public sealed class AccountsReadController(IRightsService rights) : ControllerBase
{
    /// <summary>Local accounts.</summary>
    /// <response code="200">Accounts (without password).</response>
    [HttpGet("users")]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<UserDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<UserDto>>>> GetUsersAsync(CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<UserDto>>.Ok(await rights.GetUsersAsync(ct)));
}

/// <summary>Rights of the caller (menus, spaces, buttons of the interface).</summary>
[ApiController]
[Route("api/me")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize]
[AnyAuthenticated]
public sealed class MeController(IAccessContext access, IEnumerable<IVerificationCodeSender> senders, IAccessExplainService explain, IAccessResolver resolver,
    ISignOutStore signOuts) : ControllerBase
{
    /// <summary>
    ///     Spaces, roles and capabilities of the caller (or of the person viewed, in "view as"). Address to verify: only if a code
    ///     can be sent (fresh install without mail: no banner that could never be dismissed).
    /// </summary>
    /// <response code="200">Effective rights.</response>
    [HttpGet("access")]
    [ProducesResponseType(typeof(ApiResponse<EffectiveAccessDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<EffectiveAccessDto>>> GetAccessAsync(CancellationToken ct)
    {
        var current = access.Required();
        if (current.MailToVerify && !await AnyReadyAsync(ct))
            current = current with { MailToVerify = false };
        // Read outside the rights cache: a sign-out counts right away.
        current = current with { LoggedOutAt = await signOuts.LastAsync(current.PrincipalId, ct) };
        return Ok(ApiResponse<EffectiveAccessDto>.Ok(current));
    }

    /// <summary>"What I'm entitled to": my rights per datacenter, in French, with the reason (only mine, without rights management).</summary>
    /// <response code="200">Explanation of my rights.</response>
    [HttpGet("explain")]
    [ProducesResponseType(typeof(ApiResponse<AccessExplanationDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<AccessExplanationDto>>> ExplainAsync(CancellationToken ct)
    {
        // Under "View as", this is another person's explanation: it requires rights management, like /api/rights/explain.
        if (HttpContext.Items.ContainsKey(WilcoClaimsTransformation.ViewAsItem)
            && (HttpContext.Items[WilcoClaimsTransformation.AccessInputsItem] is not AccessInputs inputs
                || !AccessRules.Allows((await resolver.ResolveAsync(inputs, ct)).Grants, Capabilities.RightsManage, ScopeType.All, null)))
            throw Exceptions.ApiException.Forbidden(string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.Roles_Error_FunctionMissing,
                FunctionCatalog.Find(Capabilities.RightsManage)?.Label ?? Capabilities.RightsManage));
        return Ok(ApiResponse<AccessExplanationDto>.Ok(await explain.ExplainAsync(access.Required().PrincipalId, ct)));
    }

    private async Task<bool> AnyReadyAsync(CancellationToken ct)
    {
        foreach (var sender in senders)
        {
            if (await sender.ReadyAsync(ct))
                return true;
        }

        return false;
    }
}

/// <summary>Sign-in of local accounts: only the interface (technical token) can check a password.</summary>
[ApiController]
[Route("api/auth/local")]
[EnableRateLimiting("strict")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.WilcoWeb)]
[AnyAuthenticated]
public sealed class LocalAuthController(IRightsService rights, IAuditService audit, LocalLoginNotifier logins, IBreakGlassService breakGlass,
    ISignOutStore signOuts) : ControllerBase
{
    /// <summary>
    ///     Sign-in attempt seen by the login page (successful, refused, blocked by the anti-bruteforce), with the person's IP:
    ///     logged in the journal ("Connection" action, code 9159), including for the break-glass accounts of the configuration. Sign-in with a
    ///     break-glass account: noted as such, and the admins are warned.
    /// </summary>
    /// <response code="200">Logged.</response>
    [HttpPost("events")]
    [AllowedWithoutAudit]
    [ProducesResponseType(typeof(ApiResponse<bool>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<bool>>> RecordAsync([FromBody] LocalLoginEvent login, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(login);
        var name = (login.Login ?? "").Trim() is { Length: > 0 } given ? given[..Math.Min(given.Length, 128)] : "(vide)";
        var ip = LocalLoginRules.Ip(login.Ip);
        var who = new AppUser("local:" + name.ToLowerInvariant(), name, [], ip, HttpContext.TraceIdentifier);
        var rescue = login.Outcome == LocalLoginOutcome.Succeeded && await breakGlass.SignedInAsync(name, ip, ct);
        await audit.LogAsync(who, AuditActions.LocalLogin, AuditEntityTypes.User, name, new AuditContext
        {
            EntityName = name, Success = login.Outcome == LocalLoginOutcome.Succeeded,
            Detail = LocalLoginRules.Detail(login.Outcome, ip)
                     + (rescue ? AuditDetail.Of(nameof(Messages.Words_Semicolon)) + AuditDetail.Of(nameof(Messages.AuditText_Login_BreakGlass)) : null)
        });
        await logins.RecordAsync(name, ip, login.Outcome);
        return Ok(ApiResponse<bool>.Ok(true));
    }

    /// <summary>Sign-out seen by the interface: kept, so that it still closes the sessions opened before once the interface has restarted.</summary>
    /// <response code="200">Kept.</response>
    /// <response code="400">Person missing.</response>
    [HttpPost("sign-out")]
    [AllowedWithoutAudit]
    [ProducesResponseType(typeof(ApiResponse<bool>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<ApiResponse<bool>>> SignOutAsync([FromBody] SignOutEvent signOut, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(signOut);
        if (string.IsNullOrWhiteSpace(signOut.Subject) || signOut.Subject.Length > 256)
            return BadRequest(ApiResponse<bool>.Fail(ApiErrorCodes.ValidationError, Messages.Error_Login_Invalid));
        await signOuts.RecordAsync(signOut.Subject, signOut.AtMilliseconds, ct);
        return Ok(ApiResponse<bool>.Ok(true));
    }

    /// <summary>Checks the username and password of an active local account.</summary>
    /// <response code="200">Account recognised.</response>
    /// <response code="401">Wrong username or password, or account disabled.</response>
    [HttpPost("verify")]
    [AllowedWithoutAudit]
    [ProducesResponseType(typeof(ApiResponse<LocalLoginResult>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<ApiResponse<LocalLoginResult>>> VerifyAsync([FromBody] LocalLoginRequest request, CancellationToken ct) =>
        await rights.VerifyLocalLoginAsync(request, ct) is { } result
            ? Ok(ApiResponse<LocalLoginResult>.Ok(result))
            : Unauthorized(ApiResponse<LocalLoginResult>.Fail(ApiErrorCodes.Unauthorized, Messages.Error_Login_Invalid));
}

/// <summary>
///     "View as": start and end logged in the audit (who looks at whom). Meanwhile, the interface sends the
///     X-Wilco-View-As header and the API only answers read-only, with the rights of the person viewed.
/// </summary>
[ApiController]
[Route("api/rights/view-as")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.ViewAs)]
[Function(Capabilities.ViewAs)]
public sealed class ViewAsController(IAccessResolver access, IAccessContext accessContext, IAuditService audit, ICurrentUserAccessor users,
    ViewAsAuditThrottle viewAsAudit) : ControllerBase
{
    /// <summary>Starts viewing the application as a person ("user:&lt;id&gt;") or a group ("group:&lt;id&gt;"): their rights.</summary>
    /// <response code="200">Rights of the person viewed.</response>
    [HttpPost("{principal}")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<EffectiveAccessDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<EffectiveAccessDto>>> StartAsync(string principal, CancellationToken ct)
    {
        var seen = AccessRules.ViewedBy(await access.PreviewAsync(principal, ct), accessContext.Current?.Grants ?? []);
        // Start logged here: the reads that follow (header) do not log it again within the window.
        viewAsAudit.Admit(users.Current.Id, principal);
        await audit.LogAsync(users.Current, AuditActions.ViewAsStart, EntityType(principal), principal,
            new AuditContext { EntityName = seen.DisplayName, Detail = AuditDetail.Of(nameof(Messages.AuditText_ViewAsStart), seen.DisplayName) });
        return Ok(ApiResponse<EffectiveAccessDto>.Ok(seen));
    }

    /// <summary>Leaves "view as".</summary>
    /// <response code="200">End logged.</response>
    [HttpDelete("{principal}")]
    [AllowedWithoutAudit]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<bool>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<bool>>> StopAsync(string principal, CancellationToken ct)
    {
        var seen = await access.PreviewAsync(principal, ct);
        await audit.LogAsync(users.Current, AuditActions.ViewAsStop, EntityType(principal), principal,
            new AuditContext { EntityName = seen.DisplayName, Detail = AuditDetail.Of(nameof(Messages.AuditText_ViewAsStop), seen.DisplayName) });
        return Ok(ApiResponse<bool>.Ok(true));
    }

    internal static string EntityType(string principal) =>
        principal.StartsWith(RightsService.GroupPrincipalPrefix, StringComparison.Ordinal) ? AuditEntityTypes.Group : AuditEntityTypes.User;
}
