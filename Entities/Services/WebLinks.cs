using System.Globalization;
using Entities.Models;

namespace Entities.Services;

/// <summary>
///     Links to the Proxmox VE / PBS web interfaces. The PVE interface can open an object of the tree from
///     the anchor "#v1:0:=&lt;id&gt;" (id from /cluster/resources: node/pve1, qemu/100, storage/pve1/local).
/// </summary>
public static class WebLinks
{
    /// <summary>
    ///     Search of the Web links page: true if the search is empty or if one of the texts contains it (case-insensitive); the words
    ///     of the search must all be found (in the same text or not).
    /// </summary>
    public static bool MatchesSearch(string? search, IEnumerable<string?> texts)
    {
        var words = (TextRules.Search(search) ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (words.Length == 0)
            return true;
        var all = texts.Where(t => !string.IsNullOrEmpty(t)).ToList();
        return words.All(w => all.Any(t => t!.Contains(w, StringComparison.OrdinalIgnoreCase)));
    }

    public static string Root(string apiUrl) => apiUrl.TrimEnd('/') + "/";

    public static string Node(string apiUrl, string node) => Select(apiUrl, $"node/{node}");

    public static string Guest(string apiUrl, GuestType type, int vmId) =>
        Select(apiUrl, $"{(type == GuestType.Lxc ? "lxc" : "qemu")}/{vmId.ToString(CultureInfo.InvariantCulture)}");

    public static string Storage(string apiUrl, string node, string storage) => Select(apiUrl, $"storage/{node}/{storage}");

    /// <summary>Interface of a node by its address (same scheme and port as the datacenter URL).</summary>
    public static string? NodeDirect(string apiUrl, string? ip)
    {
        if (string.IsNullOrWhiteSpace(ip) || !Uri.TryCreate(apiUrl, UriKind.Absolute, out var uri))
            return null;
        var host = ip.Contains(':', StringComparison.Ordinal) ? $"[{ip}]" : ip;
        return $"{uri.Scheme}://{host}:{uri.Port}/";
    }

    /// <summary>Datastore in the PBS interface.</summary>
    public static string PbsDatastore(string apiUrl, string store) => $"{apiUrl.TrimEnd('/')}/#DataStore-{Uri.EscapeDataString(store)}";

    /// <summary>Proxmox web console (noVNC for a VM, xterm.js for a container), in a new tab.</summary>
    /// <summary>Root shell of a node in the Proxmox interface (xterm.js), opened in a new tab.</summary>
    public static string NodeShell(string uiUrl, string node) =>
        $"{uiUrl.TrimEnd('/')}/?console=shell&xtermjs=1&vmid=0&vmname=&node={Uri.EscapeDataString(node)}&cmd=";

    public static string Console(string uiUrl, GuestType type, int vmId, string name, string node)
    {
        var console = type == GuestType.Lxc ? "lxc&xtermjs=1" : "kvm&novnc=1";
        return $"{uiUrl.TrimEnd('/')}/?console={console}&vmid={vmId.ToString(CultureInfo.InvariantCulture)}&vmname={Uri.EscapeDataString(name)}" +
               $"&node={Uri.EscapeDataString(node)}&resize=off&cmd=";
    }

    // --- Active interface: all links to a datacenter or a PBS go through Ui(), never through the hard-coded main URL ---

    /// <summary>
    ///     Address of the web interface to open for this datacenter or this PBS: the entry URL that answers right now (a fallback URL
    ///     when the main one is down), otherwise the main URL.
    /// </summary>
    public static string Ui(DatacenterDto endpoint) => endpoint.ActiveUrl;

    /// <summary>
    ///     Is the interface address known? It is not for someone who only sees a pool or VMs of the datacenter (the API only
    ///     gives it to whoever reads the whole of it): no link to Proxmox then.
    /// </summary>
    public static bool HasUi(DatacenterDto endpoint) => !string.IsNullOrWhiteSpace(endpoint.ActiveUrl);

    public static string Root(DatacenterDto endpoint) => Root(Ui(endpoint));

    public static string Node(DatacenterDto endpoint, string node) => Node(Ui(endpoint), node);

    public static string Guest(DatacenterDto endpoint, GuestType type, int vmId) => Guest(Ui(endpoint), type, vmId);

    public static string Storage(DatacenterDto endpoint, string node, string storage) => Storage(Ui(endpoint), node, storage);

    public static string? NodeDirect(DatacenterDto endpoint, string? ip) => NodeDirect(Ui(endpoint), ip);

    public static string NodeShell(DatacenterDto endpoint, string node) => NodeShell(Ui(endpoint), node);

    public static string PbsDatastore(DatacenterDto endpoint, string store) => PbsDatastore(Ui(endpoint), store);

    /// <summary>Content tab of a datastore in the PBS interface (groups, snapshots, "Change owner").</summary>
    public static string PbsDatastoreContent(string apiUrl, string store) => PbsDatastore(apiUrl, store) + ":content";

    /// <summary>Root shell of a PBS (xterm.js of its interface, like that of a PVE node), opened in a new tab.</summary>
    public static string PbsShell(string apiUrl) => $"{apiUrl.TrimEnd('/')}/?console=shell&xtermjs=1&node=localhost";

    /// <summary>Tasks of the server in the PBS interface.</summary>
    public static string PbsTasks(string apiUrl) => $"{apiUrl.TrimEnd('/')}/#pbsServerAdministration:tasks";

    private static string Select(string apiUrl, string id) => $"{apiUrl.TrimEnd('/')}/#v1:0:={Uri.EscapeDataString(id)}";

    /// <summary>
    ///     Team tools of the "Web links: team tools" setting: "Name=https://…" separated by commas or lines; an entry
    ///     without a valid http(s) address is ignored.
    /// </summary>
    public static IReadOnlyList<(string Name, string Url)> TeamTools(string? setting) =>
    [
        .. Entries(setting).Where(IsValidEntry).Select(p => (p[0], p[1]))
    ];

    /// <summary>
    ///     First entry of the "Web links: team tools" setting that is not "Name=http(s) address" (it would be ignored silently);
    ///     null if everything parses (or the setting is empty). Check shared by the saving of the setting (front end and API).
    /// </summary>
    public static string? TeamToolsError(string? setting) =>
        Entries(setting).Where(p => !IsValidEntry(p)).Select(p => string.Join('=', p)).FirstOrDefault();

    private static IEnumerable<string[]> Entries(string? setting) =>
        (setting ?? "").Split([',', ';', '\n'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(e => e.Split('=', 2, StringSplitOptions.TrimEntries));

    private static bool IsValidEntry(string[] p) =>
        p.Length == 2 && p[0].Length > 0 && Uri.TryCreate(p[1], UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https";
}
