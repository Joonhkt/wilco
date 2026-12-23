using System.Globalization;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     Bin: who sees which item, how many days it has left, and under which name it comes back when its own is taken.
///     Pure core, shared by the API and the screen.
/// </summary>
public static class TrashRules
{
    /// <summary>The right to see, restore and erase an item: the right to delete its object (null for an unknown type: nobody).</summary>
    public static string? RolesOf(string kind) => kind switch
    {
        TrashKinds.Wall => UserRoles.ManageDashboards,
        TrashKinds.FirewallProfile => UserRoles.ManageFirewall,
        TrashKinds.ActionSchedule => UserRoles.ScheduleActions,
        TrashKinds.Theme => UserRoles.ManageThemes,
        TrashKinds.Probe => UserRoles.ManageIntegrations,
        _ => null
    };

    /// <summary>
    ///     Feature that deleting the object requires beyond its role (like schedules), and where: firewall profile =
    ///     "Node maintenance" on everything (like its page), schedule = the same on its datacenter; null: the role is enough (wall, theme,
    ///     probe: their page only asks for the role derived from the feature).
    /// </summary>
    public static (string Function, bool Everything)? FunctionOf(string kind) => kind switch
    {
        TrashKinds.FirewallProfile => (Capabilities.NodesMaintenance, true),
        TrashKinds.ActionSchedule => (Capabilities.NodesMaintenance, false),
        _ => null
    };

    /// <summary>
    ///     "Empty the bin" under a type filter: only the items seen are to be erased, one by one; null when the filter leaves nothing
    ///     aside (no filter, or it shows everything): erasing the whole bin is then appropriate.
    /// </summary>
    public static IReadOnlyList<long>? IdsToEmptyUnderFilter(IReadOnlyList<TrashItemDto> items, IReadOnlySet<string> kinds)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(kinds);
        if (kinds.Count == 0)
            return null;
        var shown = items.Where(i => kinds.Contains(i.Kind)).Select(i => i.Id).ToList();
        return shown.Count == items.Count ? null : shown;
    }

    /// <summary>Does the person have the right to delete this type of object (and therefore to see it and restore it from the bin)?</summary>
    public static bool CanHandle(string kind, IEnumerable<string> roles)
    {
        ArgumentNullException.ThrowIfNull(roles);
        return RolesOf(kind) is { } set && set.Split(',').Intersect(roles, StringComparer.Ordinal).Any();
    }

    /// <summary>Whole days before erasure, never negative: 30 on the day of deletion with a retention of 30 days.</summary>
    public static int DaysLeft(DateTimeOffset deletedAt, DateTimeOffset now, int retentionDays)
    {
        var left = deletedAt.AddDays(Math.Max(1, retentionDays)) - now;
        return left <= TimeSpan.Zero ? 0 : (int)Math.Ceiling(left.TotalDays);
    }

    /// <summary>Deleted before this date: to be erased for good.</summary>
    public static DateTimeOffset ExpiryCutoff(DateTimeOffset now, int retentionDays) => now.AddDays(-Math.Max(1, retentionDays));

    /// <summary>Free identifier name (lowercase, digits, hyphens): <c>noc-restaure</c>, then <c>noc-restaure-2</c>… ("restored" in English), shortened to fit.</summary>
    public static string RestoredSlug(string name, IReadOnlyCollection<string> taken, int maxLength)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(taken);
        if (!taken.Contains(name))
            return name;
        for (var n = 1;; n++)
        {
            var suffix = n == 1 ? Messages.Trash_RestoredSlug : $"{Messages.Trash_RestoredSlug}-{n.ToString(CultureInfo.InvariantCulture)}";
            var stem = name.Length + suffix.Length > maxLength ? name[..Math.Max(1, maxLength - suffix.Length)].TrimEnd('-') : name;
            var candidate = stem + suffix;
            if (!taken.Contains(candidate))
                return candidate;
        }
    }

    /// <summary>Readable free name: <c>Nuit bleue (restauré)</c>, then <c>(restauré 2)</c>… ("restored" in English, in the caller's language); case-insensitive comparison.</summary>
    public static string RestoredLabel(string name, IEnumerable<string> taken, int maxLength)
    {
        ArgumentNullException.ThrowIfNull(name);
        var used = new HashSet<string>(taken, StringComparer.OrdinalIgnoreCase);
        if (!used.Contains(name))
            return name;
        for (var n = 1;; n++)
        {
            var suffix = n == 1 ? Messages.Trash_RestoredLabel : string.Format(CultureInfo.CurrentCulture, Messages.Trash_RestoredLabelN, n.ToString(CultureInfo.InvariantCulture));
            var stem = name.Length + suffix.Length > maxLength ? name[..Math.Max(1, maxLength - suffix.Length)].TrimEnd() : name;
            var candidate = stem + suffix;
            if (!used.Contains(candidate))
                return candidate;
        }
    }
}
