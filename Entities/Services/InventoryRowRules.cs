using Entities.Models;
using static Entities.Localization.Text;

namespace Entities.Services;

/// <summary>
///     Pure core of the inventory rows: status icon and tint, HA agent (LRM) of a node, CPU and RAM meters, key of a Docker
///     host and file name of the export.
/// </summary>
public static class InventoryRowRules
{
    /// <summary>Status icon alone (its label is in the tooltip): circle running, square stopped, pause.</summary>
    public static string StatusIcon(string status) => status switch
    {
        InventoryFigures.Running => "bi-circle-fill",
        InventoryFigures.Stopped => "bi-square-fill",
        InventoryFigures.Paused or "suspended" => "bi-pause-fill",
        _ => "bi-question-circle-fill"
    };

    /// <summary>Status tint ("inv-tone-…" class).</summary>
    public static string StatusTone(string status) => status switch
    {
        InventoryFigures.Running => "running",
        InventoryFigures.Stopped => "stopped",
        InventoryFigures.Paused or "suspended" => "paused",
        _ => "unknown"
    };

    /// <summary>Solid shield of the local HA agent (LRM) of a node, at the head of its group.</summary>
    public static string LrmIcon(string state) => state switch
    {
        "active" => "bi-shield-fill-check text-success",
        "maintenance" => "bi-shield-fill-exclamation text-warning",
        "idle" => "bi-shield text-muted",
        _ => "bi-shield-fill-x text-danger"
    };

    /// <summary>State of the local HA agent (LRM) in plain words; an unknown state stays as Proxmox gives it.</summary>
    public static string LrmLabel(string state) => state switch
    {
        "active" => T("actif"),
        "idle" => T("inactif (aucune ressource HA sur ce nœud)"),
        "maintenance" => T("maintenance (ses ressources sont déplacées)"),
        _ => state
    };

    /// <summary>Meter filled only for a running VM: stopped or template, it is grayed out.</summary>
    public static bool MeterActive(GuestSummary guest)
    {
        ArgumentNullException.ThrowIfNull(guest);
        return guest.IsRunning && !guest.IsTemplate;
    }

    /// <summary>Tooltip of the CPU meter of a row.</summary>
    public static string CpuTitle(GuestSummary guest) => MeterActive(guest)
        ? T("CPU de {0} : {1} vCPU configurés, {2} utilisés", guest.Name, guest.CpuCores, DisplayFormat.WholePercent(guest.CpuUsage))
        : T("CPU de {0} : {1} vCPU configurés, à l'arrêt, pas d'usage", guest.Name, guest.CpuCores);

    /// <summary>Tooltip of the RAM meter of a row (RAM used, never allocated).</summary>
    public static string RamTitle(GuestSummary guest) => MeterActive(guest)
        ? T("RAM de {0} : {1} configurés, {2} utilisés ({3})", guest.Name, DisplayFormat.Bytes(guest.MemTotal), DisplayFormat.Bytes(guest.MemUsed),
            DisplayFormat.WholePercent(DisplayFormat.Ratio(guest.MemUsed, guest.MemTotal)))
        : T("RAM de {0} : {1} configurés, à l'arrêt, pas d'usage", guest.Name, DisplayFormat.Bytes(guest.MemTotal));

    /// <summary>Key of a Docker host (VM of a datacenter), for its folded containers.</summary>
    public static string DockerHostKey(string datacenterId, int vmId) =>
        $"{datacenterId}\u001F{vmId.ToString(System.Globalization.CultureInfo.InvariantCulture)}";

    /// <summary>Datacenter name in a file name: letters and digits kept, the rest as hyphens ("Lyon-Lab").</summary>
    public static string FileSafe(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return string.Join("-", name.Split(Path.GetInvalidFileNameChars().Append(' ').ToArray(), StringSplitOptions.RemoveEmptyEntries));
    }
}
