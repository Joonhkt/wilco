using System.Text.Json;
using Entities.Models;

namespace Entities.Services;

/// <summary>
///     Encryption of the Ceph network (msgr2 "secure"): reading of the modes from the configuration database, displayed state, Health item
///     and commands to run. The Proxmox API reads that database (cfg/value) but cannot write it: the switch to "secure crc" is done
///     by hand, without automatically restarting the daemons. Pure core.
/// </summary>
public static class CephNetworkRules
{
    public const string ClusterKey = "ms_cluster_mode";
    public const string ServiceKey = "ms_service_mode";
    public const string ClientKey = "ms_client_mode";

    /// <summary>Ceph value for a key never set: CRC preferred, "secure" accepted.</summary>
    public const string DefaultMode = "crc secure";

    /// <summary>Mode set by "Encrypt the Ceph network": "secure" preferred, CRC still accepted until every daemon has restarted.</summary>
    public const string TargetMode = "secure crc";

    /// <summary>Enforced mode, once every daemon has restarted: "secure" alone, no more cleartext fallback.</summary>
    public const string EnforcedMode = "secure";

    /// <summary>config-keys parameter of GET /nodes/{node}/ceph/cfg/value: the three keys of the global section.</summary>
    public const string ConfigKeys = "global:" + ClusterKey + ";global:" + ServiceKey + ";global:" + ClientKey;

    /// <summary>
    ///     Modes read from the cfg/value response (<c>{ global: { ms_cluster_mode: "secure crc" } }</c>); missing key: default value.
    ///     Response that is not an object: null (not read).
    /// </summary>
    public static CephNetworkEncryptionDto? Read(JsonElement? values)
    {
        if (values is not { ValueKind: JsonValueKind.Object } root)
            return null;
        var global = root.TryGetProperty("global", out var section) && section.ValueKind == JsonValueKind.Object ? section : (JsonElement?)null;
        string Mode(string key) => global is { } g && g.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String
                                   && Normalize(value.GetString()) is { Length: > 0 } mode
            ? mode
            : DefaultMode;
        return Of(Mode(ClusterKey), Mode(ServiceKey), Mode(ClientKey));
    }

    /// <summary>Modes and the resulting state.</summary>
    public static CephNetworkEncryptionDto Of(string cluster, string service, string client)
    {
        var modes = new[] { cluster, service, client };
        var secure = modes.Count(PrefersSecure);
        return new CephNetworkEncryptionDto
        {
            ClusterMode = cluster, ServiceMode = service, ClientMode = client,
            State = modes.All(Enforces) ? CephNetworkState.Secure
                : secure switch { 3 => CephNetworkState.Preferred, 0 => CephNetworkState.Crc, _ => CephNetworkState.Partial }
        };
    }

    /// <summary>The first mode in the list is the preferred one ("secure crc": encrypted; "crc secure" or "crc": cleartext).</summary>
    public static bool PrefersSecure(string? mode) =>
        Normalize(mode).Split(' ', StringSplitOptions.RemoveEmptyEntries) is { Length: > 0 } modes && modes[0] == "secure";

    /// <summary>"secure" alone: no cleartext fallback possible ("secure crc" still accepts CRC).</summary>
    public static bool Enforces(string? mode) => Normalize(mode) == EnforcedMode;

    /// <summary>
    ///     "Ceph network not encrypted between sites" Health item: at least two sites and replication between daemons (ms_cluster_mode) not
    ///     enforced as "secure"; "secure crc" keeps it (encryption preferred, not confirmed); modes not read: nothing.
    /// </summary>
    public static bool NeedsHealthInfo(CephOverviewDto overview)
    {
        ArgumentNullException.ThrowIfNull(overview);
        return overview.Network is { } network && !Enforces(network.ClusterMode) && CephSiteRules.SiteCount(overview.Hosts) >= 2;
    }

    /// <summary>Commands to run on a cluster node (root shell): the three modes to "secure crc", without a restart.</summary>
    public static IReadOnlyList<string> Commands() =>
        [.. new[] { ClusterKey, ServiceKey, ClientKey }.Select(key => $"ceph config set global {key} \"{TargetMode}\"")];

    /// <summary>
    ///     Commands to enforce encryption, once every daemon has restarted in "secure crc": the three modes to "secure" alone (no more
    ///     cleartext fallback), without a restart.
    /// </summary>
    public static IReadOnlyList<string> EnforceCommands() =>
        [.. new[] { ClusterKey, ServiceKey, ClientKey }.Select(key => $"ceph config set global {key} {EnforcedMode}")];

    /// <summary>Spaces collapsed, lowercase: "Secure,  crc" and "secure crc" are equivalent (Ceph accepts a space or a comma).</summary>
    private static string Normalize(string? mode) =>
        string.Join(' ', (mode ?? "").ToLowerInvariant().Split([' ', ',', ';', '\t'], StringSplitOptions.RemoveEmptyEntries));
}
