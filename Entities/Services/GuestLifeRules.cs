using Entities.Models;

namespace Entities.Services;

/// <summary>
///     Life of a VM under its number (pure core): Proxmox gives the number of a deleted VM to the next one, and everything that wilco keeps
///     per number (system read, firewall profiles put in place, maxima, software readings) is then that of the old VM. A VM is therefore
///     (datacenter, number, life): a life ends when the number leaves the inventory, changes type (container turned VM), or a successful
///     deletion or creation of the number is seen; what was kept before this end is forgotten.
/// </summary>
public static class GuestLifeRules
{
    /// <summary>
    ///     The number is that of a VM (positive, like Proxmox's ones): a node is filed with the VMs under a negative number
    ///     (<see cref="HostSoftwareRules.NodeKey" />), never in the VM inventory; it is therefore never forgotten as an absent VM.
    /// </summary>
    public static bool IsGuest(int vmId) => vmId > 0;

    /// <summary>
    ///     Numbers whose VM ended between two readings of a datacenter's inventory: absent from the new reading, or of another type (container
    ///     deleted then VM created under the same number). No previous reading: none.
    /// </summary>
    public static IReadOnlyList<int> Ended(IReadOnlyDictionary<int, GuestType>? previous, IReadOnlyDictionary<int, GuestType> current)
    {
        ArgumentNullException.ThrowIfNull(current);
        if (previous is null)
            return [];
        return [.. previous.Where(p => !current.TryGetValue(p.Key, out var type) || type != p.Value).Select(p => p.Key).Order()];
    }

    /// <summary>
    ///     Proxmox task that ends the life of the earlier VM of the number: successful deletion (its end) or successful creation (its start);
    ///     null for any other task (in-place restore included: it is the same VM, "Take its place"). What was kept before this instant no
    ///     longer belongs to the VM of the number.
    /// </summary>
    public static DateTimeOffset? EndOfPreviousLife(string? type, string? status, DateTimeOffset? start, DateTimeOffset? end)
    {
        if (!GuestCreationRules.IsBirthTask(type, status))
            return null;
        return GuestCreationRules.CreationTaskTypes.Contains(type!, StringComparer.Ordinal) ? start : end ?? start;
    }

    /// <summary>
    ///     Was what was kept at <paramref name="recordedAt" /> kept for an earlier VM of the number? Yes only if the current life is known and
    ///     started afterwards, by more than <paramref name="margin" /> (clocks of wilco and of the nodes); unknown life: no (nothing proves it).
    /// </summary>
    public static bool FromEarlierLife(DateTimeOffset recordedAt, DateTimeOffset? lifeStart, TimeSpan margin) =>
        lifeStart is { } start && recordedAt < start - (margin < TimeSpan.Zero ? TimeSpan.Zero : margin);

    /// <summary>
    ///     Would an action kept for a number at <paramref name="recordedAt" /> (scheduled action, putting back under HA, restart of a VM shut
    ///     down by a maintenance) target another VM than the one noted? Yes if the current life of the number started afterwards
    ///     (<see cref="FromEarlierLife" />), or if a name was noted and the VM of the number bears another one (doubt: the action does not go).
    ///     Without a noted name or a known life: no.
    /// </summary>
    public static bool Replaced(DateTimeOffset recordedAt, DateTimeOffset? lifeStart, TimeSpan margin, string? recordedName = null, string? currentName = null) =>
        FromEarlierLife(recordedAt, lifeStart, margin)
        || (recordedName is not null && currentName is not null && !string.Equals(recordedName, currentName, StringComparison.Ordinal));

    /// <summary>
    ///     Numbers of a kept list (ticked VMs of a schedule) to remove when their VM ends: those of <paramref name="ended" />, once each, in the
    ///     order of the list; the rest is kept as is.
    /// </summary>
    public static (IReadOnlyList<int> Kept, IReadOnlyList<int> Removed) Without(IReadOnlyList<int> vmIds, Func<int, bool> ended)
    {
        ArgumentNullException.ThrowIfNull(vmIds);
        ArgumentNullException.ThrowIfNull(ended);
        var removed = vmIds.Where(ended).Distinct().ToList();
        return removed.Count == 0 ? (vmIds, []) : ([.. vmIds.Where(id => !removed.Contains(id))], removed);
    }
}
