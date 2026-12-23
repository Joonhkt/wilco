using Entities.Localization;
using Entities.Models;

namespace Entities.Services;

/// <summary>
///     "See members" of a linked group (pure core, tested): all the people of the group, filtered like the Inventory
///     (search on name and email, visit, obtained role), and the count "N members in Entra · M already visited".
/// </summary>
public static class LinkedGroupMembersRules
{
    /// <summary>Value of the "Visit" filter: already visited.</summary>
    public const string Came = "came";

    /// <summary>Value of the "Visit" filter: never visited.</summary>
    public const string Never = "never";

    /// <summary>Value of the "Role" filter: no role obtained.</summary>
    public const string NoRole = "";

    /// <summary>"12 members in Entra · 3 already visited".</summary>
    public static string Counts(int inDirectory, int came) =>
        Words.N(inDirectory, Text.T("membre dans Entra"), Text.T("membres dans Entra")) + " · " + Words.N(came, Text.T("déjà venu"), Text.T("déjà venus"));

    /// <summary>The members shown by the filters: text in the name or the email, checked visit, one of the checked roles (empty = no filter).</summary>
    public static IReadOnlyList<LinkedGroupMemberDto> Filter(IEnumerable<LinkedGroupMemberDto> members, string? search, IReadOnlySet<string> venues,
        IReadOnlySet<string> roles)
    {
        var text = (search ?? "").Trim();
        return members.Where(m =>
                (text.Length == 0 || m.DisplayName.Contains(text, StringComparison.CurrentCultureIgnoreCase) || m.Email.Contains(text, StringComparison.CurrentCultureIgnoreCase))
                && (venues.Count == 0 || venues.Contains(m.SignedIn ? Came : Never))
                && (roles.Count == 0 || (m.Roles.Count == 0 ? roles.Contains(NoRole) : m.Roles.Any(roles.Contains))))
            .ToList();
    }

    /// <summary>Roles offered in the filter: those of the members, by name, then "none" if relevant.</summary>
    public static IReadOnlyList<string> RoleValues(IEnumerable<LinkedGroupMemberDto> members)
    {
        var list = members.ToList();
        var names = list.SelectMany(m => m.Roles).Distinct(StringComparer.Ordinal).Order(StringComparer.CurrentCultureIgnoreCase).ToList();
        if (list.Any(m => m.Roles.Count == 0))
            names.Add(NoRole);
        return names;
    }
}
