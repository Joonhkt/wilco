using System.Globalization;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Auth;
using Wilco.Api.Data;

namespace Wilco.Api.Services;

/// <summary>
///     Rights given on a VM or a pool that ended: the next one of the same number or name gets nothing from them. Suspended, never deleted
///     (<see cref="AccessRules.Suspended" />): an admin sees them in Permissions, removes them or gives them again.
/// </summary>
internal sealed partial class RightsService
{
    /// <summary>Members of an object group that a VM number names.</summary>
    private static readonly List<ObjectMemberType> _GuestMembers = [ObjectMemberType.Vm, ObjectMemberType.DockerHost, ObjectMemberType.Template];

    private static readonly List<ObjectMemberType> _PoolMembers = [ObjectMemberType.Pool];

    /// <summary>Lengths of the columns scope_id, then scope_label and label.</summary>
    private const int ScopeIdLength = 100, LabelLength = 200;

    public Task SuspendGuestsAsync(string datacenterId, IReadOnlyCollection<int> vmIds, DateTimeOffset before, CancellationToken ct) =>
        SuspendAsync(ScopeType.Vm, _GuestMembers, [.. vmIds.Select(vmId => AccessRules.VmScopeId(datacenterId, vmId))], before, Messages.Rights_Suspended_Vm, ct);

    public Task SuspendPoolAsync(string datacenterId, string pool, CancellationToken ct) =>
        SuspendAsync(ScopeType.Pool, _PoolMembers, [AccessRules.PoolScopeId(datacenterId, pool)], time.GetUtcNow(), Messages.Rights_Suspended_Pool, ct);

    public async Task<IReadOnlyCollection<int>> GuestsWithRightsAsync(string datacenterId, CancellationToken ct)
    {
        var prefix = datacenterId + "/";
        await using var db = await contexts.CreateDbContextAsync(ct);
        var ids = await db.RoleAssignments.Where(a => a.ScopeType == ScopeType.Vm && a.ScopeId != null && a.ScopeId.StartsWith(prefix)).Select(a => a.ScopeId!)
            .Union(db.ObjectGroupMembers.Where(m => _GuestMembers.Contains(m.Type) && m.MemberId.StartsWith(prefix)).Select(m => m.MemberId)).ToListAsync(ct);
        return ids.Select(id => int.TryParse(id[prefix.Length..], NumberStyles.None, CultureInfo.InvariantCulture, out var vmId) ? vmId : 0).Where(GuestLifeRules.IsGuest)
            .ToHashSet();
    }

    /// <summary>
    ///     What was given on these objects before <paramref name="before" /> names nothing any more. A member of an object group has no date of its
    ///     own: that of the last change of the group.
    /// </summary>
    private async Task SuspendAsync(ScopeType scope, List<ObjectMemberType> kinds, List<string> ids, DateTimeOffset before, string why, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock({WilcoDbContext.ObjectGroupsLock})", ct);
        var rights = await db.RoleAssignments.Where(a => a.ScopeType == scope && a.ScopeId != null && ids.Contains(a.ScopeId) && a.CreatedAt < before).ToListAsync(ct);
        foreach (var row in rights)
        {
            var suspended = AccessRules.Suspended(row.ScopeId!);
            suspended = suspended[..Math.Min(suspended.Length, ScopeIdLength)];
            // The same one, of an earlier VM of the number: it leaves its place.
            await db.RoleAssignments.Where(a => a.ScopeType == scope && a.ScopeId == suspended && a.Profile == row.Profile && a.PrincipalType == row.PrincipalType
                                                && a.PrincipalId == row.PrincipalId).ExecuteDeleteAsync(ct);
            row.ScopeLabel = SuspendedLabel(row.ScopeLabel ?? row.ScopeId!, why);
            row.ScopeId = suspended;
        }

        await db.SaveChangesAsync(ct);
        var members = await db.ObjectGroupMembers.AsNoTracking().Where(m => kinds.Contains(m.Type) && ids.Contains(m.MemberId))
            .Join(db.ObjectGroups.Where(g => g.UpdatedAt < before), m => m.GroupId, g => g.Id, (m, g) => new { Member = m, Group = g.Name }).ToListAsync(ct);
        foreach (var member in members.Select(m => m.Member))
        {
            var suspended = AccessRules.Suspended(member.MemberId);
            var label = SuspendedLabel(member.Label ?? member.MemberId, why);
            await db.ObjectGroupMembers.Where(m => m.GroupId == member.GroupId && m.Type == member.Type && m.MemberId == suspended).ExecuteDeleteAsync(ct);
            await db.ObjectGroupMembers.Where(m => m.GroupId == member.GroupId && m.Type == member.Type && m.MemberId == member.MemberId)
                .ExecuteUpdateAsync(s => s.SetProperty(m => m.MemberId, suspended).SetProperty(m => m.Label, label), ct);
        }

        await transaction.CommitAsync(ct);
        if (rights.Count == 0 && members.Count == 0)
            return;

        // Saved: the rest goes to completion.
        access.Invalidate();
        foreach (var row in rights)
        {
            await DropPasskeyScopesAsync(db, row.PrincipalType, row.PrincipalId, CancellationToken.None);
            var name = await PrincipalNameAsync(db, row.PrincipalType, row.PrincipalId, CancellationToken.None);
            await AuditRevokedAsync(row, name, AppUser.System, null, CancellationToken.None);
        }

        foreach (var group in members.GroupBy(m => (m.Member.GroupId, m.Group)))
        {
            var labels = string.Join(", ", group.Select(m => $"{ObjectGroupRules.TypeLabel(m.Member.Type)} {m.Member.Label ?? m.Member.MemberId}"));
            await audit.LogAsync(AppUser.System, AuditActions.ObjectGroupUpdate, AuditEntityTypes.ObjectGroup, group.Key.GroupId, new AuditContext
            {
                EntityName = group.Key.Group, Detail = AuditDetail.Of(nameof(Messages.ObjectGroups_Audit_Suspended), labels)
            });
        }
    }

    /// <summary>"web1 (suspended: VM deleted)", within the length of the column.</summary>
    private static string SuspendedLabel(string label, string why)
    {
        var mention = $" ({why})";
        return label[..Math.Min(label.Length, LabelLength - mention.Length)] + mention;
    }
}
