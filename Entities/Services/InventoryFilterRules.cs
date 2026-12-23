using Entities.Models;

namespace Entities.Services;

/// <summary>Pure core of the HA, Pool, Tags and VNet filters of the inventory: values that a VM gives to each filter.</summary>
public static class InventoryFilterRules
{
    /// <summary>Filtre HA : sous HA.</summary>
    public const string HaManaged = "managed";

    /// <summary>Filtre HA : hors HA.</summary>
    public const string HaUnmanaged = "unmanaged";

    /// <summary>HA filter: HA in error (a part of "under HA").</summary>
    public const string HaError = "error";

    /// <summary>Tags filter: VMs without a tag.</summary>
    public const string NoTag = "";

    /// <summary>VNet filter: VMs without a VNet.</summary>
    public const string NoVnet = "";

    /// <summary>Filtre Pool : VM hors pool.</summary>
    public const string NoPool = "";

    /// <summary>OS filter: unknown system.</summary>
    public const string NoOs = "";

    /// <summary>OS filter: "Out of support" value (end of support passed), next to the system families.</summary>
    public const string OsOutOfSupport = "hors-support";

    /// <summary>
    ///     Family of a version label ("Debian 12" → "Debian", "Windows Server 2025" → "Windows Server", "Linux" → "Linux"):
    ///     the words before the first one that starts with a digit; empty when nothing is known.
    /// </summary>
    public static string OsFamily(string? label)
    {
        var words = (label ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var family = words.TakeWhile(w => !char.IsDigit(w[0])).ToList();
        return family.Count == 0 ? (words.Length > 0 ? words[0] : NoOs) : string.Join(' ', family);
    }

    /// <summary>Values of the OS filter for a VM: its system family, and "Out of support" when the end of support has passed.</summary>
    public static IEnumerable<string> OsValues(string? label, OsSupportState? support)
    {
        yield return OsFamily(label);
        if (support == OsSupportState.Ended)
            yield return OsOutOfSupport;
    }

    /// <summary>Values of the HA filter for a VM: outside HA, or under HA (and in error if so).</summary>
    public static IEnumerable<string> HaValues(HaLevel? level) => level switch
    {
        null => [HaUnmanaged],
        HaLevel.Error => [HaManaged, HaError],
        _ => [HaManaged]
    };

    /// <summary>Values of the Tags filter for a VM: its tags, or the "no tag" value.</summary>
    public static IEnumerable<string> TagValues(IReadOnlyList<string> tags)
    {
        ArgumentNullException.ThrowIfNull(tags);
        return tags.Count == 0 ? [NoTag] : tags;
    }

    /// <summary>Values of the Pool filter for a VM: its pool, or the "no pool" value.</summary>
    public static IEnumerable<string> PoolValues(string? pool) => [string.IsNullOrWhiteSpace(pool) ? NoPool : pool];

    /// <summary>Values of the VNet filter for a VM: its VNets, or the "no VNet" value.</summary>
    public static IEnumerable<string> VnetValues(IReadOnlyList<string> vnets)
    {
        ArgumentNullException.ThrowIfNull(vnets);
        return vnets.Count > 0 ? vnets : [NoVnet];
    }
}
