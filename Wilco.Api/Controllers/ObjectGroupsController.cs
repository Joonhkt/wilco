using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Services;

namespace Wilco.Api.Controllers;

/// <summary>
///     Permissions › Objects: object groups (inventory objects and other groups, given with a role or to a key), "What it
///     changes", "Where is it used?" and object search. Reserved to "Permissions and accounts". An object is neither created nor deleted here:
///     it comes from the inventory.
/// </summary>
[ApiController]
[Route("api/rights/objects")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.ManageRights)]
// Like the other writes on rights: never through an API/MCP key (reads are open).
[NotByToken(nameof(Messages.Error_ApiToken_NoAccounts), WritesOnly = true)]
[Function(Capabilities.RightsManage)]
public sealed class ObjectGroupsController(IObjectGroupService groups, ICurrentUserAccessor users) : ControllerBase
{
    /// <summary>Object groups: the datacenters' built-in groups first, then by name.</summary>
    /// <response code="200">Groups and their objects.</response>
    [HttpGet("groups")]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<ObjectGroupDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<ObjectGroupDto>>>> GetGroupsAsync(CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<ObjectGroupDto>>.Ok(await groups.GetAllAsync(ct)));

    /// <summary>An object group, with its objects that the inventory no longer knows marked "not found".</summary>
    /// <response code="200">The group.</response>
    /// <response code="404">Unknown group.</response>
    [HttpGet("groups/{id}")]
    [ProducesResponseType(typeof(ApiResponse<ObjectGroupDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ObjectGroupDto>>> GetGroupAsync(string id, CancellationToken ct) =>
        Ok(ApiResponse<ObjectGroupDto>.Ok(await groups.GetAsync(id, ct)));

    /// <summary>Creates an object group (n° 92·81).</summary>
    /// <response code="200">Group created.</response>
    /// <response code="400">Invalid name, object, group or datacenter.</response>
    /// <response code="409">Name already taken.</response>
    [HttpPost("groups")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<ObjectGroupDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ObjectGroupDto>>> CreateAsync([FromBody] ObjectGroupUpsertRequest request, CancellationToken ct) =>
        Ok(ApiResponse<ObjectGroupDto>.Ok(await groups.CreateAsync(request, users.Current, ct)));

    /// <summary>Changes an object group (n° 92·82): the rights of all those who hold it, directly or through a parent group, change right away.</summary>
    /// <response code="200">Group changed.</response>
    /// <response code="409">Loop (the path is named), built-in group, or name already taken.</response>
    [HttpPut("groups/{id}")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<ObjectGroupDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ObjectGroupDto>>> UpdateAsync(string id, [FromBody] ObjectGroupUpsertRequest request, CancellationToken ct) =>
        Ok(ApiResponse<ObjectGroupDto>.Ok(await groups.UpdateAsync(id, request, users.Current, ct)));

    /// <summary>"What it changes" before saving: objects added and removed, and who holds this group (parents included). Read, without number.</summary>
    /// <response code="200">Preview.</response>
    [HttpPost("groups/changes")]
    [ReadOnlyAction]
    [ProducesResponseType(typeof(ApiResponse<ObjectGroupChangeDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ObjectGroupChangeDto>>> PreviewChangeAsync([FromQuery] string? id, [FromBody] ObjectGroupUpsertRequest request,
        CancellationToken ct) =>
        Ok(ApiResponse<ObjectGroupChangeDto>.Ok(await groups.PreviewChangeAsync(id, request, ct)));

    /// <summary>Before deleting: named refusal (given to someone, built-in), or the groups it will be removed from and who loses what through them.</summary>
    /// <response code="200">Deletion preview.</response>
    [HttpGet("groups/{id}/delete-preview")]
    [ProducesResponseType(typeof(ApiResponse<ObjectGroupDeletePreviewDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ObjectGroupDeletePreviewDto>>> PreviewDeleteAsync(string id, CancellationToken ct) =>
        Ok(ApiResponse<ObjectGroupDeletePreviewDto>.Ok(await groups.PreviewDeleteAsync(id, ct)));

    /// <summary>
    ///     Deletes an object group (n° 92·83) and removes it from the groups that contain it, in the same transaction (one 92·82 per parent, under
    ///     the same number). Refused if it is given to a person, a group of people or a key, which are named.
    /// </summary>
    /// <response code="200">Group deleted; the parents it was removed from.</response>
    /// <response code="409">Given to someone, or built-in group.</response>
    [HttpDelete("groups/{id}")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<ObjectGroupDeletePreviewDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ObjectGroupDeletePreviewDto>>> DeleteAsync(string id, CancellationToken ct) =>
        Ok(ApiResponse<ObjectGroupDeletePreviewDto>.Ok(await groups.DeleteAsync(id, users.Current, ct)));

    /// <summary>"Where is it used?": groups that contain the object (or the group), with their chain, and people, groups and keys that reach it.</summary>
    /// <response code="200">Uses (empty: nowhere).</response>
    [HttpGet("usage")]
    [ProducesResponseType(typeof(ApiResponse<ObjectUsageDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ObjectUsageDto>>> UsageAsync([FromQuery] ObjectMemberType type, [FromQuery] string id, CancellationToken ct) =>
        Ok(ApiResponse<ObjectUsageDto>.Ok(await groups.UsageAsync(type, id, ct)));

    /// <summary>"Given to" of all groups in one reading: those who hold each group itself.</summary>
    /// <response code="200">By group identifier, those who hold it (empty list: no one).</response>
    [HttpGet("given")]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyDictionary<string, IReadOnlyList<ObjectHolderDto>>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyDictionary<string, IReadOnlyList<ObjectHolderDto>>>>> GivenAsync(CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyDictionary<string, IReadOnlyList<ObjectHolderDto>>>.Ok(await groups.GivenAsync(ct)));

    /// <summary>
    ///     Inventory objects by name (<paramref name="q" />) and kind (<paramref name="type" />), of one datacenter or all; ISOs and networks:
    ///     only when that kind is requested.
    /// </summary>
    /// <response code="200">Objects found (at most the "Objects shown by the search" setting). <c>fresh</c>: reads the inventory again instead of memory (Refresh button).</response>
    [HttpGet("search")]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<ObjectSearchResultDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<ObjectSearchResultDto>>>> SearchAsync([FromQuery] string? q, [FromQuery] ObjectMemberType? type,
        [FromQuery] string? datacenterId, [FromQuery] bool fresh, CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<ObjectSearchResultDto>>.Ok(await groups.SearchAsync(q, type, datacenterId, fresh, ct)));
}
