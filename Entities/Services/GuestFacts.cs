using System.Globalization;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>Tone of a VM's status badge: running, stopped, paused, or busy (Proxmox lock in progress).</summary>
public enum GuestTone
{
    Running,
    Stopped,
    Paused,
    Busy
}

/// <summary>
///     Key figures and labels of a VM page (pure core, tested): state in French, tone of its badge, uptime split into a big figure and its
///     complement ("21 j" and "4 h"), configured data disks (count and total size).
/// </summary>
public static class GuestFacts
{
    private static CultureInfo _Culture => CultureInfo.CurrentCulture;

    /// <summary>Proxmox state in French ("en marche", "arrêtée"…); an unknown state stays as is.</summary>
    public static string StatusLabel(string? status) => status switch
    {
        GuestStatuses.Running => Messages.Ui_GuestStatus_Running,
        GuestStatuses.Stopped => Messages.Ui_GuestStatus_Stopped,
        GuestStatuses.Paused => Messages.Ui_GuestStatus_Paused,
        GuestStatuses.Suspended => Messages.Ui_GuestStatus_Suspended,
        GuestStatuses.InMigrate => Messages.Ui_GuestStatus_HalfCopy,
        null or "" or "unknown" => Messages.Ui_GuestStatus_Unknown,
        _ => status
    };

    /// <summary>State of a node or a guest as on screen ("online", "offline", "running"…): the badge and the CSV exports use the same words.</summary>
    public static string NodeStatusLabel(string? status) => status switch
    {
        "online" => Localization.Text.T("en ligne"),
        "offline" => Localization.Text.T("hors ligne"),
        _ => StatusLabel(status)
    };

    /// <summary>HA state in French ("HA active", "HA arrêtée"…); an unknown state stays "HA" followed by the Proxmox state.</summary>
    public static string HaLabel(string? state) => state switch
    {
        "started" => Messages.Ui_GuestHa_Started,
        "stopped" or "request_stop" => Messages.Ui_GuestHa_Stopped,
        "ignored" => Messages.Ui_GuestHa_Ignored,
        "disabled" => Messages.Ui_GuestHa_Disabled,
        "migrate" or "relocate" => Messages.Ui_GuestHa_Moving,
        "error" or "fence" or "recovery" => Messages.Ui_GuestHa_Error,
        null or "" => "HA",
        _ => $"HA {state}"
    };

    /// <summary>HA state without the "HA" prefix ("active", "arrêtée"); "HA" alone stays as is.</summary>
    public static string HaWord(string? state)
    {
        var label = HaLabel(state);
        return label.StartsWith("HA ", StringComparison.Ordinal) ? label[3..] : label;
    }

    /// <summary>Proxmox restarts the VM on another node if its own goes down: false when the requested HA state is stopped, ignored or disabled.</summary>
    public static bool HaRestartsOnFailure(string? state) => state is not ("stopped" or "request_stop" or "ignored" or "disabled");

    /// <summary>
    ///     Real state of a VM: Proxmox answers "running" for a paused QEMU VM and puts the pause in the QMP status ("paused", "suspended",
    ///     "prelaunch"); the badge must then say "paused". The same for a VM that waits for the rest of its copy. Without a QMP status, the Proxmox
    ///     state as is.
    /// </summary>
    public static string? EffectiveStatus(string? status, string? qmpStatus) =>
        status == GuestStatuses.Running && qmpStatus == GuestStatuses.InMigrate ? GuestStatuses.InMigrate
        : status == GuestStatuses.Running && qmpStatus is GuestStatuses.Paused or GuestStatuses.Suspended or "prelaunch" ? GuestStatuses.Paused : status;

    /// <summary>Current Proxmox lock in French ("migration en cours"…), null without a lock.</summary>
    public static string? LockLabel(string? lockName) => lockName switch
    {
        null or "" => null,
        "migrate" => Messages.Ui_GuestLock_Migrate,
        "backup" => Messages.Ui_GuestLock_Backup,
        "snapshot" or "snapshot-delete" or "rollback" => Messages.Ui_GuestLock_Snapshot,
        "clone" or "create" => Messages.Ui_GuestLock_Clone,
        _ => string.Format(_Culture, Messages.Ui_GuestLock_Other, lockName)
    };

    /// <summary>Badge tone: a lock wins (busy VM), then the state.</summary>
    public static GuestTone Tone(string? status, string? lockName) => !string.IsNullOrEmpty(lockName)
        ? GuestTone.Busy
        : status switch
        {
            GuestStatuses.Running => GuestTone.Running,
            GuestStatuses.Paused or GuestStatuses.Suspended => GuestTone.Paused,
            _ => GuestTone.Stopped
        };

    /// <summary>TPM state of a running VM: Proxmox only moves it once the VM is stopped.</summary>
    public static bool TpmInUse(GuestDisk disk, bool running)
    {
        ArgumentNullException.ThrowIfNull(disk);
        return running && disk.Key.StartsWith("tpmstate", StringComparison.Ordinal);
    }

    /// <summary>Data disk: no CD drive, no cloud-init, no unused volume, no small EFI / TPM volume.</summary>
    public static bool IsDataDisk(GuestDisk disk)
    {
        ArgumentNullException.ThrowIfNull(disk);
        return disk is { IsCdrom: false, IsCloudInit: false, IsUnused: false, IsEfiOrTpm: false };
    }

    /// <summary>Configured data disks: their count and total size (a disk of unreadable size counts as 0).</summary>
    public static (int Count, long TotalBytes) DataDisks(IEnumerable<GuestDisk> disks)
    {
        ArgumentNullException.ThrowIfNull(disks);
        var data = disks.Where(IsDataDisk).ToList();
        return (data.Count, data.Sum(d => Math.Max(0, d.SizeBytes ?? 0)));
    }
}
