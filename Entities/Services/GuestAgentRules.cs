using Entities.Models;

namespace Entities.Services;

/// <summary>
///     "agent" option of a VM ("1", "enabled=1,fstrim_cloned_disks=1"): only the switch changes, the other settings are kept.
///     Pure core, tested.
/// </summary>
public static class GuestAgentRules
{
    /// <summary>Value of the "agent" option with the agent enabled or not, the other settings kept.</summary>
    public static string Toggle(string? current, bool enabled)
    {
        var flag = enabled ? "1" : "0";
        var parts = TextRules.CommaList(current).ToList();
        if (parts.Count == 0)
            return flag;
        // The switch is the first element, bare ("1") or named ("enabled=1").
        var index = parts.FindIndex(p => !p.Contains('=', StringComparison.Ordinal) || p.StartsWith("enabled=", StringComparison.Ordinal));
        if (index < 0)
            parts.Insert(0, flag);
        else
            parts[index] = parts[index].Contains('=', StringComparison.Ordinal) ? $"enabled={flag}" : flag;
        return string.Join(',', parts);
    }

    /// <summary>
    ///     Should "Restart now" be offered when changing the agent? Only for a running VM that the person has the right to restart and whose
    ///     restart is allowed: the change then waits for the restart. Otherwise, a simple confirmation.
    /// </summary>
    public static bool OffersRestart(bool running, bool canReboot, bool mayPower) => running && canReboot && mayPower;

    /// <summary>Is the agent enabled in this value of the "agent" option?</summary>
    public static bool IsEnabled(string? value)
    {
        var first = TextRules.CommaList(value)
            .FirstOrDefault(p => !p.Contains('=', StringComparison.Ordinal) || p.StartsWith("enabled=", StringComparison.Ordinal));
        return first is "1" or "enabled=1";
    }

    /// <summary>
    ///     Missing agent of a VM read by the Network report: option disabled (<see cref="InventoryFigures.AgentOff" />), or enabled without an
    ///     answer (<see cref="InventoryFigures.AgentSilent" />); null for a container, an unreadable configuration or an agent that answers.
    /// </summary>
    public static string? Gap(NetworkGuestFacts guest)
    {
        ArgumentNullException.ThrowIfNull(guest);
        if (guest.Type != GuestType.Qemu || guest.ConfigUnread || guest.Agent is null)
            return null;
        return guest.Agent == false ? InventoryFigures.AgentOff : guest.AgentSilent ? InventoryFigures.AgentSilent : null;
    }

    /// <summary>VMs without an agent in a datacenter (last reading of the Network report, no call to Proxmox), in VMID order.</summary>
    public static IReadOnlyList<GuestAgentGapDto> Gaps(NetworkDatacenterFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        return [.. facts.Guests.Select(g => (g.VmId, Gap: Gap(g))).Where(g => g.Gap is not null).OrderBy(g => g.VmId).Select(g => new GuestAgentGapDto(g.VmId, g.Gap!))];
    }
}
