using System.Globalization;
using Entities.Models;

namespace Entities.Services;

/// <summary>State of an HA resource, for its badge on the card of its node.</summary>
public enum HaChipState
{
    Started,

    /// <summary>Migrating or relocating (migrate, relocate).</summary>
    Moving,

    /// <summary>Stopped, disabled or ignored by HA.</summary>
    Stopped,

    /// <summary>In error, fenced (fence) or in recovery (recovery).</summary>
    Error
}

/// <summary>Datacenter page, cluster map and task feed (pure core, tested).</summary>
public static class DatacenterPlanRules
{
    /// <summary>Entry node in short: "https://pve-paris-01:8006/" → "pve-paris-01:8006"; the address as is if unreadable.</summary>
    public static string EntryLabel(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || string.IsNullOrEmpty(uri.Host))
            return url;
        return uri.IsDefaultPort ? uri.Host : string.Create(CultureInfo.InvariantCulture, $"{uri.Host}:{uri.Port}");
    }

    /// <summary>Duration in a single unit, rounded down: "3 s", "4 min", "5 h", "23 d".</summary>
    public static string ShortDuration(long seconds) => Durations.Format(seconds);

    /// <summary>
    ///     Used out of total, the unit said once when it is the same: "4.0 / 8.0 GB"; otherwise both in full
    ///     ("512.0 MB / 8.0 GB").
    /// </summary>
    public static string UsedOfTotal(long used, long total)
    {
        var usedText = DisplayFormat.Bytes(used);
        var totalText = DisplayFormat.Bytes(total);
        var usedUnit = usedText.LastIndexOf(' ');
        var totalUnit = totalText.LastIndexOf(' ');
        return usedUnit > 0 && totalUnit > 0 && string.Equals(usedText[usedUnit..], totalText[totalUnit..], StringComparison.Ordinal)
            ? $"{usedText[..usedUnit]} / {totalText}"
            : $"{usedText} / {totalText}";
    }

    /// <summary>State of the badge of an HA resource: the one seen by the CRM if known, otherwise the requested state.</summary>
    public static HaChipState HaChip(HaResourceDto ha)
    {
        ArgumentNullException.ThrowIfNull(ha);
        return (ha.CrmState ?? ha.State) switch
        {
            "migrate" or "relocate" => HaChipState.Moving,
            "error" or "fence" or "recovery" or "lost" => HaChipState.Error,
            "stopped" or "disabled" or "ignored" or "request_stop" or "freeze" => HaChipState.Stopped,
            _ => HaChipState.Started
        };
    }

    /// <summary>Local storages of a node, in name order.</summary>
    public static IReadOnlyList<StorageSummary> LocalStorages(IEnumerable<StorageSummary> storages, string node)
    {
        ArgumentNullException.ThrowIfNull(storages);
        return storages.Where(s => !s.Shared && string.Equals(s.Node, node, StringComparison.Ordinal))
            .OrderBy(s => s.Storage, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>Icon of a task of the feed, according to its Proxmox type (Bootstrap Icons, filled version).</summary>
    public static string TaskIcon(string type) => type switch
    {
        "qmigrate" or "vzmigrate" or "hamigrate" or "harelocate" => "bi-arrow-left-right",
        "qmstart" or "vzstart" or "hastart" or "qmresume" or "vzresume" => "bi-play-fill",
        "qmshutdown" or "qmstop" or "vzshutdown" or "vzstop" or "hastop" => "bi-stop-fill",
        "qmreboot" or "vzreboot" or "qmreset" => "bi-arrow-repeat",
        "vzdump" or "qmrestore" or "vzrestore" => "bi-archive-fill",
        "aptupdate" => "bi-arrow-down-circle-fill",
        "qmsnapshot" or "vzsnapshot" or "qmrollback" or "vzrollback" or "qmdelsnapshot" or "vzdelsnapshot" => "bi-camera-fill",
        "qmclone" or "vzclone" or "qmcreate" or "vzcreate" => "bi-plus-circle-fill",
        "qmdestroy" or "vzdestroy" => "bi-trash-fill",
        "qmmove" or "move_volume" => "bi-device-hdd-fill",
        _ => "bi-gear-fill"
    };

    /// <summary>
    ///     What a task targets, for the feed: the VM name (task VMID known to the inventory), otherwise the name kept by the task (VM
    ///     deleted since: audit name), otherwise the targeted identifier, otherwise the node.
    /// </summary>
    public static string TaskTarget(TaskDto task, IReadOnlyDictionary<int, string> guestNames)
    {
        ArgumentNullException.ThrowIfNull(task);
        ArgumentNullException.ThrowIfNull(guestNames);
        if (int.TryParse(task.TargetId, NumberStyles.Integer, CultureInfo.InvariantCulture, out var vmId) && guestNames.TryGetValue(vmId, out var name))
            return name;
        if (!string.IsNullOrWhiteSpace(task.TargetName))
            return task.TargetName;
        return string.IsNullOrWhiteSpace(task.TargetId) ? task.Node : task.TargetId;
    }
}
