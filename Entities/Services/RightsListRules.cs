using Entities.Models;

namespace Entities.Services;

/// <summary>List of the Permissions page: local accounts with no role filed under "No permissions", groups with the same name told apart.</summary>
public static class RightsListRules
{
    /// <summary>Local account with no role at all, granted neither to it nor to one of its groups:
    /// filed under "No permissions", like a person who has signed in.</summary>
    public static bool HasNoRole(UserDto user, IReadOnlyList<AssignmentDto> assignments)
    {
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(assignments);
        return !assignments.Any(a => (a.PrincipalType == PrincipalType.User && a.PrincipalId == user.Id)
                                     || (a.PrincipalType == PrincipalType.Group && user.GroupIds.Contains(a.PrincipalId)));
    }

    /// <summary>
    ///     Name of a group in the list: the name alone, or "Support · Entra ID" when another group has the same name (different sources,
    ///     in-house SSO and Entra ID); <paramref name="source" /> gives the readable source ("local" for a group of the application).
    /// </summary>
    public static string GroupTitle(GroupDto group, IReadOnlyList<GroupDto> groups, Func<GroupDto, string> source)
    {
        ArgumentNullException.ThrowIfNull(group);
        ArgumentNullException.ThrowIfNull(groups);
        ArgumentNullException.ThrowIfNull(source);
        return groups.Any(g => g.Id != group.Id && string.Equals(g.Name.Trim(), group.Name.Trim(), StringComparison.OrdinalIgnoreCase))
            ? $"{group.Name} · {source(group)}"
            : group.Name;
    }

    /// <summary>
    ///     Account created from a confirmed "Create the account" request: the request carries the login in PrincipalId and the display name
    ///     in PrincipalName; looked up by login or by id, otherwise rebuilt with the login, never the display name.
    /// </summary>
    public static UserDto CreatedAccount(IReadOnlyList<UserDto> users, string principalId, string principalName)
    {
        ArgumentNullException.ThrowIfNull(users);
        return users.FirstOrDefault(u => u.Id == principalId || string.Equals(u.Login, principalId, StringComparison.OrdinalIgnoreCase))
               ?? new UserDto { Id = principalId, Login = principalId, DisplayName = principalName };
    }

    /// <summary>
    ///     Person requested by ?account=: internal id, otherwise login, otherwise display name (case-insensitive); null when nothing matches or
    ///     several people match, so as never to open another person's page.
    /// </summary>
    public static string? FindAccount(string account, IReadOnlyList<UserDto> users, IReadOnlyList<ExternalPersonDto> people)
    {
        ArgumentNullException.ThrowIfNull(users);
        ArgumentNullException.ThrowIfNull(people);
        var wanted = account.Trim();
        if (wanted.Length == 0)
            return null;
        var all = users.Select(u => (u.Id, u.Login, u.DisplayName)).Concat(people.Select(p => (p.Id, p.Login, p.DisplayName))).ToList();
        if (all.Any(a => a.Id == wanted))
            return wanted;
        foreach (var field in new Func<(string Id, string Login, string DisplayName), string>[] { a => a.Login, a => a.DisplayName })
        {
            var ids = all.Where(a => string.Equals(field(a).Trim(), wanted, StringComparison.OrdinalIgnoreCase)).Select(a => a.Id).Distinct().ToList();
            if (ids.Count > 0)
                return ids.Count == 1 ? ids[0] : null;
        }

        return null;
    }

    /// <summary>"Alice Martin (alice)": the login next to the displayed name, which an account chooses by itself; the name alone when it is the login.</summary>
    public static string WithLogin(UserDto user)
    {
        ArgumentNullException.ThrowIfNull(user);
        return WithLogin(user.DisplayName, user.Login);
    }

    /// <summary>Same for a name and a login read apart; no login: the name alone.</summary>
    public static string WithLogin(string name, string? login) =>
        string.IsNullOrEmpty(login) || string.Equals(name, login, StringComparison.OrdinalIgnoreCase) ? name : $"{name} ({login})";

    /// <summary>Same for a person known by its identifier ("user:7" or "7"); not a local account: the name alone.</summary>
    public static string WithLogin(IReadOnlyList<UserDto> users, string id, string name)
    {
        const string local = "user:";
        var key = id.StartsWith(local, StringComparison.Ordinal) ? id[local.Length..] : id;
        return users.FirstOrDefault(u => u.Id == key) is { } user ? WithLogin(user) : name;
    }

    /// <summary>Members of the chosen group; none when it is no longer in the list (reloading the groups failed).</summary>
    public static HashSet<string> GroupMembers(IReadOnlyList<GroupDto> groups, string id)
    {
        ArgumentNullException.ThrowIfNull(groups);
        return groups.FirstOrDefault(g => g.Id == id)?.MemberIds.ToHashSet() ?? [];
    }
}

