namespace Entities.Models;

/// <summary>
///     What a page shows and where the next click leads: pages of VMs (<see cref="VmId" />), datacenters, nodes
///     (<see cref="Node" />), to read ahead. <see cref="PrefetchRequest.Focus" />: hovered or selected (read first, QEMU agent included).
/// </summary>
public sealed record PrefetchTarget(string DatacenterId, int? VmId = null, string? Node = null);

public sealed record PrefetchRequest(IReadOnlyList<PrefetchTarget> Targets, bool Focus = false);
