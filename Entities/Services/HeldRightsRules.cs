using Entities.Models;

namespace Entities.Services;

/// <summary>Who holds what at a given moment; <paramref name="Accounts" />: the local accounts among the people of <paramref name="State" />.</summary>
public sealed record HeldRights(AdminSnapshot State, IReadOnlySet<string> Accounts);

/// <summary>What a change of the permissions made all at once (imported file) takes away, and from whom.</summary>
public static class HeldRightsRules
{
    /// <summary>Permissions that were given before and no longer are (same holder, role and scope); renumbered or relabelled: nothing lost.</summary>
    public static IReadOnlyList<AssignmentDto> Lost(AdminSnapshot before, AdminSnapshot after)
    {
        var kept = after.Assignments.Select(a => (a.PrincipalType, a.PrincipalId, Right(a))).ToHashSet();
        return [.. before.Assignments.Where(a => !kept.Contains((a.PrincipalType, a.PrincipalId, Right(a))))];
    }

    /// <summary>The person had a permission, their own or that of a group, that they no longer have in any way.</summary>
    public static bool Loses(AdminSnapshot before, AdminSnapshotPerson was, AdminSnapshot after, AdminSnapshotPerson now)
    {
        var kept = AdminLossRules.AssignmentsOf(after, now).Select(Right).ToHashSet();
        return AdminLossRules.AssignmentsOf(before, was).Any(a => !kept.Contains(Right(a)));
    }

    private static (string Profile, ScopeType Scope, string? ScopeId) Right(AssignmentDto assignment) => (assignment.Profile, assignment.ScopeType, assignment.ScopeId);
}
