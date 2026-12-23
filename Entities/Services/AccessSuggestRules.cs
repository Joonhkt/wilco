using Entities.Models;

namespace Entities.Services;

/// <summary>
///     Suggestions of the "Give rights" wizard: from a chosen VM pool, its storages, networks and ISOs. Same name as the pool:
///     checked by default; used by the VMs of the pool: suggested, unchecked; "Keep as an object group" takes the name of the pool.
/// </summary>
public static class AccessSuggestRules
{
    /// <summary>The pool first (checked), then storages, networks and ISOs: checked ones first, then by name.</summary>
    public static SuggestionsDto Suggest(SuggestInput input)
    {
        var items = new List<SuggestedObject>
        {
            new(ObjectMemberType.Pool, AccessRules.PoolScopeId(input.DatacenterId, input.Pool), input.Pool, true, SuggestReason.Pool, input.Guests.Count)
        };
        var dc = input.DatacenterId;

        Add(ObjectMemberType.Storage, input.Storages.Where(s => Same(s, input.Pool)), input.Guests.SelectMany(g => g.Storages.Distinct(StringComparer.Ordinal)),
            s => AccessRules.StorageScopeId(dc, s), s => s);
        Add(ObjectMemberType.Network, input.Networks.Where(n => Same(n.Name, input.Pool)).Select(n => n.Name),
            input.Guests.SelectMany(g => g.Nics.Select(n => n.Bridge).Distinct(StringComparer.Ordinal)), b => NetworkId(input, b), b => b);
        Add(ObjectMemberType.Iso, input.Isos.Where(v => Same(IsoFile(v, withExtension: false), input.Pool)),
            input.Guests.SelectMany(g => g.Isos.Distinct(StringComparer.Ordinal)), v => AccessRules.IsoScopeId(dc, v), v => IsoFile(v, withExtension: true));

        return new SuggestionsDto(dc, input.Pool, input.Guests.Count, input.Pool, items, input.DatacenterName);

        void Add(ObjectMemberType type, IEnumerable<string> sameName, IEnumerable<string> used, Func<string, string> id, Func<string, string> label)
        {
            var count = used.GroupBy(u => u, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
            var same = sameName.ToHashSet(StringComparer.Ordinal);
            items.AddRange(same.Union(count.Keys, StringComparer.Ordinal)
                .Select(key => new SuggestedObject(type, id(key), label(key), same.Contains(key), same.Contains(key) ? SuggestReason.SameName : SuggestReason.UsedByVms,
                    count.GetValueOrDefault(key)))
                .OrderByDescending(o => o.Checked).ThenBy(o => o.Label, StringComparer.CurrentCultureIgnoreCase));
        }
    }

    /// <summary>
    ///     What a VM or container uses, from its raw configuration: disk storages (ideN, sataN, scsiN, virtioN, efidisk0,
    ///     tpmstate0, rootfs, mpN), cards (bridge, VLAN) and ISOs of the CD drives.
    /// </summary>
    public static SuggestGuest Usage(int vmId, string name, IReadOnlyDictionary<string, string> rawConfig)
    {
        var text = string.Join('\n', rawConfig.Select(p => $"{p.Key}: {p.Value}"));
        var parsed = RestoreAccessRules.ParseConfig(text);
        var isos = rawConfig.Where(p => IsDriveKey(p.Key)).Select(p => p.Value.Split(',')[0].Trim())
            .Where(v => v.Contains(":iso/", StringComparison.Ordinal)).Distinct(StringComparer.Ordinal).ToList();
        return new SuggestGuest(vmId, name, parsed.Storages, [.. parsed.Nics.Select(n => new SuggestNic(n.Bridge, n.Tag))], isos);
    }

    private static readonly string[] _DrivePrefixes = ["ide", "sata", "scsi", "virtio"];

    private static bool IsDriveKey(string key) => _DrivePrefixes.Any(p => key.StartsWith(p, StringComparison.Ordinal));

    private static string NetworkId(SuggestInput input, string bridge) =>
        AccessRules.NetworkScopeId(input.DatacenterId, input.Networks.FirstOrDefault(n => string.Equals(n.Name, bridge, StringComparison.Ordinal))?.Zone
                                                       ?? AccessRules.LocalNetworkZone, bridge);

    private static bool Same(string name, string pool) => string.Equals(name, pool, StringComparison.OrdinalIgnoreCase);

    /// <summary>File name of a volume ("cephfs:iso/debian-13.iso" → "debian-13.iso", or "debian-13" without the extension).</summary>
    private static string IsoFile(string volumeId, bool withExtension)
    {
        var file = volumeId[(volumeId.LastIndexOf('/') + 1)..];
        return withExtension || !file.Contains('.', StringComparison.Ordinal) ? file : file[..file.LastIndexOf('.')];
    }
}
