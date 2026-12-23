using System.Text.Json.Serialization;

namespace Entities.Models;

/// <summary>Encryption of the Ceph network (messenger v2): preferred mode of the three links.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<CephNetworkState>))]
public enum CephNetworkState
{
    /// <summary>No link prefers "secure": the network is in clear text, only checked by CRC.</summary>
    Crc,

    /// <summary>Only some links prefer "secure" (transition in progress, manual setting).</summary>
    Partial,

    /// <summary>All three links (between daemons, services, clients) accept only "secure": encrypted network (AES-GCM), no clear-text fallback.</summary>
    Secure,

    /// <summary>
    ///     All three links prefer "secure" but one of them still accepts CRC ("secure crc"): a daemon that was not restarted, or that falls back
    ///     to CRC, still talks in clear text; encryption not confirmed.
    /// </summary>
    Preferred
}

/// <summary>
///     Messenger v2 modes read from the Ceph configuration database (GET …/ceph/cfg/value, global section): a key that was never set has
///     Ceph's default value, "crc secure" (CRC preferred, so not encrypted).
/// </summary>
public sealed record CephNetworkEncryptionDto
{
    /// <summary>ms_cluster_mode: links between daemons (OSDs, replication between sites).</summary>
    public string ClusterMode { get; init; } = "crc secure";

    /// <summary>ms_service_mode: modes the daemons accept for clients.</summary>
    public string ServiceMode { get; init; } = "crc secure";

    /// <summary>ms_client_mode: mode requested by clients (VMs through librbd, tools).</summary>
    public string ClientMode { get; init; } = "crc secure";

    public CephNetworkState State { get; init; }
}
