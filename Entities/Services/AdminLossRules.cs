using Entities.Constants;
using Entities.Models;

namespace Entities.Services;

/// <summary>
///     Person as seen by the admin loss rule: local account (its identifier, its local groups) or person coming from OpenID or
///     the directory (their identifier, the keys of their directory groups). A disabled account has no rights.
/// </summary>
public sealed record AdminSnapshotPerson(string Id, string Name, bool Enabled, IReadOnlyCollection<string> GroupIds, IReadOnlyCollection<string> GroupKeys);

/// <summary>
///     The rights as they are (or as an action would leave them): assignments, people, groups linked to a directory group
///     (identifier → key), functions of each role. Each "With…" returns the state after an action, without touching anything.
/// </summary>
public sealed record AdminSnapshot
{
    public IReadOnlyList<AssignmentDto> Assignments { get; init; } = [];
    public IReadOnlyList<AdminSnapshotPerson> People { get; init; } = [];
    public IReadOnlyDictionary<string, string?> GroupLinks { get; init; } = new Dictionary<string, string?>();
    public IReadOnlyDictionary<string, IReadOnlyList<string>> RoleFunctions { get; init; } = new Dictionary<string, IReadOnlyList<string>>();

    /// <summary>Account deleted: the person and their direct assignments disappear.</summary>
    public AdminSnapshot WithoutUser(string id) => this with
    {
        People = [.. People.Where(p => p.Id != id)],
        Assignments = [.. Assignments.Where(a => !(a.PrincipalType == PrincipalType.User && a.PrincipalId == id))]
    };

    /// <summary>Account created: the person arrives, without a group.</summary>
    public AdminSnapshot WithUser(AdminSnapshotPerson person) => this with { People = [.. People.Where(p => p.Id != person.Id), person] };

    public AdminSnapshot WithUserEnabled(string id, bool enabled) => this with
    {
        People = [.. People.Select(p => p.Id == id ? p with { Enabled = enabled } : p)]
    };

    /// <summary>Local members of the group replaced.</summary>
    public AdminSnapshot WithMembers(string groupId, IReadOnlyCollection<string> userIds) => this with
    {
        People = [.. People.Select(p => p with
        {
            GroupIds = userIds.Contains(p.Id) ? [.. p.GroupIds.Where(g => g != groupId), groupId] : [.. p.GroupIds.Where(g => g != groupId)]
        })]
    };

    /// <summary>Group deleted (or no longer linked): its assignments, its members and its directory link disappear.</summary>
    public AdminSnapshot WithoutGroup(string groupId) => WithMembers(groupId, []) with
    {
        Assignments = [.. Assignments.Where(a => !(a.PrincipalType == PrincipalType.Group && a.PrincipalId == groupId))],
        GroupLinks = GroupLinks.Where(l => l.Key != groupId).ToDictionary(l => l.Key, l => l.Value, StringComparer.Ordinal)
    };

    /// <summary>Group linked to another directory group (or to none: null).</summary>
    public AdminSnapshot WithGroupLink(string groupId, string? key) => this with
    {
        GroupLinks = new Dictionary<string, string?>(GroupLinks, StringComparer.Ordinal) { [groupId] = key }
    };

    public AdminSnapshot WithRole(string roleId, IReadOnlyList<string> functions) => this with
    {
        RoleFunctions = new Dictionary<string, IReadOnlyList<string>>(RoleFunctions, StringComparer.Ordinal) { [roleId] = functions }
    };

    public AdminSnapshot WithAssignment(AssignmentDto assignment) => this with { Assignments = [.. Assignments, assignment] };

    public AdminSnapshot WithoutAssignment(long id) => this with { Assignments = [.. Assignments.Where(a => a.Id != id)] };

    /// <summary>
    ///     Directory groups of a person coming from OpenID or the directory replaced (sign-in, re-read of the linked Entra groups); a
    ///     person who has not signed in yet arrives with them.
    /// </summary>
    public AdminSnapshot WithGroupKeys(string id, string name, IReadOnlyCollection<string> keys) => this with
    {
        People = People.Any(p => p.Id == id)
            ? [.. People.Select(p => p.Id == id ? p with { GroupKeys = keys } : p)]
            : [.. People, new AdminSnapshotPerson(id, name, true, [], keys)]
    };
}

/// <summary>
///     Single rule: does this action take admin away from someone? Admin = "Permissions and accounts" on everything, not Blocked, active account;
///     through a direct assignment, a local group or a linked directory group. Every API path that touches rights goes through it:
///     an action that triggers it waits for confirmation by another admin (same request as removing the role).
/// </summary>
public static class AdminLossRules
{
    /// <summary>The people who are admin in this state.</summary>
    public static IReadOnlyList<AdminSnapshotPerson> Admins(AdminSnapshot state) => [.. state.People.Where(p => IsAdmin(state, p))];

    /// <summary>The people who were admin before the action and no longer are after it (empty: the action takes admin away from nobody).</summary>
    public static IReadOnlyList<AdminSnapshotPerson> Losers(AdminSnapshot before, AdminSnapshot after)
    {
        var kept = Admins(after).Select(p => p.Id).ToHashSet(StringComparer.Ordinal);
        return [.. Admins(before).Where(p => !kept.Contains(p.Id))];
    }

    /// <summary>Is this person admin in this state? (unknown: no)</summary>
    public static bool IsAdmin(AdminSnapshot state, string id) => state.People.FirstOrDefault(p => p.Id == id) is { } person && IsAdmin(state, person);

    internal static bool IsAdmin(AdminSnapshot state, AdminSnapshotPerson person)
    {
        if (!person.Enabled)
            return false;
        return AccessRules.Allows(AccessRules.Grants(AssignmentsOf(state, person), state.RoleFunctions), Capabilities.RightsManage, ScopeType.All, null);
    }

    /// <summary>The person's own assignments, and those of their groups (local, or linked to a directory group of theirs).</summary>
    internal static IEnumerable<AssignmentDto> AssignmentsOf(AdminSnapshot state, AdminSnapshotPerson person)
    {
        var keys = person.GroupKeys.Select(k => k.ToLowerInvariant()).ToHashSet(StringComparer.Ordinal);
        var groups = person.GroupIds.ToHashSet(StringComparer.Ordinal);
        groups.UnionWith(state.GroupLinks.Where(l => l.Value is not null && keys.Contains(l.Value.ToLowerInvariant())).Select(l => l.Key));
        return state.Assignments.Where(a => a.PrincipalType == PrincipalType.User ? a.PrincipalId == person.Id : groups.Contains(a.PrincipalId));
    }
}

/// <summary>
///     Action confirmed by another admin: it is replayed on the current rights, which may have changed since the request. The confirming admin
///     has read who loses and who receives admin; the action only goes through if that is still true (otherwise the requester could get admin
///     given to an account added afterwards, without a second admin having seen it).
/// </summary>
public static class AdminApprovalRules
{
    /// <summary>
    ///     True if the people who lose or receive admin are no longer those of the request (stored names, separated by ","; none:
    ///     null or empty). Compared as sets: the order of the list follows the language of whoever wrote it, not of whoever confirms.
    /// </summary>
    public static bool Changed(string? requestedLosers, string? requestedGainers, string? losersNow, string? gainersNow) =>
        !Names(requestedLosers).SetEquals(Names(losersNow)) || !Names(requestedGainers).SetEquals(Names(gainersNow));

    /// <summary>
    ///     Same rule on the identifiers kept with the request: two people may have the same name. Null (request made before they were kept, account
    ///     that does not exist yet): the names decide.
    /// </summary>
    public static bool? Changed(IReadOnlyCollection<string>? requestedLosers, IReadOnlyCollection<string>? requestedGainers, IEnumerable<string> losersNow,
        IEnumerable<string> gainersNow) =>
        requestedLosers is null || requestedGainers is null
            ? null
            : !requestedLosers.ToHashSet(StringComparer.Ordinal).SetEquals(losersNow) || !requestedGainers.ToHashSet(StringComparer.Ordinal).SetEquals(gainersNow);

    private static HashSet<string> Names(string? list) =>
        new((list ?? "").Split(", ", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries), StringComparer.Ordinal);
}

/// <summary>
///     Mirror rule: does this action give admin to someone who does not have it? Role given, joining a group,
///     directory group linked, role extended, account created or re-enabled: a lone admin cannot make themselves a second admin to confirm
///     their own requests. Same request as <see cref="AdminLossRules" />, except when no other admin can confirm, or in a break-glass session.
/// </summary>
public static class AdminGainRules
{
    /// <summary>
    ///     The people who were not admin before the action and are after it (empty: the action gives admin to nobody). An account is
    ///     also judged as if it were active: giving admin to a disabled account, then re-enabling it, does not slip through.
    /// </summary>
    public static IReadOnlyList<AdminSnapshotPerson> Gainers(AdminSnapshot before, AdminSnapshot after) =>
    [
        .. after.People.Where(p => before.People.FirstOrDefault(b => b.Id == p.Id) is not { } was
                                   ? AdminLossRules.IsAdmin(after, p) || AdminLossRules.IsAdmin(after, p with { Enabled = true })
                                   : (AdminLossRules.IsAdmin(after, p) && !AdminLossRules.IsAdmin(before, was))
                                     || (AdminLossRules.IsAdmin(after, p with { Enabled = true }) && !AdminLossRules.IsAdmin(before, was with { Enabled = true })))
    ];

    /// <summary>
    ///     Does the action wait for another admin? No if it gives admin to nobody, in a break-glass session (action already mailed to the
    ///     admins), or if there is no admin other than the caller (<paramref name="callerId" />, identifier used by the rule): first launch,
    ///     single-admin installation. An action done immediately is still logged.
    /// </summary>
    public static bool MustConfirm(AdminSnapshot before, IReadOnlyCollection<AdminSnapshotPerson> gainers, string? callerId, bool breakGlass) =>
        gainers.Count > 0 && !breakGlass && AdminLossRules.Admins(before).Any(a => !string.Equals(a.Id, callerId, StringComparison.Ordinal));
}

/// <summary>Where the temporary password of a reset goes.</summary>
public enum PasswordResetRoute
{
    /// <summary>Shown to the person doing the reset (account that is not admin) or to the admin who confirms the request.</summary>
    ToCaller,

    /// <summary>Sent to the person's verified address, never displayed.</summary>
    ByMail,

    /// <summary>Nothing is done: the request waits for another admin, who will be shown the secret on confirmation.</summary>
    SecondAdmin
}

/// <summary>
///     Reset an admin's password without bypassing the double validation: an admin's temporary password
///     is never handed to the person doing the reset. It goes to the verified address of the account; without mail or a verified address,
///     another admin confirms and receives it, and nobody else.
/// </summary>
public static class AdminPasswordResetRules
{
    /// <summary>
    ///     <paramref name="targetIsAdmin" />: the account would be admin if it were active (an account disabled then re-enabled does not slip
    ///     through); <paramref name="confirmed" />: action replayed on confirmation by another admin.
    /// </summary>
    public static PasswordResetRoute Route(bool targetIsAdmin, bool mailReady, bool emailVerified, bool confirmed) =>
        !targetIsAdmin ? PasswordResetRoute.ToCaller
        : mailReady && emailVerified ? PasswordResetRoute.ByMail
        : confirmed ? PasswordResetRoute.ToCaller
        : PasswordResetRoute.SecondAdmin;
}
