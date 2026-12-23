namespace Entities.Models;

/// <summary>
///     Row of <c>GET /nodes/{node}/{qemu|lxc}/{vmid}/pending</c>, in Proxmox format: the key, its current value (absent for an
///     added key), its value at the next reboot (<c>pending</c>) and its pending removal (<c>delete</c>).
/// </summary>
public sealed record PendingConfigItem(string Key, string? Value, string? Pending, bool Delete);

/// <summary>
///     Pending config changes of a running VM (applied by Proxmox at the next reboot): VM page, Resources box.
///     <see cref="Readable" /> false: the read failed (a grey line in Resources, nothing elsewhere).
/// </summary>
public sealed record PendingConfigDto
{
    public bool Readable { get; init; } = true;

    /// <summary>Only the changes (key with <c>pending</c> or <c>delete</c>), in the order of the Resources card.</summary>
    public IReadOnlyList<PendingConfigItem> Changes { get; init; } = [];
}

/// <summary>"Keep current" (Reboot window of the page): the pending change of this key is cancelled (revert).</summary>
public sealed record PendingRevertRequest(string Key);
