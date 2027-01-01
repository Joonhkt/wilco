using System.Text.Json;
using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Proxmox;

/// <summary>
///     Reads of "New pool" and "New CephFS": GET /nodes/{node}/ceph/mds (name, host, state), /ceph/fs (name) and
///     /ceph/rules (name). An entry without a name is ignored; a response that is not a list gives an empty list.
/// </summary>
internal static class CephCreateParsers
{
    public static IReadOnlyList<CephMdsDto> Mds(JsonElement data) =>
    [
        .. PveJson.Objects(data).Select(entry => JsonRead.Text(JsonRead.Prop(entry, "name")) is { Length: > 0 } name
            ? new CephMdsDto { Name = name, Host = JsonRead.Text(JsonRead.Prop(entry, "host")), State = JsonRead.Text(JsonRead.Prop(entry, "state")) }
            : null).OfType<CephMdsDto>()
    ];

    /// <summary>Names of a Proxmox list (CephFS, CRUSH rules), without duplicates, sorted.</summary>
    public static IReadOnlyList<string> Names(JsonElement data) =>
    [
        .. PveJson.Objects(data).Select(entry => JsonRead.Text(JsonRead.Prop(entry, "name"))).OfType<string>().Where(n => n.Length > 0)
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)
    ];

    /// <summary>Each CephFS with every pool that goes with it: "data_pool" is only the first of "data_pools".</summary>
    public static IReadOnlyList<CephFileSystemPools> FileSystems(JsonElement data) =>
    [
        .. PveJson.Objects(data).Where(entry => JsonRead.Str(entry, "name") is { Length: > 0 }).Select(entry =>
        {
            var pools = entry.TryGetProperty("data_pools", out var all) && all.ValueKind == JsonValueKind.Array
                ? all.EnumerateArray().Where(p => p.ValueKind == JsonValueKind.String).Select(p => p.GetString()!).ToList()
                : [];
            if (pools.Count == 0 && JsonRead.Str(entry, "data_pool") is { } first)
                pools.Add(first);
            if (JsonRead.Str(entry, "metadata_pool") is { } metadata)
                pools.Add(metadata);
            return new CephFileSystemPools(JsonRead.Str(entry, "name")!, pools);
        })
    ];
}

/// <summary>A CephFS and its pools: data pools, then the metadata pool.</summary>
internal sealed record CephFileSystemPools(string Name, IReadOnlyList<string> Pools);
