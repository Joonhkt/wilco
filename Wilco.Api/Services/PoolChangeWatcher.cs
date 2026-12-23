using System.Collections.Concurrent;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Services;

/// <summary>
///     Sees VMs change pool between two inventory reads: when an object group contains the old or the new
///     pool, writes line 92·84 "a VM changed pool: who gains or loses their view" (by name, written by the system). The first read
///     of a datacenter after startup only takes the state: a change made while stopped is not seen.
/// </summary>
internal sealed class PoolChangeWatcher(IObjectGroupService groups, IAuditService audit, ILogger<PoolChangeWatcher> logger)
{
    private readonly ConcurrentDictionary<string, Dictionary<int, string?>> _Known = new(StringComparer.Ordinal);

    /// <summary>Compares this read of <c>cluster/resources</c> to the datacenter's previous one; never throws (a read must not fail for an audit line).</summary>
    public async Task ObserveAsync(DatacenterRecord datacenter, IEnumerable<PveResource> resources, CancellationToken ct)
    {
        try
        {
            var guests = resources.Where(r => r.VmId is not null && r.Type is "qemu" or "lxc").Select(r => (VmId: r.VmId!.Value, Name: r.Name ?? r.VmId.Value.ToString(System.Globalization.CultureInfo.InvariantCulture), r.Pool)).ToList();
            var current = guests.GroupBy(g => g.VmId).ToDictionary(g => g.Key, g => (string?)g.First().Pool);
            var previous = _Known.GetValueOrDefault(datacenter.Id);
            _Known[datacenter.Id] = current;
            if (previous is null)
                return;
            foreach (var move in PoolChangeRules.Moves(previous, guests))
                await WriteAsync(datacenter, move, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Pool change audit failed for {Datacenter}", datacenter.Id);
        }
    }

    private async Task WriteAsync(DatacenterRecord datacenter, PoolMove move, CancellationToken ct)
    {
        var before = move.From is null ? null : await groups.UsageAsync(ObjectMemberType.Pool, AccessRules.PoolScopeId(datacenter.Id, move.From), ct);
        var after = move.To is null ? null : await groups.UsageAsync(ObjectMemberType.Pool, AccessRules.PoolScopeId(datacenter.Id, move.To), ct);
        if ((before?.Groups.Count ?? 0) + (after?.Groups.Count ?? 0) == 0)
            return;
        var always = (await groups.UsageAsync(ObjectMemberType.Datacenter, datacenter.Id, ct)).Holders
            .Concat((await groups.UsageAsync(ObjectMemberType.Vm, AccessRules.VmScopeId(datacenter.Id, move.VmId), ct)).Holders);
        var (gain, lose) = PoolChangeRules.Who(before?.Holders ?? [], after?.Holders ?? [], always);
        AuditDetail Pool(string? name) => name is null ? AuditDetail.Of(nameof(Messages.ObjectGroups_PoolChange_NoPool)) : name;
        var detail = AuditDetail.Of(nameof(Messages.ObjectGroups_PoolChange_Move), move.Name, Pool(move.From), Pool(move.To));
        detail += AuditDetail.Of(nameof(Messages.Words_Semicolon));
        if (gain.Count + lose.Count == 0)
            detail += AuditDetail.Of(nameof(Messages.ObjectGroups_PoolChange_Nobody));
        else
        {
            if (gain.Count > 0)
                detail += AuditDetail.Of(nameof(Messages.ObjectGroups_PoolChange_Gains), Names(gain));
            if (gain.Count > 0 && lose.Count > 0)
                detail += AuditDetail.Of(nameof(Messages.Words_Semicolon));
            if (lose.Count > 0)
                detail += AuditDetail.Of(nameof(Messages.ObjectGroups_PoolChange_Loses), Names(lose));
        }

        await audit.LogAsync(AppUser.System, AuditActions.ObjectGroupPoolChange, AuditEntityTypes.ObjectGroup, AccessRules.VmScopeId(datacenter.Id, move.VmId),
            new AuditContext { EntityName = move.Name, Datacenter = datacenter, Detail = detail });
    }

    private static AuditDetail Names(IEnumerable<ObjectHolderDto> holders) =>
        AuditDetail.Join(AuditDetail.Verbatim(", "), holders.Select(h => h.Kind == ObjectHolderKind.Key
            ? AuditDetail.Of(nameof(Messages.ObjectGroups_PoolChange_Key), h.Name)
            : AuditDetail.Verbatim(h.Name)));
}
