using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Exceptions;
using Wilco.Api.LinkedModules;
using Wilco.Api.Tunnel;

namespace Wilco.Api.Controllers;

/// <summary>Page of the modules of contract 3. Never by an API key; <see cref="ModuleService" /> judges what is asked.</summary>
[ApiController]
[Route("api")]
[EnableRateLimiting("standard")]
[Authorize(Roles = UserRoles.ManageSettings)]
[Function(Capabilities.SettingsManage)]
public sealed class LinkedModulesController(IServiceProvider services, ICurrentUserAccessor users) : ControllerBase
{
    private readonly ModuleService _Modules = services.GetRequiredService<ModuleService>();

    [NotByToken]
    [HttpGet("modules")]
    [ProducesResponseType(typeof(ApiResponse<ModulesDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ModulesDto>>> ListAsync(CancellationToken ct) => Ok(ApiResponse<ModulesDto>.Ok(await _Modules.AllAsync(ct)));

    [NotByToken]
    [HttpGet("modules/{id}")]
    [ProducesResponseType(typeof(ApiResponse<ModuleDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ModuleDto>>> GetAsync(string id, CancellationToken ct) =>
        Ok(ApiResponse<ModuleDto>.Ok(await _Modules.FindAsync(id, ct)));

    /// <summary>The same, after asking the module: ten seconds at most.</summary>
    [NotByToken]
    [HttpGet("modules/{id}/health")]
    [ProducesResponseType(typeof(ApiResponse<ModuleDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ModuleDto>>> HealthAsync(string id, CancellationToken ct) =>
        Ok(ApiResponse<ModuleDto>.Ok(await _Modules.HealthAsync(id, ct)));

    /// <summary>Token for a new module, or for the one that takes the place of another. <paramref name="core" />: address of the page.</summary>
    [NotByToken]
    [HttpPost("modules")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<ModuleInvitationDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ModuleInvitationDto>>> AddAsync([FromBody] ModuleAddRequest request, [FromQuery] string? core, CancellationToken ct)
    {
        // Before anything is created: the page writes it into a file.
        var address = CommandeEnrolement.AdresseCoeur(core) ?? CommandeEnrolement.AdresseCoeur($"https://{Request.Host}")
            ?? throw ApiException.Validation(Messages.Error_Validation_Data);
        return Ok(ApiResponse<ModuleInvitationDto>.Ok(await _Modules.InviteAsync(users.Current, request, address, ct)));
    }

    /// <summary>Accepts the whole choice of functions, with the link if there is one to accept. Signed.</summary>
    [NotByToken]
    [HttpPost("modules/{id}/accept")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<ModuleDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ModuleDto>>> AcceptAsync(string id, [FromBody] ModuleAcceptanceRequest request, CancellationToken ct) =>
        Ok(ApiResponse<ModuleDto>.Ok(await _Modules.AcceptAsync(users.Current, id, request, ct)));

    [NotByToken]
    [HttpPost("modules/{id}/refuse")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<ModuleDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ModuleDto>>> RefuseAsync(string id, [FromBody] ModuleRefuseRequest request, CancellationToken ct) =>
        Ok(ApiResponse<ModuleDto>.Ok(await _Modules.RefuseAsync(users.Current, id, request, ct)));

    /// <summary>The servers of its product that no module serves and that the person may change, to link one by hand.</summary>
    [NotByToken]
    [HttpGet("modules/{id}/servers")]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<ModuleFreeServerDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<ModuleFreeServerDto>>>> ServersAsync(string id, CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<ModuleFreeServerDto>>.Ok(await services.GetRequiredService<ProductServers>().FreeAsync(id, ct)));

    /// <summary>What to type on the server of wilco so that it reaches again by itself each server that this module serves. Nothing is started here.</summary>
    [NotByToken]
    [HttpGet("modules/{id}/ways-back")]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<ModuleWayBackDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<ModuleWayBackDto>>>> WaysBackAsync(string id, CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<ModuleWayBackDto>>.Ok(await services.GetRequiredService<ProductServers>().WaysBackAsync(id, ct)));

    /// <summary>
    ///     Removes a module, certificate revoked, or cancels one that is not linked yet. <paramref name="schedules" />, pause or delete: the planner knows no
    ///     module yet, so there is none.
    /// </summary>
    [NotByToken]
    [HttpDelete("modules/{id}")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<bool>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<bool>>> RemoveAsync(string id, [FromQuery] string? schedules, CancellationToken ct)
    {
        _ = schedules;
        return Ok(ApiResponse<bool>.Ok(await _Modules.RemoveAsync(users.Current, id, ct)));
    }

    [NotByToken]
    [HttpPost("modules/call")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<ModuleAnswerDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ModuleAnswerDto>>> CallAsync([FromBody] ModuleCallRequest request, CancellationToken ct)
    {
        var answer = await _Modules.CallAsync(users.Current, request, ct);
        answer = await services.GetRequiredService<DockerWorkOutput>().WithoutItAsync(users.Current, request, answer, ct);
        return Ok(ApiResponse<ModuleAnswerDto>.Ok(ModuleViews.Of(answer)));
    }

    [NotByToken]
    [HttpPost("modules/call/challenge")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<PasskeyChallengeDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<PasskeyChallengeDto>>> ChallengeAsync([FromBody] ModuleCallRequest request, CancellationToken ct) =>
        Ok(ApiResponse<PasskeyChallengeDto>.Ok(await _Modules.ChallengeAsync(users.Current, request, ct)));
}

/// <summary>Signature of a change named by a refusal <see cref="ApiErrorCodes.PasskeySignatureRequired" />, before the same write is sent again.</summary>
[ApiController]
[Route("api/me/passkeys/settings")]
[EnableRateLimiting("strict")]
[Authorize(Roles = UserRoles.ManageSettings)]
[AnyAuthenticated]
public sealed class SignedChangesController(IServiceProvider services, ICurrentUserAccessor users) : ControllerBase
{
    private readonly SignedChanges _Changes = services.GetRequiredService<SignedChanges>();

    [NotByToken]
    [HttpPost("challenge")]
    [ProducesResponseType(typeof(ApiResponse<PasskeyChallengeDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<PasskeyChallengeDto>>> ChallengeAsync([FromBody] PasskeySettingRequest request, CancellationToken ct) =>
        Ok(ApiResponse<PasskeyChallengeDto>.Ok(await _Changes.ChallengeAsync(users.Current, request.Change, ct)));

    [NotByToken]
    [HttpPost]
    [ProducesResponseType(typeof(ApiResponse<bool>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<bool>>> SignAsync([FromBody] PasskeyResponseRequest request, CancellationToken ct)
    {
        await _Changes.SignAsync(users.Current, request, ct);
        return Ok(ApiResponse<bool>.Ok(true));
    }
}

/// <summary>The two calls of a module that has no certificate yet, relayed by the interface under its technical token.</summary>
[ApiController]
[Route("api/modules/enrolment")]
[EnableRateLimiting("strict")]
[Authorize(Roles = UserRoles.WilcoWeb)]
[AnyAuthenticated]
public sealed class ModuleEnrolmentController(IServiceProvider services, ICurrentUserAccessor users) : ControllerBase
{
    private readonly ModuleService _Modules = services.GetRequiredService<ModuleService>();

    [HttpPost]
    [ProducesResponseType(typeof(ApiResponse<ModuleEnrolmentDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ModuleEnrolmentDto>>> SubmitAsync([FromBody] ModuleEnrolmentRequest request, CancellationToken ct) =>
        Ok(ApiResponse<ModuleEnrolmentDto>.Ok(await _Modules.RequestAsync(users.Current, request, ct)));

    [HttpPost("certificate")]
    [ProducesResponseType(typeof(ApiResponse<ModulePickUpDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ModulePickUpDto>>> CollectAsync([FromBody] ModulePickUpRequest request, CancellationToken ct) =>
        Ok(ApiResponse<ModulePickUpDto>.Ok(await _Modules.PickUpAsync(request, ct)));
}
