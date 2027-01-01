using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Services;
using static Entities.Localization.Text;

namespace Wilco.Api.Proxmox;

/// <summary>Point of GET /nodes/{node}/rrddata (node), all the fields of the page's charts.</summary>
internal sealed record PveNodeRrdSample
{
    public long Time { get; init; }
    public double? Cpu { get; init; }
    public double? IoWait { get; init; }
    public double? LoadAvg { get; init; }
    public double? MemUsed { get; init; }
    public double? MemTotal { get; init; }
    public double? SwapUsed { get; init; }
    public double? SwapTotal { get; init; }
    public double? RootUsed { get; init; }
    public double? RootTotal { get; init; }
    public double? NetIn { get; init; }
    public double? NetOut { get; init; }

    /// <summary>PSI "some" pressures in % of time (pressurecpusome…), Proxmox VE 9 only.</summary>
    public double? PressureCpuSome { get; init; }

    public double? PressureMemorySome { get; init; }
    public double? PressureIoSome { get; init; }
}

/// <summary>
///     Readings of a node's page (pure core, tested on real answers of Proxmox VE 8 and 9): detailed status, history,
///     network, services, subscription, certificates, disks, Ceph of the node, and the node's line in the list. Tolerant reading: numbers
///     sometimes as text ("mhz": "3600.000", "loadavg": ["0.12", …]), 0/1 booleans, fields absent depending on the version.
/// </summary>
internal static partial class NodeParsers
{
    /// <summary>Proxmox's own services, in display order: a stop is critical.</summary>
    private static readonly string[] _EssentialServices =
        ["pve-cluster", "corosync", "pveproxy", "pvedaemon", "pvestatd", "pvescheduler", "pve-ha-lrm", "pve-ha-crm"];

    // ------------------------------------------------------------------ statut (GET /nodes/{node}/status)

    public static NodeStatusDto Status(JsonElement status)
    {
        var cpu = Child(status, "cpuinfo");
        var memory = Child(status, "memory");
        var swap = Child(status, "swap");
        var root = Child(status, "rootfs");
        return new NodeStatusDto
        {
            CpuModel = Text(cpu, "model"),
            Sockets = (int)(Number(cpu, "sockets") ?? 0),
            Cores = (int)(Number(cpu, "cores") ?? 0),
            Threads = (int)(Number(cpu, "cpus") ?? 0),
            Mhz = Number(cpu, "mhz") is > 0 and var mhz ? mhz : null,
            LoadAverage = LoadAverage(status),
            CpuUsage = Number(status, "cpu"),
            IoWait = Number(status, "wait"),
            MemTotal = Bytes(memory, "total"),
            MemUsed = Bytes(memory, "used"),
            SwapTotal = Bytes(swap, "total"),
            SwapUsed = Bytes(swap, "used"),
            KsmShared = Bytes(Child(status, "ksm"), "shared"),
            RootTotal = Bytes(root, "total"),
            RootUsed = Bytes(root, "used"),
            RootAvailable = Number(root, "avail") is { } avail ? (long)avail : Bytes(root, "free"),
            PveVersion = ManagerVersion(Text(status, "pveversion")),
            KernelRelease = KernelVersions.Running(status),
            NoKvm = Hvm(status) == false,
            KernelVersion = Text(status, "kversion"),
            BootMode = BootMode(Child(status, "boot-info")),
            UptimeSeconds = (long)(Number(status, "uptime") ?? 0)
        };
    }

    /// <summary>Processor of a node (GET /nodes/{node}/status, cpuinfo): model and flags of /proc/cpuinfo; null if missing.</summary>
    public static (string? Model, string? Flags) CpuInfo(JsonElement status)
    {
        var cpu = Child(status, "cpuinfo");
        return (Text(cpu, "model"), Text(cpu, "flags"));
    }

    /// <summary>
    ///     Hardware virtualisation of a node (GET /nodes/{node}/status, <c>cpuinfo.hvm</c>: "1" if /proc/cpuinfo carries vmx or svm, which the
    ///     kernel removes when the BIOS turns it off); null if the field is missing (<see cref="NodeKvmRules.ParseHvm" />).
    /// </summary>
    public static bool? Hvm(JsonElement status) => NodeKvmRules.ParseHvm(Text(Child(status, "cpuinfo"), "hvm"));

    /// <summary>
    ///     CPU types accepted by a node (GET /nodes/{node}/capabilities/qemu/cpu: [{ name, vendor, custom }]), custom models
    ///     included ("custom-…").
    /// </summary>
    public static IReadOnlyList<string> CpuTypes(JsonElement capabilities) =>
        capabilities.ValueKind != JsonValueKind.Array
            ? []
            : [.. capabilities.EnumerateArray().Select(m => Text(m, "name")).OfType<string>().Distinct(StringComparer.Ordinal)];

    /// <summary>"pve-manager/9.0.10/deadbeef" → "9.0.10"; a text without a slash is returned as is.</summary>
    public static string? ManagerVersion(string? pveversion)
    {
        if (string.IsNullOrWhiteSpace(pveversion))
            return null;
        var parts = pveversion.Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return parts.Length >= 2 ? parts[1] : pveversion.Trim();
    }

    /// <summary>boot-info (Proxmox 8 and later): "EFI (Secure Boot)", "EFI" or "BIOS".</summary>
    private static string? BootMode(JsonElement? bootInfo) => Text(bootInfo, "mode")?.ToLowerInvariant() switch
    {
        null => null,
        "efi" => Number(bootInfo, "secureboot") is 1 ? "EFI (Secure Boot)" : "EFI",
        "legacy-bios" or "bios" => "BIOS",
        var other => other
    };

    private static IReadOnlyList<double> LoadAverage(JsonElement status)
    {
        if (!status.TryGetProperty("loadavg", out var load) || load.ValueKind != JsonValueKind.Array)
            return [];
        return load.EnumerateArray().Select(AsNumber).OfType<double>().ToList();
    }

    // ------------------------------------------------------------------ historique (GET /nodes/{node}/rrddata)

    /// <summary>Points in time order; a point without any measure (node stopped at that time) is discarded.</summary>
    public static IReadOnlyList<NodeRrdPointDto> Rrd(IEnumerable<PveNodeRrdSample> samples) =>
        samples
            .Where(p => p.Cpu is not null || p.MemUsed is not null || p.NetIn is not null)
            .OrderBy(p => p.Time)
            .Select(p => new NodeRrdPointDto
            {
                Time = DateTimeOffset.FromUnixTimeSeconds(p.Time),
                Cpu = p.Cpu,
                IoWait = p.IoWait,
                LoadAverage = p.LoadAvg,
                MemUsed = p.MemUsed,
                MemTotal = p.MemTotal,
                SwapUsed = p.SwapUsed,
                SwapTotal = p.SwapTotal,
                RootUsed = p.RootUsed,
                RootTotal = p.RootTotal,
                NetIn = p.NetIn,
                NetOut = p.NetOut,
                PressureCpu = p.PressureCpuSome / 100,
                PressureMemory = p.PressureMemorySome / 100,
                PressureIo = p.PressureIoSome / 100
            })
            .ToList();

    // ------------------------------------------------------------------ network (GET /nodes/{node}/network)

    /// <summary>Interfaces (of a node or a PBS): bridges, bonds, VLANs, cards, then the rest; by name within each family. "lo" is discarded.</summary>
    public static IReadOnlyList<NodeInterfaceDto> Network(JsonElement interfaces)
    {
        if (interfaces.ValueKind != JsonValueKind.Array)
            return [];

        var list = new List<NodeInterfaceDto>();
        foreach (var item in PveJson.Objects(interfaces))
        {
            // "iface" under Proxmox VE, "name" under Proxmox Backup Server (same reading for both).
            var name = Text(item, "iface") ?? Text(item, "name");
            if (string.IsNullOrWhiteSpace(name) || name == "lo")
                continue;

            var type = Text(item, "type") ?? "unknown";
            var (vlanId, rawDevice) = Vlan(name, type, Number(item, "vlan-id") ?? Number(item, "vlan_id"), Text(item, "vlan-raw-device") ?? Text(item, "vlan_raw_device"));
            list.Add(new NodeInterfaceDto
            {
                Name = name,
                Type = type,
                Active = Flag(item, "active"),
                Autostart = Flag(item, "autostart"),
                Exists = type is "eth" ? Flag(item, "exists") : item.TryGetProperty("exists", out _) ? Flag(item, "exists") : null,
                Method = Text(item, "method"),
                Cidr = Cidr(Text(item, "cidr"), Text(item, "address"), Text(item, "netmask")),
                Gateway = Text(item, "gateway"),
                Cidr6 = Cidr(Text(item, "cidr6"), Text(item, "address6"), Text(item, "netmask6")),
                Gateway6 = Text(item, "gateway6"),
                BridgePorts = Words(Text(item, "bridge_ports") ?? Text(item, "ovs_ports")),
                VlanAware = Flag(item, "bridge_vlan_aware"),
                BridgeVids = Text(item, "bridge_vids") ?? Text(item, "bridge-vids"),
                BondMode = Text(item, "bond_mode") ?? Text(item, "ovs_bonds"),
                BondPrimary = Text(item, "bond-primary") ?? Text(item, "bond_primary"),
                Slaves = Words(Text(item, "slaves")),
                HashPolicy = Text(item, "bond_xmit_hash_policy") ?? Text(item, "bond-xmit-hash-policy"),
                VlanId = vlanId,
                VlanRawDevice = rawDevice,
                Mtu = Number(item, "mtu") is > 0 and var mtu ? (int)mtu : null,
                Comments = Text(item, "comments")?.Trim() is { Length: > 0 } comments ? comments : null
            });
        }

        return list.OrderBy(i => TypeRank(i.Type)).ThenBy(i => i.Name, StringComparer.Ordinal).ToList();
    }

    /// <summary>
    ///     SDN bridges ("vnet" type of GET /nodes/{node}/network): the VLAN number of the VNet and its alias (otherwise its zone) are added to the line;
    ///     a deleted or unknown VNet keeps its line as is.
    /// </summary>
    public static IReadOnlyList<NodeInterfaceDto> WithVnets(IReadOnlyList<NodeInterfaceDto> interfaces, IEnumerable<SdnVnetDto> vnets)
    {
        var byName = vnets.Where(v => v.Change != SdnChange.Deleted).GroupBy(v => v.Name, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        return interfaces.Select(i => i.Type == "vnet" && byName.TryGetValue(i.Name, out var vnet)
            ? i with
            {
                VlanId = vnet.Tag,
                Comments = i.Comments ?? (string.IsNullOrWhiteSpace(vnet.Alias) ? F(Messages.Noeuds_Network_VnetZone, vnet.Zone) : vnet.Alias.Trim())
            }
            : i).ToList();
    }

    private static int TypeRank(string type) => type switch
    {
        "bridge" or "OVSBridge" => 0,
        "vnet" => 1,
        "bond" or "OVSBond" => 2,
        "vlan" or "OVSIntPort" => 3,
        "eth" or "OVSPort" => 4,
        _ => 5
    };

    /// <summary>Implicit VLAN "vmbr0.20": number and carrier interface taken from the name when Proxmox does not give them.</summary>
    private static (int? Id, string? RawDevice) Vlan(string name, string type, double? id, string? rawDevice)
    {
        if (id is not null || rawDevice is not null)
            return (id is null ? null : (int)id, rawDevice);
        if (type != "vlan" || VlanNameRegex().Match(name) is not { Success: true } match)
            return (null, null);
        return (int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture), match.Groups[1].Value);
    }

    [GeneratedRegex(@"^(.+)\.([0-9]{1,4})$", RegexOptions.CultureInvariant)]
    private static partial Regex VlanNameRegex();

    private static string? Cidr(string? cidr, string? address, string? netmask) =>
        !string.IsNullOrWhiteSpace(cidr) ? cidr
        : string.IsNullOrWhiteSpace(address) ? null
        : string.IsNullOrWhiteSpace(netmask) ? address
        : $"{address}/{netmask}";

    /// <summary>Ports of a bridge or members of an aggregate ("bridge_ports", "slaves"…): separated by space or comma, "none" discarded.</summary>
    internal static IEnumerable<string> PortNames(string? text) =>
        (text ?? "").Split([' ', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Where(p => p != "none");

    private static IReadOnlyList<string> Words(string? value) =>
        string.IsNullOrWhiteSpace(value) || value.Trim() == "none" ? [] : value.Split([' ', ','], StringSplitOptions.RemoveEmptyEntries);

    // ------------------------------------------------------------------ services (GET /nodes/{node}/services)

    /// <summary>Services followed by Proxmox, Proxmox's ones first (in the order of <see cref="_EssentialServices" />), then by name.</summary>
    /// <param name="services">Proxmox answer.</param>
    /// <param name="clustered">The datacenter is a cluster: corosync must be running (on a standalone node, it stays stopped).</param>
    public static IReadOnlyList<NodeServiceDto> Services(JsonElement services, bool clustered)
    {
        if (services.ValueKind != JsonValueKind.Array)
            return [];

        return PveJson.Objects(services)
            .Select(s =>
            {
                var name = Text(s, "service") ?? Text(s, "name") ?? "";
                var state = Text(s, "state") ?? "unknown";
                var active = Text(s, "active-state");
                var unit = Text(s, "unit-state");
                return new NodeServiceDto
                {
                    Name = name,
                    Description = Text(s, "desc"),
                    State = state,
                    ActiveState = active,
                    UnitState = unit,
                    Essential = IsEssential(name),
                    Severity = ServiceSeverity(name, state, active, unit, clustered)
                };
            })
            .Where(s => s.Name.Length > 0)
            .OrderBy(s => s.Essential ? Array.IndexOf(_EssentialServices, s.Name) : _EssentialServices.Length)
            .ThenBy(s => s.Name, StringComparer.Ordinal)
            .ToList();
    }

    public static bool IsEssential(string service) => _EssentialServices.Contains(service, StringComparer.Ordinal);

    /// <summary>
    ///     Failed (systemd "failed"): critical. Stopped while enabled at boot: critical for a Proxmox service,
    ///     warning for the others. A disabled, masked or missing service (chrony or systemd-timesyncd, only one of the two) is not
    ///     reported; nor is corosync on a standalone node.
    /// </summary>
    public static HealthSeverity? ServiceSeverity(string name, string state, string? activeState, string? unitState, bool clustered)
    {
        if (string.Equals(activeState, "failed", StringComparison.OrdinalIgnoreCase))
            return HealthSeverity.Critical;
        if (string.Equals(state, "running", StringComparison.OrdinalIgnoreCase) || !string.Equals(unitState, "enabled", StringComparison.OrdinalIgnoreCase))
            return null;
        if (name == "corosync" && !clustered)
            return null;
        return IsEssential(name) ? HealthSeverity.Critical : HealthSeverity.Warning;
    }

    // ------------------------------------------------------------------ abonnement (GET /nodes/{node}/subscription)

    /// <summary>Subscription without the key or the signature: status, level, product, expiry, message.</summary>
    public static NodeSubscriptionDto Subscription(JsonElement subscription) => new()
    {
        Status = (Text(subscription, "status") ?? "unknown").ToLowerInvariant(),
        Level = Text(subscription, "level")?.ToLowerInvariant() switch
        {
            null or "" => null,
            "c" => "Community",
            "b" => "Basic",
            "s" => "Standard",
            "p" => "Premium",
            var other => other
        },
        ProductName = Text(subscription, "productname"),
        NextDueDate = DateOnly.TryParseExact(Text(subscription, "nextduedate"), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var due)
            ? due
            : null,
        Message = Text(subscription, "message")?.Trim()
    };

    // ------------------------------------------------------------------ certificats (GET /nodes/{node}/certificates/info)

    /// <summary>Certificates of the node at the thresholds of the Health page (a single set of thresholds for the node page and Health).</summary>
    public static IReadOnlyList<NodeCertificateDto> Certificates(JsonElement certificates, DateTimeOffset now, ISettingsService settings)
    {
        // A single set of thresholds, that of the Health page (critical never above the warning, like it).
        ArgumentNullException.ThrowIfNull(settings);
        var warning = (int)settings.GetInteger(HealthSettings.CertificateWarningDays);
        return Certificates(certificates, now, warning, (int)Math.Min(warning, settings.GetInteger(HealthSettings.CertificateCriticalDays)));
    }

    /// <summary>
    ///     Certificates of the node, without the PEM, the interface one first (pveproxy-ssl.pem if it exists, otherwise pve-ssl.pem). Expired or
    ///     under <paramref name="criticalDays" /> days: critical; under <paramref name="warningDays" /> days: warning.
    /// </summary>
    public static IReadOnlyList<NodeCertificateDto> Certificates(JsonElement certificates, DateTimeOffset now, int warningDays, int criticalDays)
    {
        if (certificates.ValueKind != JsonValueKind.Array)
            return [];

        var items = certificates.EnumerateArray().Where(c => c.ValueKind == JsonValueKind.Object && Text(c, "filename") is not null).ToList();
        var served = items.Any(c => Text(c, "filename") == "pveproxy-ssl.pem") ? "pveproxy-ssl.pem" : "pve-ssl.pem";
        return items
            .Select(c =>
            {
                var notAfter = Number(c, "notafter") is { } after ? DateTimeOffset.FromUnixTimeSeconds((long)after) : (DateTimeOffset?)null;
                int? days = notAfter is { } end ? (int)Math.Floor((end - now).TotalDays) : null;
                return new NodeCertificateDto
                {
                    Filename = Text(c, "filename")!,
                    Subject = Text(c, "subject"),
                    Issuer = Text(c, "issuer"),
                    NotBefore = Number(c, "notbefore") is { } before ? DateTimeOffset.FromUnixTimeSeconds((long)before) : null,
                    NotAfter = notAfter,
                    Fingerprint = Text(c, "fingerprint"),
                    SubjectAltNames = c.TryGetProperty("san", out var san) && san.ValueKind == JsonValueKind.Array
                        ? san.EnumerateArray().Select(PveJson.Text).OfType<string>().Select(CertificateRules.ShortName).ToList()
                        : [],
                    Served = Text(c, "filename") == served,
                    DaysLeft = days,
                    Severity = CertificateSeverity(days, warningDays, criticalDays)
                };
            })
            .OrderByDescending(c => c.Served)
            .ThenBy(c => c.Filename, StringComparer.Ordinal)
            .ToList();
    }

    public static HealthSeverity? CertificateSeverity(int? daysLeft, int warningDays, int criticalDays) => daysLeft switch
    {
        null => null,
        var days when days < 0 || days < criticalDays => HealthSeverity.Critical,
        var days when days < warningDays => HealthSeverity.Warning,
        _ => null
    };

    // ------------------------------------------------------------------ disques (GET /nodes/{node}/disks/list, zfs, lvmthin)

    /// <summary>
    ///     Physical disk, with the SMART and wear thresholds of the Health page (<see cref="NodeHealthRules" />, wear thresholds in use:
    ///     <paramref name="thresholds" />, failing that the settings' defaults).
    /// </summary>
    public static NodeDiskDto Disk(PveDisk disk, DiskHealthThresholds? thresholds = null)
    {
        var wearout = NodeHealthRules.Wearout(disk.Wearout);
        var smart = NodeHealthRules.Smart(disk.Health);
        var wear = (thresholds ?? DiskHealthThresholds.Default).Wearout(wearout);
        return new NodeDiskDto
        {
            DevPath = disk.DevPath,
            Model = disk.Model,
            Serial = disk.Serial,
            Vendor = disk.Vendor?.Trim() is { Length: > 0 } vendor ? vendor : null,
            Type = disk.Type,
            Size = disk.Size ?? 0,
            Health = disk.Health,
            Wearout = wearout,
            Used = string.IsNullOrWhiteSpace(disk.Used) ? null : disk.Used,
            OsdId = disk.OsdId is >= 0 ? disk.OsdId : null,
            OsdEncrypted = OsdEncrypted(disk),
            Rpm = disk.Rpm is { } rpm && AsNumber(rpm) is > 0 and var speed ? (int)speed : null,
            SmartSeverity = smart,
            WearoutSeverity = wear,
            Severity = Worst(smart, wear)
        };
    }

    /// <summary>
    ///     OSD of the disk encrypted by Ceph (osdencrypted: 0 or 1, number or text depending on the version); null for a disk without an OSD or if Proxmox
    ///     does not say.
    /// </summary>
    public static bool? OsdEncrypted(PveDisk disk) =>
        disk.OsdId is not >= 0 && disk.OsdIds is null ? null
        : disk.OsdEncrypted is { } value && AsNumber(value) is { } number ? number > 0
        : null;

    public static NodeZfsPoolDto Zfs(PveZfsPool pool) => new()
    {
        Name = pool.Name,
        Size = pool.Size ?? 0,
        Allocated = pool.Alloc ?? 0,
        Free = pool.Free ?? Math.Max(0, (pool.Size ?? 0) - (pool.Alloc ?? 0)),
        Fragmentation = pool.Frag,
        Dedup = pool.Dedup,
        Health = pool.Health,
        Severity = NodeHealthRules.ZfsPool(pool.Health)
    };

    /// <summary>LVM-thin pool, metadata rated with the thresholds in use (<paramref name="thresholds" />, failing that the defaults).</summary>
    public static NodeThinPoolDto Thin(PveLvmThinPool pool, DiskHealthThresholds? thresholds = null)
    {
        var ratio = NodeHealthRules.MetadataRatio(pool);
        return new NodeThinPoolDto
        {
            Name = string.IsNullOrEmpty(pool.Vg) ? pool.Lv : $"{pool.Vg}/{pool.Lv}",
            Size = pool.LvSize ?? 0,
            Used = pool.Used ?? 0,
            MetadataSize = pool.MetadataSize ?? 0,
            MetadataUsed = pool.MetadataUsed ?? 0,
            MetadataRatio = ratio,
            Severity = (thresholds ?? DiskHealthThresholds.Default).Metadata(ratio)
        };
    }

    /// <summary>Ceph seen from a node: its OSDs (CRUSH tree), its monitor, and its manager role ("active", "pending").</summary>
    public static (IReadOnlyList<CephOsdDto> Osds, CephMonDto? Monitor, string? ManagerRole) Ceph(CephOverviewDto overview, string node)
    {
        var osds = overview.Hosts.Where(h => string.Equals(h.Name, node, StringComparison.Ordinal)).SelectMany(h => h.Osds).OrderBy(o => o.Id).ToList();
        var monitor = overview.Monitors.FirstOrDefault(m => string.Equals(m.Name, node, StringComparison.Ordinal));
        var role = string.Equals(overview.Managers.Active, node, StringComparison.Ordinal) ? Messages.Noeuds_Ceph_ManagerActive
            : overview.Managers.Standbys.Contains(node, StringComparer.Ordinal) ? Messages.Noeuds_Ceph_ManagerStandby
            : null;
        return (osds, monitor, role);
    }

    // ------------------------------------------------------------------ line of a node in the list

    /// <summary>
    ///     Line of a node: inventory, versions and updates (update report, <c>null</c> if it was not read), local HA
    ///     agent and CRM master. An offline node has neither version nor update.
    /// </summary>
    public static NodeOverviewDto Overview(NodeSummary node, IReadOnlyList<GuestSummary> guests, NodeUpdatesDto? updates, HaSummaryDto ha,
        string? factsError = null)
    {
        // Version and kernels come from the node status: they remain known when only the package list is unreadable.
        var facts = updates is { Online: true } ? updates : null;
        var read = facts is { Error: null };
        return new NodeOverviewDto
        {
            Summary = node,
            Templates = guests.Count(g => g.IsTemplate && string.Equals(g.Node, node.Name, StringComparison.Ordinal)),
            // Version only (already extracted by the update report; no effect on "9.0.10").
            PveVersion = ManagerVersion(facts?.PveVersion),
            RunningKernel = facts?.RunningKernel,
            InstalledKernel = facts?.InstalledKernel,
            RebootRequired = facts?.RebootRequired == true,
            PendingUpdates = read ? facts!.Packages.Count : null,
            KernelUpdatePending = read && facts!.KernelUpdatePending,
            LrmState = ha.Lrm.TryGetValue(node.Name, out var lrm) ? lrm : null,
            HaMaster = string.Equals(ha.MasterNode, node.Name, StringComparison.Ordinal),
            FactsError = !node.Online ? null : updates?.Error ?? updates?.KernelError ?? factsError
        };
    }

    // ------------------------------------------------------------------ tolerant reading

    private static HealthSeverity? Worst(HealthSeverity? a, HealthSeverity? b) => a is null ? b : b is null ? a : (HealthSeverity)Math.Max((int)a, (int)b);

    private static JsonElement? Child(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var child) && child.ValueKind == JsonValueKind.Object ? child : null;

    internal static string? Text(JsonElement? element, string name) =>
        element is { ValueKind: JsonValueKind.Object } e && e.TryGetProperty(name, out var value) && PveJson.Text(value) is { } text && text.Length > 0
            ? text
            : null;

    internal static double? Number(JsonElement? element, string name) =>
        element is { ValueKind: JsonValueKind.Object } e && e.TryGetProperty(name, out var value) ? AsNumber(value) : null;

    private static long Bytes(JsonElement? element, string name) => Number(element, name) is { } value ? (long)value : 0;

    /// <summary>Proxmox boolean: 1, "1", true.</summary>
    internal static bool Flag(JsonElement element, string name) => Number(element, name) is 1 || (element.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True);

    private static double? AsNumber(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Number when value.TryGetDouble(out var number) => number,
        JsonValueKind.String when double.TryParse(value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var number) => number,
        JsonValueKind.True => 1,
        JsonValueKind.False => 0,
        _ => null
    };
}
