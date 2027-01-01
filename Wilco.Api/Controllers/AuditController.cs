using System.Globalization;
using Entities.Constants;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Entities.Validation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;

namespace Wilco.Api.Controllers;

/// <summary>Journal d'audit.</summary>
[ApiController]
[Route("api/audit")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.ReadAudit)]
[Function(Capabilities.AuditRead)]
public sealed class AuditController(IAuditRepository repository, ISettingsService settings, TimeProvider time, IAuditService audit, ICurrentUserAccessor users,
    IRoleCatalog roles, IAccessContext access)
    : ControllerBase
{
    /// <summary>
    ///     Page of the log, most recent first. Next page: pass NextCursor back in before. Filters: search (a text that
    ///     starts with "UPID:" searches for the Proxmox task), period, module, action, type, datacenter (or PBS server), correlationId
    ///     (exact: the whole chain of an action) and user (email or identifier, contains). Module, action, type and datacenter accept
    ///     several values, as repeated parameters (modules=Snapshots&amp;modules=Sécurité, actions=…, entityTypes=…, datacenterIds=…): an
    ///     entry passes if it carries one of them; the old single-value parameters (module, action, entityType, datacenterId) are still
    ///     accepted and are added to them. Size of a page:
    ///     pageSize, brought back to the setting "Audit log: entries per page (maximum)" (500 by default). The first page (without before)
    ///     also carries the count of the filtered entries (Total), capped at the setting "Audit log: entries counted at most"
    ///     (TotalCapped beyond that).
    /// </summary>
    /// <response code="200">Page.</response>
    /// <response code="400">Invalid filter (reversed period, text too long, more than 200 values in a filter).</response>
    [HttpGet]
    [ProducesResponseType(typeof(ApiResponse<AuditPage>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<AuditPage>>> GetAsync([FromQuery] AuditQuery query, CancellationToken ct)
    {
        Validate(query);
        query = await WithRoleNamesAsync(query, ct) with { AllowedDatacenters = Allowed() };
        var pageSize = Math.Clamp(query.PageSize, 1, (int)settings.GetInteger(AuditSettings.PageMaxEntries));
        var page = await repository.QueryAsync(query with { PageSize = pageSize }, ct);
        if (query.Before is not null)
            return Ok(ApiResponse<AuditPage>.Ok(page));

        // First page: the count of the filtered entries, capped ("100 / 10 000+").
        var limit = (int)settings.GetInteger(AuditSettings.CountMaxEntries);
        var count = await repository.CountAsync(query, limit, ct);
        return Ok(ApiResponse<AuditPage>.Ok(page with { Total = Math.Min(count, limit), TotalCapped = count > limit }));
    }

    /// <summary>
    ///     Datacenters and PBS servers present in the log (identifier and name from the most recent entry, nothing else): the choices of the
    ///     Datacenter filter, readable with audit reading alone, without any right on the infrastructure.
    /// </summary>
    /// <response code="200">Datacenters and PBS servers, by name.</response>
    [HttpGet("datacenters")]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<AuditDatacenterDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<AuditDatacenterDto>>>> GetDatacentersAsync(CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<AuditDatacenterDto>>.Ok(await repository.GetDatacentersAsync(ct, Allowed())));

    /// <summary>
    ///     Summary of the Administration page: number of entries of the last days, access denials of the last hours (who, on which
    ///     datacenters) and latest successful administration changes (settings, integrations, datacenters and PBS, rights). Periods
    ///     and number of changes: "Administration: …" settings of the Security group.
    /// </summary>
    /// <response code="200">Summary.</response>
    [HttpGet("summary")]
    [ProducesResponseType(typeof(ApiResponse<AuditSummaryDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<AuditSummaryDto>>> GetSummaryAsync(CancellationToken ct)
    {
        var days = (int)settings.GetInteger(AuditSettings.SummaryDays);
        var hours = (int)settings.GetInteger(AuditSettings.SummaryHours);
        var now = time.GetUtcNow();
        var summary = await repository.SummarizeAsync(now.AddDays(-days), now.AddHours(-hours), (int)settings.GetInteger(AuditSettings.SummaryChanges), ct, Allowed());
        return Ok(ApiResponse<AuditSummaryDto>.Ok(summary with { Days = days, Hours = hours }));
    }

    /// <summary>
    ///     CSV export (";" separator, UTF-8 with BOM), same filters, the most recent entries within the limit of the setting "Audit
    ///     log: entries exported at most" (10,000 by default). Cap reached: the file says so on the first line and the
    ///     X-Audit-Export-Limit header gives it to the interface. The export is itself recorded (filters, number of lines).
    /// </summary>
    /// <response code="200">CSV file.</response>
    /// <response code="400">Invalid filter.</response>
    [HttpGet("export")]
    [Produces("text/csv")]
    [ProducesResponseType(typeof(FileContentResult), StatusCodes.Status200OK)]
    public async Task<IActionResult> ExportAsync([FromQuery] AuditQuery query, CancellationToken ct)
    {
        Validate(query);
        query = await WithRoleNamesAsync(query, ct) with { AllowedDatacenters = Allowed() };
        var limit = (int)settings.GetInteger(AuditSettings.ExportMaxEntries);
        var page = await repository.QueryAsync(query with { PageSize = limit, Before = null }, ct);
        // There is one entry more than the cap: the file only has the most recent ones, and says so.
        int? truncatedAt = page.HasMore ? limit : null;
        var csv = AuditCsv.Build(page.Items, truncatedAt);
        if (truncatedAt is not null)
            Response.Headers[ExportLimitHeader] = limit.ToString(CultureInfo.InvariantCulture);
        await audit.LogAsync(users.Current, AuditActions.AuditExport, AuditEntityTypes.Security, "audit", new AuditContext
        {
            EntityName = "Journal d'audit",
            Detail = AuditDetail.Of(nameof(Messages.AuditText_ExportEntries), page.Items.Count)
                     + (truncatedAt is null ? null : AuditDetail.Of(nameof(Messages.AuditText_ExportLimit), limit))
                     + AuditDetail.Of(nameof(Messages.Words_Semicolon)) + AuditCsv.FilterSummary(query)
        });
        var fileName = $"audit-{DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture)}.csv";
        return File(CsvExport.ToBytes(csv), "text/csv; charset=utf-8", fileName);
    }

    /// <summary>
    ///     Numbered operations of a VM (VM page › "…" › Operations): read from the audit, so with its right, and only on a VM within
    ///     the caller's scope (resolved like the page); rights are never widened.
    /// </summary>
    /// <response code="200">Operations, most recent first.</response>
    /// <response code="404">Unknown VM or outside the scope.</response>
    [HttpGet("guests/{datacenterId}/{vmId:int}")]
    [Function(Capabilities.AuditRead, Check = FunctionCheck.Everything)]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<AuditEntryDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<AuditEntryDto>>>> GetGuestOperationsAsync(string datacenterId, int vmId,
        [FromServices] IGuestOperationsService guests, CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<AuditEntryDto>>.Ok(await guests.GetGuestOperationsAsync(datacenterId, vmId, ct)));

    /// <summary>
    ///     Last successful deletion of a VM (page of a deleted VM: "deleted on 17/10 by …"): read from the audit, with its right
    ///     on the whole datacenter (the VM no longer exists, its pool cannot be read again).
    /// </summary>
    /// <response code="200">Deletion, or null if the log has none.</response>
    [HttpGet("guests/{datacenterId}/{vmId:int}/deletion")]
    [Function(Capabilities.AuditRead, Check = FunctionCheck.Datacenter)]
    [ProducesResponseType(typeof(ApiResponse<GuestDeletionDto?>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<GuestDeletionDto?>>> GetGuestDeletionAsync(string datacenterId, int vmId,
        [FromServices] IInventoryService inventory, [FromServices] IAccessContext access, CancellationToken ct) =>
        Ok(ApiResponse<GuestDeletionDto?>.Ok(await HidesLiveGuestAsync(inventory, access, datacenterId, vmId, ct)
            ? null
            : await repository.GetGuestDeletionAsync(datacenterId, vmId, ct)));

    /// <summary>
    ///     A number that today belongs to a VM outside the caller's rights answers like a number never seen (no deletion,
    ///     no timeline): the page then shows the same "No VM no. N" box as for a non-existent VM. Unreadable inventory: hidden too
    ///     (security first).
    /// </summary>
    internal static async Task<bool> HidesLiveGuestAsync(IInventoryService inventory, IAccessContext access, string datacenterId, int vmId,
        CancellationToken ct)
    {
        GuestContext live;
        try
        {
            live = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        }
        catch (ApiException ex) when (ex.StatusCode == StatusCodes.Status404NotFound)
        {
            return false;
        }
        catch (ApiException)
        {
            return true;
        }

        return !AccessScope.Of(access.Current?.Grants ?? [], Capabilities.Infrastructure).CoversGuest(datacenterId, vmId, live.Guest.Pool);
    }

    /// <summary>
    ///     Life of a deleted VM ("Its life" timeline of its page): creation, migrations and deletion, read from the audit since the
    ///     deletion of an earlier VM with the same number, with its right on the whole datacenter.
    /// </summary>
    /// <response code="200">Steps, most recent first; empty if the log does not have its deletion.</response>
    [HttpGet("guests/{datacenterId}/{vmId:int}/life")]
    [Function(Capabilities.AuditRead, Check = FunctionCheck.Datacenter)]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<GuestLifeEventDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<GuestLifeEventDto>>>> GetGuestLifeAsync(string datacenterId, int vmId,
        [FromServices] IInventoryService inventory, [FromServices] IAccessContext access, CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<GuestLifeEventDto>>.Ok(await HidesLiveGuestAsync(inventory, access, datacenterId, vmId, ct)
            ? []
            : await repository.GetGuestLifeAsync(datacenterId, vmId, ct)));

    /// <summary>Header of the CSV export: cap reached (most recent entries only).</summary>
    public const string ExportLimitHeader = "X-Audit-Export-Limit";

    /// <summary>"Role" filter: the stored name of each role (that of the log detail); an unknown role keeps its identifier.</summary>
    private async Task<AuditQuery> WithRoleNamesAsync(AuditQuery query, CancellationToken ct)
    {
        if (query.Roles is not { Count: > 0 } ids)
            return query with { RoleNames = null };
        var all = await roles.GetAsync(ct);
        return query with { RoleNames = [.. ids.Select(id => all.TryGetValue(id, out var role) ? role.Name : id)] };
    }

    /// <summary>
    ///     Datacenters whose log the caller reads: null with the right on "all"; otherwise their whole datacenters (none: empty
    ///     list, therefore nothing). Entries without a datacenter or of a PBS server stay with "all".
    /// </summary>
    private IReadOnlyList<string>? Allowed() => AuditRules.AllowedDatacenters(access.Scope(Capabilities.AuditRead));

    private static void Validate(AuditQuery query)
    {
        if (HistoryValidator.Audit(query) is { } error)
            throw ApiException.Validation(error);
    }
}

/// <summary>Chain of the audit log: admin actions (Settings).</summary>
[ApiController]
[Route("api/audit/chaine")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.ManageSettings)]
[Function(Capabilities.SettingsManage)]
public sealed class AuditChainController(IAuditService audit, ICurrentUserAccessor users, AuditChainVault chainVault) : ControllerBase
{
    /// <summary>
    ///     Resumption of the audit chain after a rollback: an admin requests it (no. 59, audited); writing this request
    ///     covers the lines without a hash at the end of the log with a mark (no. 58). Without this request, no mark is ever
    ///     placed: lines inserted without a hash remain a break (chain alert). Nothing to cover: the request is dropped. It also accepts, in the open,
    ///     an erased end of the log and a write that failed: both alerts go away.
    /// </summary>
    /// <response code="200">Request saved.</response>
    /// <response code="409">Its own line cannot be written: nothing is requested.</response>
    [NotByToken]
    [HttpPost("reprise")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<bool>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<ApiResponse<bool>>> ResumeChainAsync()
    {
        chainVault.SetResumeRequested(true);
        var number = await audit.LogAsync(users.Current, AuditActions.AuditChainResumeRequest, AuditEntityTypes.Security, "audit",
            new AuditContext { EntityName = "Journal d'audit" });
        if (number is null)
        {
            // Left as it is, a later line written by anyone would accept what is there by then.
            chainVault.SetResumeRequested(false);
            throw ApiException.InvalidState(Messages.Error_Audit_ResumeNotWritten);
        }

        chainVault.ClearMissing();
        chainVault.LastFailure = null;
        return Ok(ApiResponse<bool>.Ok(true));
    }
}
