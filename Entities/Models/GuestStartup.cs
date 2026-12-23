namespace Entities.Models;

/// <summary>
///     Start order of a VM (Proxmox "startup": order, up, down); null: Proxmox value (no order, no pause, forced stop after 180 s).
/// </summary>
public sealed record GuestStartup(int? Order, int? Up, int? Down)
{
    public static GuestStartup None { get; } = new(null, null, null);
}

/// <summary>A VM of the node in the start order ("Start order" window of the page).</summary>
public sealed record StartupSequenceItem(int VmId, string Name, int? Order, int? Up);

/// <summary>Startup order of a VM and that of the other VMs on its node.</summary>
public sealed record GuestStartupDto
{
    public required string Node { get; init; }
    public GuestStartup Startup { get; init; } = GuestStartup.None;

    /// <summary>Under HA: Proxmox ignores the order at startup (HA starts the VM as soon as its node is ready).</summary>
    public bool Ha { get; init; }

    /// <summary>The node's VMs (this one included, templates excluded) in startup order: numbered ones first, then those without an order.</summary>
    public IReadOnlyList<StartupSequenceItem> Sequence { get; init; } = [];

    /// <summary>Other VMs of the node outside the caller's rights (object group): only counted, absent from <see cref="Sequence" />.</summary>
    public int HiddenGuests { get; init; }
}

/// <summary>New startup order; all null: the "startup" key is removed.</summary>
public sealed record GuestStartupRequest
{
    public int? Order { get; init; }
    public int? Up { get; init; }
    public int? Down { get; init; }
}
