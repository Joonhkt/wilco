namespace Entities.Constants;

/// <summary>Status of a VM or container as given by Proxmox (/cluster/resources, status/current, qmpstatus).</summary>
public static class GuestStatuses
{
    public const string Running = "running";
    public const string Stopped = "stopped";
    public const string Paused = "paused";
    public const string Suspended = "suspended";

    /// <summary>QMP status of a VM that only waits for the rest of its live copy: Proxmox lists it as running, it does not run.</summary>
    public const string InMigrate = "inmigrate";

    /// <summary>Status of a VM on an unreachable node: Proxmox no longer knows anything about it.</summary>
    public const string Unknown = "unknown";

    public static bool IsRunning(string? status) => status == Running;

    /// <summary>Running or paused: it needs its RAM on the node it goes to, and moves live.</summary>
    public static bool HoldsMemory(string? status) => status is Running or Paused;
}
