namespace Entities.Models;

/// <summary>Pending apt packages of a Proxmox Backup Server (Reports › Updates, after the datacenters).</summary>
public sealed record PbsUpdatesDto
{
    /// <summary>PBS server (name, protection).</summary>
    public required DatacenterRef Server { get; init; }

    /// <summary>Proxmox Backup Server version ("4.2.1"), null if unreadable.</summary>
    public string? Version { get; init; }

    /// <summary>Running kernel ("6.14.8-2-pve"), null if the token is denied the server state.</summary>
    public string? RunningKernel { get; init; }

    public IReadOnlyList<PackageUpdateDto> Packages { get; init; } = [];

    /// <summary>A new kernel is among the pending packages: a reboot should be planned after the update.</summary>
    public bool KernelUpdatePending { get; init; }

    /// <summary>Packages unreadable (Sys.Audit right missing, server unreachable): the reason, the list staying empty.</summary>
    public string? Error { get; init; }
}
