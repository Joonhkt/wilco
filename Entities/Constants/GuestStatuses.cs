namespace Entities.Constants;

/// <summary>Status of a VM or container as given by Proxmox (/cluster/resources, status/current, qmpstatus).</summary>
public static class GuestStatuses
{
    public const string Running = "running";
    public const string Stopped = "stopped";
    public const string Paused = "paused";
    public const string Suspended = "suspended";

    /// <summary>Status of a VM on an unreachable node: Proxmox no longer knows anything about it.</summary>
    public const string Unknown = "unknown";

    public static bool IsRunning(string? status) => status == Running;
}
