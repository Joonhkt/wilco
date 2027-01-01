using System.Globalization;
using System.Text.RegularExpressions;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using static Entities.Localization.Text;

namespace Entities.Services;

/// <summary>Firmware read in the Redfish inventory (UpdateService/FirmwareInventory): identifier (@odata.id), name, version, update possible.</summary>
public sealed record FirmwareItem(string Id, string Name, string Version, bool Updateable);

/// <summary>Entry of the firmware catalogue (Settings): text searched in the firmware name, latest version, image to install.</summary>
public sealed record FirmwareCatalogEntry(string Match, string Version, string? ImageUri);

/// <summary>Outcome of a Redfish task (TaskService/Tasks): running, done, waiting for a host restart, or failed.</summary>
public enum RedfishTaskOutcome
{
    Running,
    Completed,
    ResetRequired,
    Failed
}

/// <summary>
///     Hardware of a host through its IPMI (iDRAC, iLO, Redfish): pure core, shared by the interface and the API. Firmware families
///     (from their name), version comparison, catalogue of Settings ("BIOS|2.21.0|http://depot/bios.exe ; PERC|52.30.0|…"),
///     table rows (one per family and version), card address (Redfish URL or IPMI host), power and outcome of Redfish tasks.
/// </summary>
public static partial class NodeHardwareRules
{
    /// <summary>Field separator of a catalogue entry.</summary>
    public const char FieldSeparator = '|';

    /// <summary>Root of the Redfish service (DMTF), under the card address.</summary>
    public const string ServiceRoot = "/redfish/v1";

    /// <summary>UDP port of IPMI over the network (RMCP), when the address gives none.</summary>
    public const int IpmiPort = 623;

    [GeneratedRegex(@"\d+(?:\.\d+)+")]
    private static partial Regex DottedVersion();

    [GeneratedRegex(@"\(([A-Z][A-Za-z0-9]{1,7})\)")]
    private static partial Regex Acronym();

    [GeneratedRegex(@"[0-9]+|[A-Za-z]+")]
    private static partial Regex VersionPart();

    // --- Familles ---

    private static readonly (FirmwareCategory Category, string[] Words)[] _Families =
    [
        (FirmwareCategory.Bios, ["BIOS", "System ROM", "UEFI"]),
        (FirmwareCategory.ManagementCard, ["iDRAC", "Remote Access Controller", "iLO", "BMC", "Baseboard Management", "IPMI"]),
        (FirmwareCategory.Disk, ["Disk", "SSD", "NVMe", "Drive ", "HDD", "SAS ", "SATA "]),
        (FirmwareCategory.Controller, ["PERC", "RAID", "Smart Array", "HBA", "Storage Controller", "MegaRAID", "Boss"]),
        (FirmwareCategory.Network, ["Ethernet", "NIC", "Network", "LOM", "Gb ", "GbE", "ConnectX", "Broadcom", "Intel(R) Ethernet", "QLogic"])
    ];

    /// <summary>Family of a firmware from its name; "Disk 0 in Backplane… of RAID Controller" is a disk (disks before controllers).</summary>
    public static FirmwareCategory CategoryOf(string? name)
    {
        var text = $" {name ?? ""} ";
        foreach (var (category, words) in _Families)
        {
            if (words.Any(w => text.Contains(w, StringComparison.OrdinalIgnoreCase)))
                return category;
        }

        return FirmwareCategory.Other;
    }

    // --- Versions ---

    /// <summary>
    ///     Compares two versions: the first dotted version of each ("U46 v2.80 (10/27/2023)" → 2.80, "52.26.0-5179" → 52.26.0),
    ///     otherwise the whole text, part by part (numbers compared as numbers, trailing zeros ignored). Negative: <paramref name="installed" /> older.
    /// </summary>
    public static int Compare(string installed, string latest)
    {
        var (a, b) = (Core(installed), Core(latest));
        var left = VersionPart().Matches(a).Select(m => m.Value).ToList();
        var right = VersionPart().Matches(b).Select(m => m.Value).ToList();
        for (var i = 0; i < Math.Max(left.Count, right.Count); i++)
        {
            var x = i < left.Count ? left[i] : "0";
            var y = i < right.Count ? right[i] : "0";
            var bothNumbers = long.TryParse(x, NumberStyles.None, CultureInfo.InvariantCulture, out var nx) & long.TryParse(y, NumberStyles.None, CultureInfo.InvariantCulture, out var ny);
            var order = bothNumbers ? nx.CompareTo(ny) : string.Compare(x, y, StringComparison.OrdinalIgnoreCase);
            if (order != 0)
                return order;
        }

        return 0;
    }

    /// <summary>Dotted version of the string if it has one, otherwise the string (without surrounding spaces).</summary>
    private static string Core(string version) => DottedVersion().Match(version) is { Success: true } match ? match.Value : version.Trim();

    /// <summary>Up to date (installed at least equal to the latest), to be updated, or unknown (absent from the catalogue).</summary>
    public static FirmwareStatus StatusOf(string installed, string? latest) =>
        string.IsNullOrWhiteSpace(latest) ? FirmwareStatus.Unknown
        : Compare(installed, latest) >= 0 ? FirmwareStatus.UpToDate : FirmwareStatus.Outdated;

    // --- Catalogue ---

    /// <summary>
    ///     Catalogue entries (Settings): one per line or separated by ";", fields "name text|latest version|image URL"
    ///     (optional URL: the firmware is then only compared). An unreadable entry is ignored (<see cref="CatalogError" /> refuses it on input).
    /// </summary>
    public static IReadOnlyList<FirmwareCatalogEntry> ParseCatalog(string? text)
    {
        var entries = new List<FirmwareCatalogEntry>();
        foreach (var raw in Entries(text))
        {
            if (Entry(raw) is { } entry)
                entries.Add(entry);
        }

        return entries;
    }

    /// <summary>First unreadable entry of the catalogue, or null.</summary>
    public static string? CatalogError(string? text) =>
        Entries(text).FirstOrDefault(raw => Entry(raw) is null) is { } bad ? F(Messages.Hardware_CatalogEntry, bad) : null;

    private static IEnumerable<string> Entries(string? text) =>
        (text ?? "").Split([';', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static FirmwareCatalogEntry? Entry(string raw)
    {
        var fields = raw.Split(FieldSeparator, StringSplitOptions.TrimEntries);
        if (fields.Length is < 2 or > 3 || fields[0].Length == 0 || fields[1].Length == 0)
            return null;
        var image = fields.Length == 3 && fields[2].Length > 0 ? fields[2] : null;
        if (image is not null && (!Uri.TryCreate(image, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)))
            return null;
        return new FirmwareCatalogEntry(fields[0], fields[1], image);
    }

    /// <summary>Catalogue entry whose text appears in the firmware name (the longest wins: "PERC H755" before "PERC").</summary>
    public static FirmwareCatalogEntry? Find(IReadOnlyList<FirmwareCatalogEntry> catalog, string name) =>
        catalog.Where(e => name.Contains(e.Match, StringComparison.OrdinalIgnoreCase)).OrderByDescending(e => e.Match.Length).FirstOrDefault();

    // --- Table rows ---

    /// <summary>
    ///     Installed firmware: without the previous or available versions that the card keeps ("Previous-…", "Available-…" of an
    ///     iDRAC), without duplicates (same name, same version).
    /// </summary>
    public static IReadOnlyList<FirmwareItem> Installed(IEnumerable<FirmwareItem> items) =>
    [
        .. items.Where(i => !LastSegment(i.Id).StartsWith("Previous", StringComparison.OrdinalIgnoreCase)
                            && !LastSegment(i.Id).StartsWith("Available", StringComparison.OrdinalIgnoreCase)
                            && !string.IsNullOrWhiteSpace(i.Version))
            .DistinctBy(i => (i.Name.Trim().ToUpperInvariant(), i.Version.Trim()))
    ];

    private static string LastSegment(string id) => id.TrimEnd('/') is var trimmed && trimmed.LastIndexOf('/') is var at and >= 0 ? trimmed[(at + 1)..] : id;

    /// <summary>
    ///     Table rows: one per family, installed version and catalogue entry (eight disks with the same firmware: one row), in
    ///     the order BIOS, IPMI, controllers, disks, network, others.
    /// </summary>
    public static IReadOnlyList<FirmwareRowDto> Rows(IEnumerable<FirmwareItem> items, IReadOnlyList<FirmwareCatalogEntry> catalog) =>
    [
        .. Installed(items)
            .Select(i => (Item: i, Category: CategoryOf(i.Name), Entry: Find(catalog, i.Name)))
            .GroupBy(x => RowKey(x.Category, x.Item, x.Entry))
            .Select(g =>
            {
                var first = g.First();
                var names = g.Select(x => x.Item.Name.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                var status = StatusOf(first.Item.Version, first.Entry?.Version);
                return new FirmwareRowDto
                {
                    Key = g.Key, Category = first.Category, Name = names.Count > 2 ? $"{names[0]} (+{names.Count - 1})" : string.Join(", ", names), Count = g.Count(), Installed = first.Item.Version.Trim(),
                    Latest = first.Entry?.Version, Status = status,
                    CanUpdate = status == FirmwareStatus.Outdated && first.Entry?.ImageUri is not null && g.All(x => x.Item.Updateable)
                };
            })
            .OrderBy(r => r.Category).ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase)
    ];

    /// <summary>Key of a row: family, name ("other" family only), version, catalogue entry.</summary>
    public static string RowKey(FirmwareCategory category, FirmwareItem item, FirmwareCatalogEntry? entry) =>
        string.Join(FieldSeparator, category, category == FirmwareCategory.Other ? item.Name.Trim() : "", item.Version.Trim(), entry?.Match ?? "");

    /// <summary>Firmware of a row (to update it).</summary>
    public static IReadOnlyList<FirmwareItem> ItemsOf(string key, IEnumerable<FirmwareItem> items, IReadOnlyList<FirmwareCatalogEntry> catalog) =>
        [.. Installed(items).Where(i => RowKey(CategoryOf(i.Name), i, Find(catalog, i.Name)) == key)];

    // --- Adresse ---

    /// <summary>
    ///     Redfish root of the card: "10.0.9.14" or "idrac1.example.com" → https://…/redfish/v1; a URL (http(s)://host[:port][/prefix])
    ///     is kept as is, its path serving as a prefix. Null: unreadable address.
    /// </summary>
    public static Uri? RootOf(string? address)
    {
        var text = (address ?? "").Trim();
        if (text.Length == 0 || text.Any(char.IsWhiteSpace))
            return null;
        if (!text.Contains("://", StringComparison.Ordinal))
            text = "https://" + text;
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) || uri.Host.Length == 0
            || uri.Query.Length > 0 || uri.Fragment.Length > 0 || uri.UserInfo.Length > 0)
            return null;
        return new Uri($"{uri.Scheme}://{uri.Authority}{uri.AbsolutePath.TrimEnd('/')}{ServiceRoot}");
    }

    /// <summary>
    ///     Redfish actions that wilco sends to a card (closed list, no. 21): restart of the server and of the card, update of a
    ///     firmware, screenshot of the iDRAC. Any other action (account creation, setting) is refused by the connector.
    /// </summary>
    public static readonly IReadOnlySet<string> CatalogueActions = new HashSet<string>(StringComparer.Ordinal)
    {
        "ComputerSystem.Reset", "Manager.Reset", "UpdateService.SimpleUpdate", "DellLCService.ExportServerScreenShot"
    };

    /// <summary>True if the path targets an action of <see cref="CatalogueActions" /> ("…/Actions/&lt;action&gt;", trailing slash tolerated).</summary>
    public static bool IsCatalogueAction(string? path)
    {
        var segments = (path ?? "").Split(['?', '#'], 2)[0].Split('/', StringSplitOptions.RemoveEmptyEntries);
        return segments.Length >= 2 && segments[^2] == "Actions" && CatalogueActions.Contains(segments[^1]);
    }

    /// <summary>
    ///     URL of a Redfish resource (@odata.id or Location, absolute path "/redfish/v1/…") under the card root: the prefix of
    ///     the address is reused; a resource outside "/redfish/" or of another host is refused (null), the credentials are never sent there.
    /// </summary>
    public static Uri? Resolve(Uri root, string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return null;
        if (Uri.TryCreate(path, UriKind.Absolute, out var absolute) && absolute.Scheme is "http" or "https")
        {
            if (!string.Equals(absolute.Authority, root.Authority, StringComparison.OrdinalIgnoreCase))
                return null;
            path = absolute.PathAndQuery;
        }

        var prefix = root.AbsolutePath[..^ServiceRoot.Length];
        // Link already resolved (address prefix included): kept as is.
        if (prefix.Length > 0 && path.StartsWith(prefix + ServiceRoot, StringComparison.Ordinal))
            path = path[prefix.Length..];
        if (!path.StartsWith(ServiceRoot, StringComparison.Ordinal) || ClimbsUp(path))
            return null;
        return new Uri($"{root.Scheme}://{root.Authority}{prefix}{path}");

        // "%2e%2e" is ".." for the address, and "%252e" for a card that decodes twice.
        static bool ClimbsUp(string link)
        {
            for (var depth = 0; depth < 5; depth++)
            {
                if (link.Contains("..", StringComparison.Ordinal))
                    return true;
                var decoded = Uri.UnescapeDataString(link);
                if (decoded == link)
                    return false;
                link = decoded;
            }

            return true;
        }
    }

    /// <summary>
    ///     Host and UDP port of an IPMI card: "10.0.9.14", "bmc1.example.com" (port 623), "10.0.9.14:6230", "[fd00::14]:623". Null:
    ///     unreadable address (space, scheme, path, account).
    /// </summary>
    public static (string Host, int Port)? IpmiEndpointOf(string? address)
    {
        var text = (address ?? "").Trim();
        if (text.Length == 0 || text.Any(char.IsWhiteSpace) || text.Contains("://", StringComparison.Ordinal) || text.Contains('@', StringComparison.Ordinal) || text.Contains('/', StringComparison.Ordinal))
            return null;
        // IPv6 without brackets or port ("fd00::14"): the whole address.
        if (text.Count(c => c == ':') > 1 && !text.StartsWith('['))
            return System.Net.IPAddress.TryParse(text, out _) ? (text, IpmiPort) : null;
        if (!Uri.TryCreate("ipmi://" + text, UriKind.Absolute, out var uri) || uri.Host.Length == 0 || uri.PathAndQuery is not ("" or "/") || uri.Fragment.Length > 0)
            return null;
        var host = uri.HostNameType == UriHostNameType.IPv6 ? uri.Host.Trim('[', ']') : uri.Host;
        return (host, uri.IsDefaultPort || uri.Port <= 0 ? IpmiPort : uri.Port);
    }

    /// <summary>
    ///     Web console of the card ("Open the console": the recorded address serves as the link, no separate "Hardware console"):
    ///     https://host[:port]; with IPMI, the IPMI port (623) is of no use to the browser. Null: unreadable address.
    /// </summary>
    public static string? ConsoleUrl(ManagementCardKind kind, string? address)
    {
        if (kind != ManagementCardKind.Ipmi)
            return RootOf(address) is { } root ? $"{root.Scheme}://{root.Authority}" : null;
        if (IpmiEndpointOf(address) is not { } endpoint)
            return null;
        return Uri.CheckHostName(endpoint.Host) == UriHostNameType.IPv6 && !endpoint.Host.StartsWith('[') ? $"https://[{endpoint.Host}]" : $"https://{endpoint.Host}";
    }

    /// <summary>Address readable for this type of card: Redfish URL (<see cref="RootOf" />) or IPMI host (<see cref="IpmiEndpointOf" />).</summary>
    public static bool AddressValid(ManagementCardKind kind, string? address) =>
        kind == ManagementCardKind.Ipmi ? IpmiEndpointOf(address) is not null : RootOf(address) is not null;

    /// <summary>Destination of the password (type, normalised address): changing it requires retyping the password. Null: unreadable address.</summary>
    public static string? DestinationOf(ManagementCardKind kind, string? address) =>
        kind == ManagementCardKind.Ipmi
            ? IpmiEndpointOf(address) is { } endpoint ? $"ipmi://{endpoint.Host.ToLowerInvariant()}:{endpoint.Port}" : null
            : RootOf(address) is { } root ? root.GetComponents(UriComponents.SchemeAndServer | UriComponents.Path, UriFormat.Unescaped).ToLowerInvariant() : null;

    /// <summary>
    ///     Same destination (type and normalised address, "https://10.0.0.5/" like "10.0.0.5"): the retained fingerprint remains that of this
    ///     host. Unreadable address: never the same.
    /// </summary>
    public static bool SameDestination(ManagementCardKind kind, string? address, ManagementCardKind otherKind, string? otherAddress) =>
        DestinationOf(kind, address) is { } destination && string.Equals(destination, DestinationOf(otherKind, otherAddress), StringComparison.Ordinal);

    /// <summary>Firmware is read (and updated) through Redfish only; IPMI only gives the power.</summary>
    public static bool ReadsFirmwares(ManagementCardKind kind) => kind != ManagementCardKind.Ipmi;

    // --- Power and tasks ---

    /// <summary>Redfish PowerState ("On", "Off", "PoweringOn", "PoweringOff"); other or absent: unknown.</summary>
    public static HostPowerState PowerOf(string? state) =>
        Enum.GetValues<HostPowerState>().FirstOrDefault(p => string.Equals(p.ToString(), state, StringComparison.OrdinalIgnoreCase), HostPowerState.Unknown);

    /// <summary>Power-on possible: host off and "On" among the offered ResetType values (list absent: assumed offered).</summary>
    public static bool CanPowerOn(HostPowerState power, IReadOnlyCollection<string> allowed) =>
        power == HostPowerState.Off && (allowed.Count == 0 || allowed.Contains("On", StringComparer.OrdinalIgnoreCase));

    /// <summary>Clean shutdown possible: host on and "GracefulShutdown" among the offered ResetType values (list absent: assumed offered).</summary>
    public static bool CanPowerOff(HostPowerState power, IReadOnlyCollection<string> allowed) =>
        power == HostPowerState.On && (allowed.Count == 0 || allowed.Contains("GracefulShutdown", StringComparer.OrdinalIgnoreCase));

    /// <summary>Power read by IPMI (Get Chassis Status, "Current Power State" byte): bit 0 on, otherwise off.</summary>
    public static HostPowerState IpmiPowerOf(byte currentPowerState) => (currentPowerState & 0x01) != 0 ? HostPowerState.On : HostPowerState.Off;

    /// <summary>Restart that applies a pending update: clean first (GracefulRestart), otherwise forced; list absent: clean.</summary>
    public static string RestartType(IReadOnlyCollection<string> allowed) =>
        allowed.Count == 0 ? "GracefulRestart"
        : _RestartTypes.FirstOrDefault(t => allowed.Contains(t, StringComparer.OrdinalIgnoreCase)) ?? "GracefulRestart";

    /// <summary>
    ///     Cold restart of a frozen host (Redfish): "PowerCycle", otherwise "ForceRestart"; list absent: PowerCycle; neither of the two
    ///     offered: null (a clean restart does not succeed on a frozen system).
    /// </summary>
    public static string? ColdRestartType(IReadOnlyCollection<string> allowed)
    {
        ArgumentNullException.ThrowIfNull(allowed);
        return allowed.Count == 0 ? "PowerCycle"
            : _ColdRestartTypes.FirstOrDefault(t => allowed.Contains(t, StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>
    ///     Refusal of the cold restart according to the Proxmox node list: only a listed and offline node passes; absent (wrong name,
    ///     card of a removed node, partial list) or still online, refused: nothing proves it is frozen. Node that the reading of the corosync
    ///     links says is isolated and frozen (<paramref name="frozenByLinks" />): "online" comes from the inventory before the cut, not a refusal.
    /// </summary>
    public static string? PowerCycleRefusal(IEnumerable<NodeSummary> nodes, string node, bool frozenByLinks = false)
    {
        ArgumentNullException.ThrowIfNull(nodes);
        return nodes.FirstOrDefault(n => n.Name == node) switch
        {
            null => F(Messages.Hardware_PowerCycleUnknown, node),
            { Online: true } when !frozenByLinks => F(Messages.Hardware_PowerCycleAnswers, node),
            _ => null
        };
    }

    /// <summary>
    ///     VMs of the node that may be running, to be refused before any cut of its power (shutdown or restart by the card, firmware): any VM
    ///     not stopped, "unknown" included (VM of a node cut off from the cluster but powered on), templates excluded.
    /// </summary>
    public static IReadOnlyList<GuestSummary> GuestsThatMayRun(IEnumerable<GuestSummary> guests, string node)
    {
        ArgumentNullException.ThrowIfNull(guests);
        return [.. guests.Where(g => g.Node == node && !g.IsTemplate && g.Status != GuestStatuses.Stopped)];
    }

    /// <summary>Redfish cold restarts, the most clear-cut first.</summary>
    private static readonly string[] _ColdRestartTypes = ["PowerCycle", "ForceRestart"];

    /// <summary>Redfish restarts, from the cleanest to the most brutal.</summary>
    private static readonly string[] _RestartTypes = ["GracefulRestart", "ForceRestart", "PowerCycle"];

    /// <summary>
    ///     Outcome of a Redfish task (TaskState): finished without error, failed (Exception, Killed, Cancelled, or TaskStatus Critical),
    ///     waiting for a restart (Pending, or ResetRequired message of the Base registry), otherwise running.
    /// </summary>
    public static RedfishTaskOutcome TaskOutcome(string? taskState, string? taskStatus, IEnumerable<string?> messageIds)
    {
        var state = taskState ?? "";
        if (state is "Exception" or "Killed" or "Cancelled" || (state == "Completed" && taskStatus == "Critical"))
            return RedfishTaskOutcome.Failed;
        if (state == "Completed")
            return RedfishTaskOutcome.Completed;
        return state == "Pending" || messageIds.Any(id => id is not null && (id.EndsWith(".ResetRequired", StringComparison.Ordinal) || id == "ResetRequired"))
            ? RedfishTaskOutcome.ResetRequired
            : RedfishTaskOutcome.Running;
    }

    /// <summary>
    ///     Short name of a firmware outside the known families, label of its row: the acronym in parentheses ("Server Platform Services
    ///     (SPS) Firmware" → "SPS"), otherwise the name without a final "Firmware".
    /// </summary>
    public static string ShortName(string name)
    {
        var trimmed = name.Trim();
        if (Acronym().Match(trimmed) is { Success: true } acronym)
            return acronym.Groups[1].Value;
        const string suffix = " Firmware";
        return trimmed.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) && trimmed.Length > suffix.Length ? trimmed[..^suffix.Length].TrimEnd() : trimmed;
    }

    /// <summary>Short name of the card ("iDRAC", "iLO", "Redfish", "IPMI"), label of the row of its firmware.</summary>
    public static string KindName(ManagementCardKind kind) => kind switch
    {
        ManagementCardKind.Idrac => "iDRAC",
        ManagementCardKind.Ilo => "iLO",
        ManagementCardKind.Ipmi => "IPMI",
        _ => "Redfish"
    };
}
