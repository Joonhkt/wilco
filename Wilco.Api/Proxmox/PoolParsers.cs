using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Proxmox;

/// <summary>Item of GET /pools (PVE 8.1 and later: members included) or answer of GET /pools/{poolid}.</summary>
internal sealed record PvePool
{
    public string? Poolid { get; init; }
    public string? Comment { get; init; }
    public List<PvePoolMember>? Members { get; init; }
}

/// <summary>Member of a pool: VM ("qemu"), container ("lxc") or storage ("storage"), in the /cluster/resources format.</summary>
internal sealed record PvePoolMember
{
    public string? Type { get; init; }
    public int? Vmid { get; init; }
    public string? Name { get; init; }
    public string? Node { get; init; }
    public string? Storage { get; init; }
}

/// <summary>Proxmox pools into pools of the page (pure core, tested): VMs by number, storages once each (one per node in Proxmox).</summary>
internal static class PoolParsers
{
    public static ResourcePoolDto Pool(string id, PvePool pool)
    {
        ArgumentNullException.ThrowIfNull(pool);
        var members = pool.Members ?? [];
        return new ResourcePoolDto
        {
            Id = id,
            Comment = TextRules.NullIfBlank(pool.Comment),
            Vms =
            [
                .. members.Where(m => m.Type is "qemu" or "lxc" && m.Vmid is > 0).DistinctBy(m => m.Vmid).OrderBy(m => m.Vmid)
                    .Select(m => new ResourcePoolMemberDto(m.Vmid!.Value, string.IsNullOrEmpty(m.Name) ? $"{m.Vmid}" : m.Name, m.Node))
            ],
            Storages = [.. members.Where(m => m.Type == "storage" && !string.IsNullOrEmpty(m.Storage)).Select(m => m.Storage!).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)]
        };
    }
}
