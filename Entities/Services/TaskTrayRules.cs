using Entities.Constants;

namespace Entities.Services;

/// <summary>Task banner of the interface (pure core, tested).</summary>
public static class TaskTrayRules
{
    /// <summary>
    ///     Can the session follow the tasks (a role of <see cref="UserRoles.FollowTasks" />, the set that protects the API of
    ///     the tracked tasks)? Otherwise the interface does not request them: the call would be refused and logged as a denied access.
    /// </summary>
    public static bool FollowsTasks(IEnumerable<string> roles) => roles.Any(UserRoles.FollowTasks.Split(',').Contains);
}
