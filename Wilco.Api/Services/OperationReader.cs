using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;

namespace Wilco.Api.Services;

/// <summary>
///     Reading of an operation by its number ("/operations/26A-42" page, twin MCP tool): all the audit pages of the number (at most
///     <see cref="MaxPages" />, beyond that the answer says so), what the caller already sees elsewhere, and the same mask as Tasks for whoever
///     does not
///     read the whole datacenter (VMs and nodes outside their scope never named, in the job as in the audit entries).
/// </summary>
internal static class OperationReader
{
    private const int PageSize = 200;

    /// <summary>Audit pages read at most (a maintenance on thousands of VMs writes many).</summary>
    internal const int MaxPages = 25;

    public static async Task<OperationDto> ReadAsync(string number, bool seesAudit, AccessScope auditScope, IAuditRepository audits, IJobRepository jobs,
        IInfraScope scope, IMaintenanceViews views, CancellationToken ct)
    {
        var key = OperationNumber.SearchKey(number) ?? throw ApiException.NotFound(Messages.Operation_NotFound);
        var all = new List<AuditEntryDto>();
        long? before = null;
        var truncated = false;
        for (var read = 0; ; read++)
        {
            var page = await audits.QueryAsync(new AuditQuery { Search = key, PageSize = PageSize, Before = before }, ct);
            all.AddRange(page.Items);
            if (page.NextCursor is not { } next)
                break;
            if (read + 1 >= MaxPages)
            {
                truncated = true;
                break;
            }

            before = next;
        }

        var entries = all.Where(e => e.OperationNumber is not null && OperationNumber.Matches(e.OperationNumber, key)
                                     && ((seesAudit && AuditRules.Sees(auditScope, e.DatacenterId)) || scope.SeesJob(e.DatacenterId ?? "", e.UserId))).OrderBy(e => e.Id).ToList();

        JobDto? job = null;
        var found = await jobs.SearchAsync(new JobQuery { Search = key, PageSize = 1, IncludeReads = true }, ct);
        if (found.Items.FirstOrDefault(j => OperationNumber.Matches(j.OperationNumber, key)) is { } summary && await jobs.GetAsync(summary.Id, ct) is { } full
            && scope.SeesJob(full.DatacenterId, full.RequestedById))
            job = await views.CallerMaskAsync(full, ct) is { } mask ? MaintenanceProjection.Job(full, mask) : full with { Steps = [], Phases = [] };
        if (entries.Count == 0 && job is null)
            throw ApiException.NotFound(Messages.Operation_NotFound);
        entries = await MaskedAsync(entries, scope, ct);
        var stored = job?.OperationNumber ?? entries.FirstOrDefault()?.OperationNumber ?? job!.OperationNumber!;
        return new OperationDto { Number = stored, Entries = entries, Job = job, Truncated = truncated };
    }

    /// <summary>
    ///     Entries of a datacenter read in part: those of a VM out of scope are discarded (the steps of a maintenance are audited under
    ///     the identity of whoever launched it, so visible to them), the names and addresses of the other texts masked.
    /// </summary>
    internal static async Task<List<AuditEntryDto>> MaskedAsync(List<AuditEntryDto> entries, IInfraScope scope, CancellationToken ct)
    {
        var masks = new Dictionary<string, GuestMask>(StringComparer.Ordinal);
        var shown = new List<AuditEntryDto>(entries.Count);
        foreach (var entry in entries)
        {
            var datacenter = entry.DatacenterId;
            if (datacenter is null)
            {
                shown.Add(entry);
                continue;
            }

            if (!masks.TryGetValue(datacenter, out var mask))
                masks[datacenter] = mask = await scope.TextMaskAsync(datacenter, ct);
            if (mask.IsEmpty)
            {
                shown.Add(entry);
                continue;
            }

            if (entry.EntityType is AuditEntityTypes.VirtualMachine or AuditEntityTypes.Container && int.TryParse(entry.EntityId, out var vmId) && mask.Hides(vmId))
                continue;
            // DetailParts removed: the masked text is the one displayed.
            shown.Add(entry with { EntityName = mask.TextOrNull(entry.EntityName), Details = mask.TextOrNull(entry.Details), DetailParts = null });
        }

        return shown;
    }
}
