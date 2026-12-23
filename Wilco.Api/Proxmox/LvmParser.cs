using System.Text.Json;
using Entities.Services;

namespace Wilco.Api.Proxmox;

/// <summary>
///     Reading of GET /nodes/{node}/disks/lvm: { leaf: 0, children: [ { name: "ceph-…", size, free, lvcount, children: [ { leaf: 1,
///     name: "/dev/sdd", size, free } ] } ] }: each volume group with its physical volumes. An item without a name is ignored.
/// </summary>
internal static class LvmParser
{
    public static IReadOnlyList<LvmGroup> Parse(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("children", out var groups) || groups.ValueKind != JsonValueKind.Array)
            return [];
        return groups.EnumerateArray()
            .Where(g => g.ValueKind == JsonValueKind.Object && JsonRead.Str(g, "name") is { Length: > 0 })
            .Select(g => new LvmGroup(JsonRead.Str(g, "name")!,
                g.TryGetProperty("children", out var pvs) && pvs.ValueKind == JsonValueKind.Array
                    ? pvs.EnumerateArray().Select(pv => JsonRead.Str(pv, "name")).OfType<string>().Where(n => n.Length > 0).ToList()
                    : []))
            .ToList();
    }
}
