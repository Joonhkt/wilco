namespace Wilco.Api.Proxmox;

/// <summary>GET /pools: a resource pool (identifier and comment).</summary>
internal sealed record PvePoolListItem
{
    public string PoolId { get; init; } = "";
    public string? Comment { get; init; }
}
