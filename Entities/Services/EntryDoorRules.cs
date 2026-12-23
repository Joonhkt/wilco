using System.Globalization;
using System.Text.Json;
using Entities.Models;

namespace Entities.Services;

/// <summary>
///     Entry doors of wilco to a datacenter (main URL then backup URLs), pure and tested core: during the maintenance of a
///     node, that node goes last (we do not go through the node that restarts), and a datacenter whose only door is this node is
///     flagged before the launch. A node is recognized by its name or one of its addresses known to the inventory.
/// </summary>
public static class EntryDoorRules
{
    /// <summary>Host of an entry URL ("https://10.0.0.1:8006": "10.0.0.1"), null if the URL is unreadable.</summary>
    public static string? HostOf(string url) =>
        Uri.TryCreate(url?.Trim(), UriKind.Absolute, out var uri) && uri.Host.Length > 0 ? uri.Host : null;

    /// <summary>Does the URL target one of these identifiers (short name, full name or address of the node), case-insensitive?</summary>
    public static bool Targets(string url, IEnumerable<string?> identifiers)
    {
        var host = HostOf(url);
        if (host is null)
            return false;
        foreach (var id in identifiers)
        {
            if (string.IsNullOrWhiteSpace(id))
                continue;
            var name = id.Trim();
            if (string.Equals(host, name, StringComparison.OrdinalIgnoreCase)
                || host.StartsWith(name + ".", StringComparison.OrdinalIgnoreCase) && !char.IsDigit(name[0]))
                return true;
        }

        return false;
    }

    /// <summary>
    ///     Order in which the doors are tried (indices in <paramref name="urls" />): the entered order, except the doors that target a node in maintenance,
    ///     put back at the end (they remain a last resort).
    /// </summary>
    public static IReadOnlyList<int> Order(IReadOnlyList<string> urls, IReadOnlyCollection<string> avoided)
    {
        if (avoided.Count == 0 || urls.Count < 2)
            return Enumerable.Range(0, urls.Count).ToList();
        var indices = Enumerable.Range(0, urls.Count).ToList();
        return indices.Where(i => !Targets(urls[i], avoided)).Concat(indices.Where(i => Targets(urls[i], avoided))).ToList();
    }

    /// <summary>
    ///     The note "during its restart, the application goes through…" only holds if the node restarts or stops in this plan: never
    ///     for "Evacuate" or "Bring back" alone.
    /// </summary>
    public static bool Relevant(MaintenanceOperations operations) => (operations & (MaintenanceOperations.Reboot | MaintenanceOperations.Shutdown)) != 0;

    /// <summary>All the doors target this node: if it stops, wilco has no access to the datacenter any more.</summary>
    public static bool IsOnlyDoor(IReadOnlyList<string> urls, IReadOnlyCollection<string> nodeIdentifiers) =>
        urls.Count > 0 && nodeIdentifiers.Count > 0 && urls.All(u => Targets(u, nodeIdentifiers));

    /// <summary>
    ///     Proposed backup URL: that of another node (first known address), with the protocol and port of the main door.
    ///     Null without another address or if the main one is unreadable.
    /// </summary>
    public static string? SuggestFallback(string primaryUrl, IEnumerable<string?> otherAddresses)
    {
        if (!Uri.TryCreate(primaryUrl?.Trim(), UriKind.Absolute, out var primary))
            return null;
        var address = otherAddresses.FirstOrDefault(a => !string.IsNullOrWhiteSpace(a))?.Trim();
        if (address is null)
            return null;
        var host = NetworkAddress.UrlHost(address);
        return string.Create(CultureInfo.InvariantCulture, $"{primary.Scheme}://{host}:{primary.Port}");
    }

    /// <summary>Maximum number of cluster members added by default as entry doors (beyond, the first ones are enough).</summary>
    public const int MaxMemberDoors = 8;

    /// <summary>Members of a cluster (name, address) read from GET /cluster/status ("node" lines with an address); empty if unreadable.</summary>
    public static IReadOnlyList<(string Name, string Ip)> ClusterMembers(JsonElement envelope)
    {
        var data = envelope.ValueKind == JsonValueKind.Object && envelope.TryGetProperty("data", out var d) ? d : envelope;
        if (data.ValueKind != JsonValueKind.Array)
            return [];
        var members = new List<(string Name, string Ip)>();
        foreach (var item in data.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.Object && Text(item, "type") == "node" && Text(item, "name") is { Length: > 0 } name
                && Text(item, "ip") is { Length: > 0 } ip)
                members.Add((name, ip));
        }

        return members;
    }

    /// <summary>
    ///     Fingerprint of the certificate served by the node API (GET /nodes/{node}/certificates/info): pveproxy-ssl.pem if it exists, otherwise
    ///     pve-ssl.pem; null if unreadable.
    /// </summary>
    public static string? ServedFingerprint(JsonElement envelope)
    {
        var data = envelope.ValueKind == JsonValueKind.Object && envelope.TryGetProperty("data", out var d) ? d : envelope;
        if (data.ValueKind != JsonValueKind.Array)
            return null;
        var items = data.EnumerateArray().Where(c => c.ValueKind == JsonValueKind.Object).ToList();
        var served = items.FirstOrDefault(c => Text(c, "filename") == "pveproxy-ssl.pem");
        if (served.ValueKind != JsonValueKind.Object)
            served = items.FirstOrDefault(c => Text(c, "filename") == "pve-ssl.pem");
        return served.ValueKind == JsonValueKind.Object && Text(served, "fingerprint") is { Length: > 0 } fp ? fp.Trim() : null;
    }

    /// <summary>
    ///     Entry doors added by default: the address of each other member of the cluster, with the protocol and port of the main one, if no
    ///     entered door already targets this member and if its certificate can be verified without weakening the TLS policy of the datacenter:
    ///     pinned cluster CA, fingerprint of this member learned through a trusted door (<paramref name="memberFingerprints" />, by address),
    ///     or TLS verification disabled by the administrator. With the system authorities, nothing (the certificate does not carry the IP address).
    /// </summary>
    public static IReadOnlyList<string> MemberUrls(string primaryUrl, IReadOnlyList<string> configuredUrls, IEnumerable<(string Name, string Ip)> members,
        bool caPinned, bool fingerprintPinned, bool verifyTls, IReadOnlyDictionary<string, string> memberFingerprints)
    {
        if (!fingerprintPinned && !caPinned && verifyTls)
            return [];
        var urls = new List<string>();
        foreach (var (name, ip) in members)
        {
            if (urls.Count >= MaxMemberDoors)
                break;
            if (configuredUrls.Any(u => Targets(u, [name, ip])) || !caPinned && verifyTls && !memberFingerprints.ContainsKey(BareHost(ip)))
                continue;
            if (SuggestFallback(primaryUrl, [ip]) is { } url && !urls.Contains(url, StringComparer.OrdinalIgnoreCase))
                urls.Add(url);
        }

        return urls;
    }

    /// <summary>Door added by default (cluster member, <see cref="MemberUrls" />): neither the main URL nor an entered backup URL.</summary>
    public static bool IsMemberDoor(string url, string primaryUrl, IReadOnlyList<string> configuredUrls) =>
        !SameUrl(url, primaryUrl) && !configuredUrls.Any(u => SameUrl(url, u));

    /// <summary>
    ///     Door that counts for the connection state (badge, "silent entry nodes", list of the card): every entered door, and a
    ///     default door only when it answers. The address of a member read in /cluster/status is often that of the cluster network
    ///     (corosync), unreachable from wilco: its silence is not a datacenter outage.
    /// </summary>
    public static bool CountsForStatus(string url, bool answered, string primaryUrl, IReadOnlyList<string> configuredUrls) =>
        answered || !IsMemberDoor(url, primaryUrl, configuredUrls);

    private static bool SameUrl(string a, string b) =>
        string.Equals(a.Trim().TrimEnd('/'), b.Trim().TrimEnd('/'), StringComparison.OrdinalIgnoreCase);

    /// <summary>
    ///     Fingerprint expected from a node reached through <paramref name="host" /> in "pinned fingerprint" mode: the one learned for this
    ///     cluster member, otherwise the pinned fingerprint of the datacenter (main door, entered backup URLs, unknown host).
    /// </summary>
    public static string? ExpectedFingerprint(string? host, string? pinned, IReadOnlyDictionary<string, string> memberFingerprints) =>
        host is { Length: > 0 } h && memberFingerprints.TryGetValue(BareHost(h), out var learned) ? learned : pinned;

    /// <summary>
    ///     Door wilco goes through during the restart of the entry node (maintenance wizard): an entered backup URL that
    ///     targets another node, otherwise the address of another online member, if its certificate can be verified (see <see cref="MemberUrls" />):
    ///     in "pinned fingerprint" mode, only a member of <paramref name="usableMembers" /> (hosts of the default doors of the connector).
    ///     Null if the node is not the entry node, or without another possible door.
    /// </summary>
    public static string? RerouteDoor(string primaryUrl, IReadOnlyList<string> fallbackUrls, IReadOnlyCollection<string> nodeIdentifiers,
        IEnumerable<string?> otherAddresses, bool caPinned, bool fingerprintPinned, bool verifyTls, IReadOnlyCollection<string>? usableMembers = null)
    {
        if (!Targets(primaryUrl, nodeIdentifiers))
            return null;
        if (fallbackUrls.FirstOrDefault(u => !Targets(u, nodeIdentifiers)) is { } configured)
            return configured;
        if (caPinned || !verifyTls)
            return SuggestFallback(primaryUrl, otherAddresses);
        if (!fingerprintPinned)
            return null;
        // Pinned fingerprint without CA: only a member whose fingerprint the connector has learned (default door) can serve.
        var usable = (usableMembers ?? []).Select(BareHost).ToHashSet(StringComparer.Ordinal);
        return SuggestFallback(primaryUrl, otherAddresses.Where(a => a is { Length: > 0 } && usable.Contains(BareHost(a))));
    }

    /// <summary>Hosts of the doors added by default (cluster members whose certificate verifies) among the doors in service.</summary>
    public static IReadOnlyList<string> MemberDoorHosts(IEnumerable<string> doors, string primaryUrl, IReadOnlyList<string> configuredUrls) =>
        [.. doors.Where(d => IsMemberDoor(d, primaryUrl, configuredUrls)).Select(HostOf).OfType<string>().Select(BareHost).Distinct(StringComparer.Ordinal)];

    /// <summary>Host without IPv6 brackets or case, to compare a read address and the host of a URL.</summary>
    public static string BareHost(string host) => host.Trim().Trim('[', ']').ToLowerInvariant();

    private static string? Text(JsonElement item, string name) =>
        item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    /// <summary>
    ///     Transient read failure, expected during the restart of a node: Proxmox not reached (connection refused, timeout) or targeted node not
    ///     reached by the entry node (595 / 596 from pveproxy, "Connection refused" as HTTP reason).
    /// </summary>
    public static bool IsTransient(bool unreachable, int? proxmoxStatus) =>
        unreachable || proxmoxStatus is 595 or 596 or 502 or 503 or 504;
}
