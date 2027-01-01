using System.Globalization;

namespace Wilco.FakePve;

/// <summary>
///     Page of a node of the fake cluster (Datacenters page, node page): detailed status, network, services and subscription, in the real
///     Proxmox VE 9 format (cpuinfo and loadavg numbers as text, 0/1 booleans). Deliberate anomalies for the demo: chrony stopped on the
///     second node of the first fake cluster, no subscription on the second.
/// </summary>
public sealed partial class FakePveState
{
    /// <summary>
    ///     Completes GET /nodes/{node}/status (called under the lock): processor (<see cref="Processor" />), load, memory, swap, system disk, KSM, EFI
    ///     boot, real uptime; the last node, already updated (apt/versions), runs pve-manager 9.0.11.
    /// </summary>
    private void AddStatusDetails(string node, Dictionary<string, object?> status)
    {
        var index = _Nodes.FindIndex(n => n.Name == node);
        var n = _Nodes[index];
        var guests = _Guests.Where(g => g.Node == node).ToList();
        var cpu = n.Online ? Math.Round(0.05 + guests.Where(g => g.Status == "running").Sum(g => CpuOf(g) * g.Cores) / n.Cores, 4) : 0;
        var memUsed = n.Online ? n.BaseMem + guests.Sum(g => g.Mem) : 0;
        var load = n.Cores * cpu;

        if (_Nodes.Count > 1 && index == _Nodes.Count - 1 && !NodesOnPve8.ContainsKey(node))
            status["pveversion"] = "pve-manager/9.0.11/c0ffee42";
        status["uptime"] = n.Online ? (long)(DateTimeOffset.UtcNow - n.StartedAt).TotalSeconds : 0;
        status["cpu"] = cpu;
        status["wait"] = LiveIoWait(index, Options.Showcase ? Math.Round(ShowcaseIoWait(index, DateTimeOffset.UtcNow.ToUnixTimeSeconds()), 4) : 0.0021 + index * 0.0013);
        status["idle"] = 0;
        var spec = Options.Showcase ? ServerSpec : (Model: "AMD EPYC 7313P 16-Core Processor", Sockets: 1, CoresPerSocket: n.Cores / 2, Mhz: "2999.998", Memory: n.MaxMem);
        var (model, mhz, flags) = Processor(index, spec.Model, spec.Mhz);
        status["cpuinfo"] = new Dictionary<string, object?>
        {
            ["model"] = model, ["sockets"] = spec.Sockets, ["cores"] = spec.Sockets * spec.CoresPerSocket, ["cpus"] = n.Cores, ["mhz"] = mhz,
            ["hvm"] = Options.NoKvmNodes.Contains(node) ? "0" : "1", ["user_hz"] = 100, ["flags"] = flags
        };
        status["loadavg"] = new[] { load, load * 0.9, load * 0.8 }.Select(l => l.ToString("0.00", CultureInfo.InvariantCulture)).ToArray();
        status["memory"] = new Dictionary<string, object?>
        {
            ["total"] = n.MaxMem, ["used"] = memUsed, ["free"] = n.MaxMem - memUsed, ["available"] = n.MaxMem - memUsed
        };
        var swap = Options.Showcase ? ShowcaseSwap(index) : (index + 1) * (64L << 20);
        status["swap"] = new Dictionary<string, object?> { ["total"] = 8L << 30, ["used"] = swap, ["free"] = (8L << 30) - swap };
        status["rootfs"] = new Dictionary<string, object?> { ["total"] = n.MaxDisk, ["used"] = n.Disk, ["free"] = n.MaxDisk - n.Disk, ["avail"] = n.MaxDisk - n.Disk - (5L << 30) };
        status["ksm"] = new Dictionary<string, object?> { ["shared"] = index * (512L << 20) };
        status["boot-info"] = new Dictionary<string, object?> { ["mode"] = "efi", ["secureboot"] = 1 };
    }

    /// <summary>
    ///     GET /nodes/{node}/network: two network cards in an LACP bond carrying vmbr0 (VLAN aware, node address), a VLAN 20 on vmbr0, a
    ///     third card on vmbr1 (Ceph and migration network, MTU 9000 on both sides) and a free, unplugged card. No "lo", like Proxmox.
    /// </summary>
    internal List<Dictionary<string, object?>> Network(string node)
    {
        lock (_Lock)
        {
            EnsureNode(node);
            if (LiveNetwork(node) is { } live)
                return live;
            var host = 10 + _Nodes.FindIndex(n => n.Name == node) + 1;
            var seed = Options.Seed;
            return
            [
                Eth("eno1", active: true), Eth("eno2", active: true), Eth("eno3", active: true), Eth("eno4", active: false),
                new()
                {
                    ["iface"] = "bond0", ["type"] = "bond", ["method"] = "manual", ["method6"] = "manual", ["families"] = new[] { "inet" }, ["active"] = 1,
                    ["autostart"] = 1, ["slaves"] = "eno1 eno2", ["bond_mode"] = "802.3ad", ["bond_xmit_hash_policy"] = "layer3+4", ["priority"] = 5
                },
                new()
                {
                    ["iface"] = "vmbr0", ["type"] = "bridge", ["method"] = "static", ["method6"] = "manual", ["families"] = new[] { "inet" }, ["active"] = 1,
                    ["autostart"] = 1, ["address"] = $"{SiteNet(seed, 0)}.{host}", ["netmask"] = "24", ["cidr"] = $"{SiteNet(seed, 0)}.{host}/24",
                    ["gateway"] = $"{SiteNet(seed, 0)}.1", ["bridge_ports"] = "bond0", ["bridge_stp"] = "off", ["bridge_fd"] = "0", ["bridge_vlan_aware"] = 1,
                    ["bridge_vids"] = "2-4094", ["comments"] = "Administration et VM\n", ["priority"] = 6
                },
                new()
                {
                    ["iface"] = "vmbr0.20", ["type"] = "vlan", ["method"] = "static", ["method6"] = "manual", ["families"] = new[] { "inet" }, ["active"] = 1,
                    ["autostart"] = 1, ["address"] = $"{SiteNet(seed, 20)}.{host}", ["netmask"] = "24", ["cidr"] = $"{SiteNet(seed, 20)}.{host}/24", ["priority"] = 7
                },
                new()
                {
                    ["iface"] = "vmbr1", ["type"] = "bridge", ["method"] = "static", ["method6"] = "manual", ["families"] = new[] { "inet" }, ["active"] = 1,
                    ["autostart"] = 1, ["address"] = $"{SiteNet(seed, 99)}.{host}", ["netmask"] = "24", ["cidr"] = $"{SiteNet(seed, 99)}.{host}/24", ["bridge_ports"] = "eno3",
                    ["bridge_stp"] = "off", ["bridge_fd"] = "0", ["mtu"] = 9000,
                    ["comments"] = Options.Showcase && seed == 2 ? "Migrations et NFS\n" : "Ceph et migrations\n", ["priority"] = 8
                }
            ];
        }

        static Dictionary<string, object?> Eth(string name, bool active)
        {
            var eth = new Dictionary<string, object?>
            {
                ["iface"] = name, ["type"] = "eth", ["method"] = "manual", ["method6"] = "manual", ["families"] = new[] { "inet" }, ["exists"] = 1,
                ["priority"] = int.Parse(name[^1..], CultureInfo.InvariantCulture)
            };
            // Card of the vmbr1 bridge (MTU 9000): same MTU as it, as Proxmox requires for jumbo frames.
            if (name == "eno3")
                eth["mtu"] = 9000;
            if (active)
                eth["active"] = 1;
            return eth;
        }
    }

    /// <summary>GET /nodes/{node}/services: services monitored by Proxmox; chrony stopped on the second node of the first fake cluster.</summary>
    private readonly HashSet<string> _RestartedServices = new(StringComparer.Ordinal);

    /// <summary>POST /nodes/{node}/services/{service}/restart: the service starts again (chrony, stopped in the demo, comes back).</summary>
    internal void RestartService(string node, string service)
    {
        lock (_Lock)
        {
            EnsureNode(node);
            _RestartedServices.Add($"{node}/{service}");
        }
    }

    internal List<Dictionary<string, object?>> Services(string node)
    {
        lock (_Lock)
        {
            EnsureNode(node);
            var chronyDown = Options.Seed == 1 && _Nodes.Count > 1 && _Nodes[1].Name == node && !_RestartedServices.Contains($"{node}/chrony");
            return
            [
                Service("chrony", "chrony, an NTP client/server", running: !chronyDown),
                Service("corosync", "Corosync Cluster Engine"),
                Service("cron", "Regular background program processing daemon"),
                Service("ksmtuned", "Kernel Samepage Merging (KSM) Tuning Daemon"),
                Service("postfix", "Postfix Mail Transport Agent (instance -)"),
                Service("pve-cluster", "The Proxmox VE cluster filesystem"),
                Service("pve-firewall", "Proxmox VE firewall"),
                Service("pve-ha-crm", "PVE Cluster HA Resource Manager Daemon"),
                Service("pve-ha-lrm", "PVE Local HA Resource Manager Daemon"),
                Service("pvedaemon", "PVE API Daemon"),
                Service("pvefw-logger", "Proxmox VE firewall logger"),
                Service("pveproxy", "PVE API Proxy Server"),
                Service("pvescheduler", "Proxmox VE scheduler"),
                Service("pvestatd", "PVE Status Daemon"),
                Service("qmeventd", "PVE Qemu Event Daemon"),
                Service("spiceproxy", "PVE SPICE Proxy Server"),
                Service("sshd", "OpenBSD Secure Shell server"),
                Service("syslog", "syslog", running: false, unit: "not-found"),
                Service("systemd-journald", "Journal Service", unit: "static"),
                Service("systemd-timesyncd", "systemd-timesyncd", running: false, unit: "not-found")
            ];
        }

        static Dictionary<string, object?> Service(string name, string description, bool running = true, string unit = "enabled") => new()
        {
            ["service"] = name, ["name"] = name, ["desc"] = description, ["state"] = running ? "running" : unit == "not-found" ? "unknown" : "stopped",
            ["active-state"] = running ? "active" : "inactive", ["unit-state"] = unit
        };
    }

    /// <summary>
    ///     GET /nodes/{node}/apt/versions (Sys.Audit) in the real format: Proxmox packages only, OldVersion the installed version, Version the candidate,
    ///     CurrentState "Installed" or "NotInstalled".
    /// </summary>
    internal static List<Dictionary<string, object?>> AptVersions()
    {
        static Dictionary<string, object?> Package(string name, string installed, string candidate, string title) => new()
        {
            ["Package"] = name, ["Title"] = title, ["Description"] = title, ["Origin"] = "Proxmox", ["Priority"] = "optional", ["Section"] = "admin",
            ["Arch"] = "amd64", ["CurrentState"] = "Installed", ["OldVersion"] = installed, ["Version"] = candidate
        };
        var manager = Package("pve-manager", "9.0.10", "9.0.11", "Proxmox Virtual Environment management tools");
        manager["ManagerVersion"] = "9.0.10";
        manager["RunningKernel"] = "6.14.8-2-pve";
        return
        [
            Package("proxmox-ve", "9.0.0", "9.0.0", "Proxmox Virtual Environment"), manager,
            Package("qemu-server", "9.0.16", "9.0.16", "Qemu Server Tools"), Package("pve-qemu-kvm", "10.0.2-4", "10.0.2-4", "Full virtualization on x86 hardware"),
            Package("lxc-pve", "6.0.4-2", "6.0.4-2", "Linux containers userspace tools"), Package("libpve-common-perl", "9.0.9", "9.0.9", "Proxmox VE base library"),
            new() { ["Package"] = "ceph", ["Title"] = "distributed storage", ["Origin"] = "Proxmox", ["CurrentState"] = "NotInstalled", ["Version"] = "19.2.3-pve1" }
        ];
    }

    /// <summary>
    ///     GET /nodes/{node}/subscription (Sys.Audit privilege): active Community subscription on the first fake cluster (the key is in the
    ///     response, as with Proxmox: the application must never pass it on), no subscription on the others.
    /// </summary>
    internal Dictionary<string, object?> Subscription(string node)
    {
        lock (_Lock)
        {
            EnsureNode(node);
            EnsureAllowed($"/nodes/{node}", "Sys.Audit");
            var serverId = string.Create(CultureInfo.InvariantCulture, $"{Options.Seed:X2}{_Nodes.FindIndex(n => n.Name == node):X2}A1B2C3D4E5F60718293A4B5C6D7E");
            const string url = "https://www.proxmox.com/en/proxmox-virtual-environment/pricing";
            if (Options.Seed != 1 || Options.NoSubscription)
                return new Dictionary<string, object?> { ["status"] = "notfound", ["message"] = "There is no subscription key", ["serverid"] = serverId, ["url"] = url };

            var now = DateTimeOffset.UtcNow;
            return new Dictionary<string, object?>
            {
                ["status"] = "active", ["level"] = "c", ["productname"] = "Proxmox VE Community Subscription 1 CPU/year",
                ["key"] = FakeSubscriptionKey, ["serverid"] = serverId, ["sockets"] = 1, ["checktime"] = now.AddDays(-2).ToUnixTimeSeconds(),
                ["regdate"] = now.AddDays(-165).ToString("yyyy-MM-dd 00:00:00", CultureInfo.InvariantCulture),
                ["nextduedate"] = now.AddDays(200).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), ["signature"] = "c2lnbmF0dXJlLWZhY3RpY2U=",
                ["message"] = "Your subscription is active.", ["url"] = url
            };
        }
    }

    /// <summary>Simulated subscription key: present in the Proxmox response, never in the application's (checked by the tests).</summary>
    public const string FakeSubscriptionKey = "pve1c-0f1e2d3c4b";
}

/// <summary>Routes of the node page of the fake Proxmox (FakePveState.Noeuds); status and history: FakePveState, NodeRrd.</summary>
internal static class FakePveNoeudsApi
{
    public static void Map(RouteGroupBuilder api, FakePveState state)
    {
        api.MapGet("/nodes/{node}/network", (string node, string? type) =>
        {
            // Real format: applied VNets only come out on "type=vnet" (or any_bridge), never in the default list; any other
            // "type" (bridge, bond, eth, vlan…) only keeps the network cards of that type.
            if (type == "vnet")
                return FakePveApp.Data(state.Audited($"/nodes/{node}", state.AppliedVnetInterfaces));
            var (network, changes) = state.Audited($"/nodes/{node}", () => state.NetworkView(node));
            if (type == "any_bridge")
                return FakePveApp.Data(network.Where(i => i["type"] is "bridge" or "OVSBridge").Concat(state.AppliedVnetInterfaces()).ToList(), "changes", changes);
            return FakePveApp.Data(type is { Length: > 0 } ? network.Where(i => Equals(i["type"], type)).ToList() : network, "changes", changes);
        });
        api.MapGet("/nodes/{node}/services", (string node) => FakePveApp.Data(state.Audited($"/nodes/{node}", () => state.Services(node))));
        api.MapPost("/nodes/{node}/services/{service}/restart", (string node, string service) =>
        {
            state.RestartService(node, service);
            return FakePveApp.Data(null);
        });
        api.MapGet("/nodes/{node}/subscription", (string node) => FakePveApp.Data(state.Subscription(node)));
    }
}
