using System.Globalization;
using Entities.Resources;

namespace Entities.Services;

/// <summary>Diagnosis of an inactive Proxmox storage: service port according to the type, then the cause in one line from the ping and the
/// port.</summary>
public static class StorageProbeRules
{
    /// <summary>Port to probe and service name for a network storage type; null for a type without a network server (then the ping alone tells).</summary>
    public static (int Port, string Service)? Probe(string? type, int? configuredPort) => type?.ToLowerInvariant() switch
    {
        "nfs" => (configuredPort ?? 2049, "NFS"),
        "cifs" => (configuredPort ?? 445, "SMB"),
        "iscsi" => (configuredPort ?? 3260, "iSCSI"),
        "glusterfs" => (configuredPort ?? 24007, "GlusterFS"),
        "pbs" => (configuredPort ?? 8007, "PBS"),
        _ => null
    };

    /// <summary>Server and share targeted by a network storage: "server: /export" (NFS), "//server/share" (CIFS), "server: datastore" (PBS), the
    /// server alone otherwise; null without a server.</summary>
    public static string? Target(string? type, string? server, string? export, string? share, string? datastore)
    {
        if (string.IsNullOrWhiteSpace(server))
            return null;
        return type?.ToLowerInvariant() switch
        {
            "cifs" when !string.IsNullOrWhiteSpace(share) => $"//{server}/{share}",
            "nfs" when !string.IsNullOrWhiteSpace(export) => $"{server} : {export}",
            "pbs" when !string.IsNullOrWhiteSpace(datastore) => $"{server} : {datastore}",
            _ => server
        };
    }

    /// <summary>
    ///     Cause in one line: <paramref name="ping" /> and <paramref name="port" /> (null: not probed or unavailable, e.g. ICMP refused in the
    ///     container). Host missing from the configuration: it is said.
    /// </summary>
    public static string Cause(string storage, string? host, (int Port, string Service)? probe, bool? ping, bool? port)
    {
        if (string.IsNullOrWhiteSpace(host))
            return string.Format(CultureInfo.CurrentCulture, Messages.StorageProbe_NoHost, storage);
        var detail = probe is { } p ? $"{p.Service}, {p.Port}" : "";
        if (port == true)
            return string.Format(CultureInfo.CurrentCulture, Messages.StorageProbe_Reached, storage, host, probe!.Value.Port, probe.Value.Service);
        if (port == false && ping == true)
            return string.Format(CultureInfo.CurrentCulture, Messages.StorageProbe_PortClosed, storage, host, probe!.Value.Port, probe.Value.Service);
        if (port == false)
            return string.Format(CultureInfo.CurrentCulture, Messages.StorageProbe_Down, storage, host, detail);
        // No known port: the ping alone.
        return ping == true
            ? string.Format(CultureInfo.CurrentCulture, Messages.StorageProbe_PingOnly, storage, host)
            : string.Format(CultureInfo.CurrentCulture, Messages.StorageProbe_Down, storage, host, detail);
    }
}
