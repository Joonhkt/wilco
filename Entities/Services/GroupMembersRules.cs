using Entities.Models;

namespace Entities.Services;

/// <summary>Members of a group after a save: what the person changed, applied to today's members.</summary>
public static class GroupMembersRules
{
    /// <summary>
    ///     Without a list shown (<see cref="GroupMembersRequest.SeenUserIds" />), the list sent replaces the members; otherwise whoever was added to it
    ///     comes in, whoever was removed from it goes out, and the others stay as they are now.
    /// </summary>
    public static IEnumerable<string> Wanted(IReadOnlyCollection<string> members, GroupMembersRequest request)
    {
        ArgumentNullException.ThrowIfNull(members);
        ArgumentNullException.ThrowIfNull(request);
        return request.SeenUserIds is not { } seen
            ? request.UserIds.Distinct(StringComparer.Ordinal)
            : members.Except(seen.Except(request.UserIds, StringComparer.Ordinal), StringComparer.Ordinal)
                .Union(request.UserIds.Except(seen, StringComparer.Ordinal), StringComparer.Ordinal);
    }
}
