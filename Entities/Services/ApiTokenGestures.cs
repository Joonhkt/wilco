using System.Globalization;

namespace Entities.Services;

/// <summary>
///     Families of actions an API token can perform in production under "Production arming by passkey": each write
///     right of the token opens objects from the number catalog (<see cref="OperationObjects" />, two digits: "11" = any function on a
///     VM, except critical actions). The person's passkey signs these families when the token is created; the connector limits each write
///     of the token to them. A read-only token has none.
/// </summary>
public static class ApiTokenGestures
{
    private static readonly int[] _Guests = [OperationObjects.Vm, OperationObjects.Lxc, OperationObjects.Template];

    private static readonly Dictionary<string, int[]> _ByDomain = new(StringComparer.Ordinal)
    {
        ["vms"] = _Guests,
        ["updates"] = [OperationObjects.Vm, OperationObjects.Lxc],
        ["nodes"] = [OperationObjects.Host, OperationObjects.Cluster],
        ["datacenters"] =
        [
            OperationObjects.Datacenter, OperationObjects.Cluster, OperationObjects.Ceph, OperationObjects.Storage, OperationObjects.Iso,
            OperationObjects.Sdn, OperationObjects.Firewall
        ],
        ["backups"] = [OperationObjects.Pbs, OperationObjects.Storage, .. _Guests],
        [ApiTokenScopes.Tools] = [OperationObjects.Datacenter, OperationObjects.Cluster, OperationObjects.Host, .. _Guests],
        ["planners"] = [OperationObjects.Datacenter, OperationObjects.Host, .. _Guests],
        ["labo"] = [OperationObjects.LaboEnvironment, OperationObjects.LaboModel, .. _Guests],
        ["clients"] = [OperationObjects.Client, OperationObjects.ClientCatalog, .. _Guests]
    };

    /// <summary>Objects that touch a datacenter (Proxmox, PBS): those of "Write everything".</summary>
    private static readonly int[] _All = [.. _ByDomain.Values.SelectMany(o => o).Distinct().Order()];

    /// <summary>True if the token's rights allow writing (null: older token, "All my rights").</summary>
    public static bool Writes(string? scope) =>
        ApiTokenScopes.Parse(scope) is not { } grants || grants.Any(g => g.EndsWith(":w", StringComparison.Ordinal));

    /// <summary>
    ///     Families (two digits, sorted) that the token's rights open for writing; empty for a read-only token. Free
    ///     commands open none: each one is signed separately.
    /// </summary>
    public static IReadOnlyList<string> Families(string? scope)
    {
        if (ApiTokenScopes.Parse(scope) is not { } grants || grants.Contains(ApiTokenScopes.WriteAll))
            return Format(_All);
        var objects = grants.Where(g => g.EndsWith(":w", StringComparison.Ordinal)).Select(g => g[..^2])
            .Select(d => d.StartsWith(ApiTokenScopes.ToolPrefix, StringComparison.Ordinal) ? ApiTokenScopes.Tools : d)
            .SelectMany(d => _ByDomain.GetValueOrDefault(d) ?? []);
        return Format(objects);
    }

    /// <summary>True if <paramref name="gesture" /> is a family: a two-digit object of the catalog.</summary>
    public static bool IsFamily(string? gesture) =>
        gesture is { Length: 2 } && gesture.All(char.IsAsciiDigit) && OperationCodes.IsKnown(gesture + "11");

    private static string[] Format(IEnumerable<int> objects) =>
        [.. objects.Distinct().Order().Select(o => o.ToString("00", CultureInfo.InvariantCulture))];
}
