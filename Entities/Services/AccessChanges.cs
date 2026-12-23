using Entities.Models;

namespace Entities.Services;

/// <summary>
///     Rights changed during a session, pure core: the open page is only redrawn (menus, buttons) if what the person sees
///     or can do has really changed; a role given to someone else does not affect their page.
/// </summary>
public static class AccessChanges
{
    /// <summary>Spaces, roles, features and scopes, account active or blocked: one of them has changed (order does not matter).</summary>
    public static bool Differs(EffectiveAccessDto? before, EffectiveAccessDto? after)
    {
        if (before is null || after is null)
            return before is not null || after is not null;
        return before.Active != after.Active || before.Blocked != after.Blocked
               || !Same(before.Spaces, after.Spaces) || !Same(before.Roles, after.Roles) || !Same(before.Profiles, after.Profiles)
               || !Same(before.Grants, after.Grants);
    }

    private static bool Same<T>(IReadOnlyCollection<T> a, IReadOnlyCollection<T> b) => a.Count == b.Count && a.ToHashSet().SetEquals(b);
}
