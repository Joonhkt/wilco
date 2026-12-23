using Entities.Constants;
using Entities.Models;
using Entities.Validation;
using Entities.Resources;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Portail.Annuaire;

namespace Wilco.Api.Controllers;

/// <summary>
///     Permissions › Linked groups, client directory: a group of the separate client directory linked to a client or
///     a partner with a portal role (viewing, operation); pushed to the portal by the core.
/// </summary>
[ApiController]
[Route("api/rights/client-groups")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.ManageRights)]
[Function(Capabilities.RightsManage)]
public sealed class ClientDirectoryGroupsController(IClientDirectoryGroups groups, IClientDirectoryProvisioner directory, ICurrentUserAccessor users) : ControllerBase
{
    /// <summary>At most this many other groups read through Graph for state ⑥ (one person in two clients).</summary>
    private const int PreviewGroupsMax = 20;

    /// <summary>Linked groups of the client directory, partners that can be chosen, and whether the directory is read through Graph.</summary>
    /// <response code="200">Linked groups.</response>
    [HttpGet]
    [ProducesResponseType(typeof(ApiResponse<ClientDirectoryGroupsDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ClientDirectoryGroupsDto>>> ListAsync(CancellationToken ct) =>
        Ok(ApiResponse<ClientDirectoryGroupsDto>.Ok(await ReadAsync(groups, directory, ct)));

    /// <summary>Linked groups, partners and state of the directory: the same content for the action and for the MCP tool that replays it.</summary>
    internal static async Task<ClientDirectoryGroupsDto> ReadAsync(IClientDirectoryGroups groups, IClientDirectoryProvisioner directory, CancellationToken ct) =>
        new(await groups.ListAsync(ct), await groups.PartnersAsync(ct), directory.GroupsReadable);

    /// <summary>Searches for a group of the client directory by its name (Graph); without Graph, a pasted identifier is returned as "unknown name".</summary>
    /// <response code="200">Groups found.</response>
    [HttpGet("search")]
    [ProducesResponseType(typeof(ApiResponse<ClientDirectoryGroupSearchDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ClientDirectoryGroupSearchDto>>> SearchAsync([FromQuery] string? q, CancellationToken ct) =>
        Ok(ApiResponse<ClientDirectoryGroupSearchDto>.Ok(await FindGroupsAsync(directory, q, ct)));

    /// <summary>Search for a group by its name: the same for the action and for the MCP tool that replays it.</summary>
    internal static async Task<ClientDirectoryGroupSearchDto> FindGroupsAsync(IClientDirectoryProvisioner directory, string? q, CancellationToken ct)
    {
        var text = (q ?? "").Trim();
        if (text.Length is < 2 or > 256)
            return new ClientDirectoryGroupSearchDto(directory.GroupsReadable, []);
        var found = await directory.GroupsAsync(text, ct);
        return found is not null ? new ClientDirectoryGroupSearchDto(true, found)
            : new ClientDirectoryGroupSearchDto(false, ClientDirectoryGroupRules.IsGroupId(text) ? [new ClientDirectoryGroupDto(text.ToLowerInvariant(), null, null, [])] : []);
    }

    /// <summary>Before linking: people of the group already in another group linked to another scope (read, without number).</summary>
    /// <response code="200">Preview.</response>
    [HttpPost("preview")]
    [ReadOnlyAction]
    [ProducesResponseType(typeof(ApiResponse<ClientDirectoryPreviewDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ClientDirectoryPreviewDto>>> PreviewAsync([FromBody] ClientDirectoryLinkRequest request, CancellationToken ct) =>
        Ok(ApiResponse<ClientDirectoryPreviewDto>.Ok(await PreviewLinkAsync(groups, directory, request, ct)));

    /// <summary>Preview before linking: the same for the action and for the MCP tool that replays it (read-only).</summary>
    internal static async Task<ClientDirectoryPreviewDto> PreviewLinkAsync(IClientDirectoryGroups groups, IClientDirectoryProvisioner directory,
        ClientDirectoryLinkRequest request, CancellationToken ct)
    {
        if (await directory.MembersAsync(request.GroupId, ct) is not { } members)
            return new ClientDirectoryPreviewDto(false, []);
        var others = new List<(string, PortalScopeType, string, IReadOnlySet<string>)>();
        var partial = false;
        if (members.Count > 0)
        {
            var linked = (await groups.ListAsync(ct)).Where(l => !string.Equals(l.GroupId, request.GroupId, StringComparison.OrdinalIgnoreCase))
                .OrderBy(l => l.GroupName ?? l.GroupId, StringComparer.CurrentCultureIgnoreCase).ToList();
            // Beyond the cap, the preview says so: the person does not believe they are seeing the complete list.
            partial = linked.Count > PreviewGroupsMax;
            foreach (var link in linked.Take(PreviewGroupsMax))
            {
                var theirs = await directory.MembersAsync(link.GroupId, ct) ?? new Dictionary<string, string>();
                others.Add((link.GroupName ?? link.GroupId, link.ScopeType, link.ScopeCode, theirs.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase)));
            }
        }

        var shared = RegleGroupesClients.Partagees(members, request.ScopeType, request.ScopeCode, others).Select(p => new SharedPersonDto(p.Personne, p.Groupe));
        return new ClientDirectoryPreviewDto(true, [.. shared], partial);
    }

    /// <summary>Links a group of the client directory to a client or a partner, with a portal role.</summary>
    /// <response code="200">Group linked.</response>
    [HttpPost]
    [EnableRateLimiting("strict")]
    [NotByToken(nameof(Messages.Error_ApiToken_NoAccounts))]
    [ProducesResponseType(typeof(ApiResponse<ClientDirectoryLinkDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ClientDirectoryLinkDto>>> LinkAsync([FromBody] ClientDirectoryLinkRequest request, CancellationToken ct) =>
        Ok(ApiResponse<ClientDirectoryLinkDto>.Ok(await groups.LinkAsync(request, users.Current, ct)));

    /// <summary>Changes the portal role or the scope of a linked group.</summary>
    /// <response code="200">Group modified.</response>
    [HttpPut("{groupId}")]
    [EnableRateLimiting("strict")]
    [NotByToken(nameof(Messages.Error_ApiToken_NoAccounts))]
    [ProducesResponseType(typeof(ApiResponse<ClientDirectoryLinkDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ClientDirectoryLinkDto>>> UpdateAsync(string groupId, [FromBody] ClientDirectoryLinkRequest request, CancellationToken ct) =>
        Ok(ApiResponse<ClientDirectoryLinkDto>.Ok(await groups.UpdateAsync(groupId, request, users.Current, ct)));

    /// <summary>Stops linking a group of the client directory: its members leave the portal at the next push.</summary>
    /// <response code="200">Group removed.</response>
    [HttpDelete("{groupId}")]
    [EnableRateLimiting("strict")]
    [NotByToken(nameof(Messages.Error_ApiToken_NoAccounts))]
    [ProducesResponseType(typeof(ApiResponse<bool>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<bool>>> UnlinkAsync(string groupId, CancellationToken ct)
    {
        await groups.UnlinkAsync(groupId, users.Current, ct);
        return Ok(ApiResponse<bool>.Ok(true));
    }
}
