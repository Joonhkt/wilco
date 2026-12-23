using Entities.Models;

namespace Entities.Services;

/// <summary>
///     Migration under HA (pure core): the "hamigrate" request ends within a few seconds, the real migration is the "qmigrate" (or
///     "vzmigrate") task that the HA manager starts right after. An HA migration reads as ONE task, from the request to the end of the real
///     migration (not "Succeeded in 3 s" for ~18 s, nor two dots in "Its life").
/// </summary>
public static class HaMigrationTaskRules
{
    /// <summary>Delay between the HA request and the start of the real migration by the HA manager.</summary>
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(5);

    /// <summary>
    ///     Real migration of each HA request: UPID of the request → qmigrate/vzmigrate task of the same VM started within the window. Each real
    ///     migration goes to the last successful request made before it: a refused request (in error) never takes the migration of the request
    ///     that followed it.
    /// </summary>
    public static IReadOnlyDictionary<string, TaskDto> Pairs(IEnumerable<TaskDto> tasks)
    {
        ArgumentNullException.ThrowIfNull(tasks);
        var all = tasks.OrderBy(t => t.StartedAt).ToList();
        var requests = all.Where(t => GuestSheetRules.IsHaRequest(t.Type) && t.TargetId is not null && t.State is not TaskState.Error).ToList();
        var pairs = new Dictionary<string, TaskDto>(StringComparer.Ordinal);
        foreach (var real in all.Where(t => t.Type is "qmigrate" or "vzmigrate"))
        {
            var request = requests.LastOrDefault(r => r.TargetId == real.TargetId && r.DatacenterId == real.DatacenterId && r.StartedAt <= real.StartedAt
                                                      && real.StartedAt - r.StartedAt <= Window && !pairs.ContainsKey(r.Upid));
            if (request is not null)
                pairs[request.Upid] = real;
        }

        return pairs;
    }

    /// <summary>
    ///     HA requests extended up to the end of their real migration (running while it runs, its failure if it fails); the qmigrate tasks stay
    ///     in the list (<paramref name="dropReal" />: removed, for "Its life").
    /// </summary>
    public static IReadOnlyList<TaskDto> Fold(IEnumerable<TaskDto> tasks, bool dropReal = false)
    {
        var list = tasks.ToList();
        var pairs = Pairs(list);
        if (pairs.Count == 0)
            return list;
        var reals = pairs.Values.Select(t => t.Upid).ToHashSet(StringComparer.Ordinal);
        return
        [
            .. list.Where(t => !dropReal || !reals.Contains(t.Upid))
                .Select(t => pairs.TryGetValue(t.Upid, out var real) && t.State is not TaskState.Error ? t with { EndedAt = real.EndedAt, State = real.State } : t)
        ];
    }
}
