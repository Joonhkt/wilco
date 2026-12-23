using System.Globalization;
using Entities.Models;
using Entities.Resources;
using Entities.Validation;

namespace Entities.Services;

/// <summary>
///     Bulk snapshot from the inventory, pure core: name suggested by default ("snap-20261022-2314"), name revalidated as Proxmox
///     requires, eligible VMs (never a template) and VMs whose RAM can be included (running QEMU).
/// </summary>
public static class BulkSnapshotRules
{
    /// <summary>Name suggested when the window opens: "snap-YYYYMMDD-HHMM", in the person's local time.</summary>
    public static string DefaultName(DateTimeOffset now) => "snap-" + now.ToString("yyyyMMdd-HHmm", CultureInfo.InvariantCulture);

    /// <summary>Error of the name entered (Proxmox rules, surrounding spaces removed); null if it is suitable.</summary>
    public static string? NameError(string? name) => ProxmoxValidator.SnapshotName(name?.Trim());

    /// <summary>Error of the name entered on a VM page: Proxmox rules, then name already used by one of its snapshots (named in the message).</summary>
    public static string? NameError(string name, IEnumerable<string> existing)
    {
        ArgumentNullException.ThrowIfNull(existing);
        return ProxmoxValidator.SnapshotName(name)
               ?? (existing.Contains(name, StringComparer.Ordinal) ? string.Format(CultureInfo.CurrentCulture, Messages.Error_Snapshot_Exists, name) : null);
    }

    /// <summary>Ticked VMs eligible for the snapshot: a template takes none (Proxmox refuses it).</summary>
    public static IReadOnlyList<GuestSummary> Eligible(IEnumerable<GuestSummary> guests)
    {
        ArgumentNullException.ThrowIfNull(guests);
        return [.. guests.Where(g => !g.IsTemplate)];
    }

    /// <summary>RAM is only included for a running QEMU VM (not a container, nor a stopped VM).</summary>
    public static bool RamApplies(GuestSummary guest)
    {
        ArgumentNullException.ThrowIfNull(guest);
        return guest is { Type: GuestType.Qemu, IsRunning: true };
    }
}
