namespace Entities.Models;

/// <summary>
///     "Reconnect" / "Disconnect" a network card of a VM or a container (VM page, Resources › Network): the
///     <c>link_down</c> of its <c>netN</c> line, the rest of the line kept. <see cref="Connected" />: the desired state.
/// </summary>
public sealed record GuestNicLinkRequest
{
    public bool Connected { get; init; }
}

/// <summary>Running machine that declares the same IP address as the card to reconnect (<see cref="Pool" />: used to filter it by rights, never shown).</summary>
public sealed record NicLinkConflictDto(int VmId, string Name, string? Pool = null);

/// <summary>
///     The targeted card, read for the window (read-only): its state, its declared addresses and the running machines that already declare
///     one of them (a restored copy reconnected next to its original: two machines on the same address).
/// </summary>
public sealed record GuestNicLinkDto
{
    public required string Key { get; init; }

    /// <summary>Card connected (no <c>link_down=1</c>).</summary>
    public bool Connected { get; init; }

    public string? Bridge { get; init; }
    public string? Mac { get; init; }

    /// <summary>Static addresses declared for this card (IP of a container, cloud-init of a VM); empty: DHCP or nothing declared.</summary>
    public IReadOnlyList<string> Ips { get; init; } = [];

    /// <summary>Running machines of the datacenter that declare one of these addresses; empty when the card is already connected.</summary>
    public IReadOnlyList<NicLinkConflictDto> Conflicts { get; init; } = [];

    /// <summary>Other running machines on these addresses that the person is not allowed to see: counted, never named.</summary>
    public int HiddenConflicts { get; init; }
}
