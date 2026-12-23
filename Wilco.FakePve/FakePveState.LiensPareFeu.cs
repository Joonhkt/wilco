using System.Globalization;

namespace Wilco.FakePve;

/// <summary>
///     Links with firewall and reverse proxy (<see cref="FakePveOptions.LinksDemo" />), in the real format: seven VMs at
///     the addresses of the fake Traefik's sites (traefik-01 publishes forgejo, nextcloud, terrakube and uptime; db-01 and redis-01 behind), their
///     ports (ss), their connections (conn=, pgconn=), Traefik in a container, and the firewall of each: rules in order, lists "proxy",
///     "admin" and "apps" of the datacenter, terrakube-01 without a firewall, redis-01 closed to forgejo-01 (inbound policy).
/// </summary>
public sealed partial class FakePveState
{
    private sealed record LinksDemoVm(int VmId, string Name, string Ip, bool Firewall);

    private static readonly LinksDemoVm[] _LinksDemoVms =
    [
        new(320, "traefik-01", "172.21.0.41", true),
        new(321, "forgejo-01", "172.21.0.54", true),
        new(322, "nextcloud-01", "172.21.0.55", true),
        new(323, "terrakube-01", "10.0.110.41", false),
        new(324, "uptime-01", "172.21.0.42", true),
        new(325, "db-01", "172.21.0.60", true),
        new(326, "redis-01", "172.21.0.61", true)
    ];

    /// <summary>Numbers of the scenario VMs, set only with the option (no other VM takes them then).</summary>
    private readonly HashSet<int> _LinksDemoIds = [];

    private void SeedLinksDemo(DateTimeOffset now)
    {
        foreach (var (vm, i) in _LinksDemoVms.Select((v, i) => (v, i)))
        {
            var guest = new FakeGuest
            {
                VmId = vm.VmId, Type = "qemu", Node = _Nodes[i % _Nodes.Count].Name, Status = "running", StartedAt = now.AddHours(-200 - i)
            };
            guest.Config["name"] = vm.Name;
            guest.Config["cores"] = "2";
            guest.Config["sockets"] = "1";
            guest.Config["memory"] = "4096";
            guest.Config["ostype"] = "l26";
            guest.Config["agent"] = "1";
            guest.Config["onboot"] = "1";
            guest.Config["scsi0"] = $"{SharedVmStorage}:vm-{vm.VmId}-disk-0,size=32G";
            guest.Config["net0"] = string.Create(CultureInfo.InvariantCulture, $"virtio=BC:24:11:{Options.Seed:X2}:C{i}:01,bridge=vmbr0,firewall=1");
            guest.Config["ipconfig0"] = $"ip={vm.Ip}/24";
            guest.Config["tags"] = "web";
            _Guests.Add(guest);
            _LinksDemoIds.Add(vm.VmId);
        }
    }

    private bool IsLinksDemo(FakeGuest g) => _LinksDemoIds.Contains(g.VmId);

    private static string LinksDemoIp(string name) => _LinksDemoVms.First(v => v.Name == name).Ip;

    /// <summary>Listening ports of a scenario VM (ss -tlnpH).</summary>
    private static IEnumerable<string> LinksDemoSs(FakeGuest g)
    {
        string Line(int port, string program, int pid) =>
            $"LISTEN 0      511          {"0.0.0.0:" + port.ToString(CultureInfo.InvariantCulture),-20} 0.0.0.0:*    users:((\"{program}\",pid={pid},fd=6))";
        yield return Line(22, "sshd", 801);
        var name = g.Config.GetValueOrDefault("name");
        switch (name)
        {
            case "traefik-01":
                yield return Line(80, "docker-proxy", 2301);
                yield return Line(443, "docker-proxy", 2302);
                break;
            case "forgejo-01":
                yield return Line(3000, "forgejo", 1404);
                break;
            case "nextcloud-01":
                yield return Line(80, "docker-proxy", 2311);
                break;
            case "terrakube-01":
                yield return Line(3000, "docker-proxy", 2321);
                break;
            case "uptime-01":
                yield return Line(3001, "docker-proxy", 2331);
                break;
            case "db-01":
                yield return Line(5432, "postgres", 990);
                break;
            case "redis-01":
                yield return Line(6379, "redis-server", 641);
                break;
        }
    }

    /// <summary>Probe rows (containers, databases, connections) of a scenario VM.</summary>
    private static List<string> LinksDemoProbe(FakeGuest g)
    {
        var ip = g.Config.GetValueOrDefault("ipconfig0")?.Split('=', '/')[1] ?? "";
        var port = 41000 + g.VmId % 1000 * 7;
        string Out(string peer, int peerPort, string program) =>
            $"conn=0      0      {ip}:{port++}    {LinksDemoIp(peer)}:{peerPort.ToString(CultureInfo.InvariantCulture)}    users:((\"{program}\",pid=1204,fd=12))";
        string In(int localPort, string peer, string program) =>
            $"conn=0      0      {ip}:{localPort.ToString(CultureInfo.InvariantCulture)}    {LinksDemoIp(peer)}:{port++}    users:((\"{program}\",pid=990,fd=9))";

        return g.Config.GetValueOrDefault("name") switch
        {
            // Traefik in a container (image from an internal registry: proxy detection does not declare it again, it is already declared through its API).
            "traefik-01" =>
            [
                "docker=traefik|registry.example.com/edge/traefik-build:3.1|0.0.0.0:80->80/tcp, 0.0.0.0:443->443/tcp|edge|traefik|",
                Out("forgejo-01", 3000, "docker-proxy"), Out("nextcloud-01", 80, "docker-proxy"), Out("terrakube-01", 3000, "docker-proxy"),
                Out("uptime-01", 3001, "docker-proxy")
            ],
            "forgejo-01" => ["title=3000 Forgejo", Out("db-01", 5432, "forgejo"), Out("redis-01", 6379, "forgejo")],
            "nextcloud-01" =>
            [
                "docker=nextcloud|nextcloud:29-apache|0.0.0.0:80->80/tcp|nextcloud|app|", Out("db-01", 5432, "php-fpm"), Out("redis-01", 6379, "php-fpm")
            ],
            "terrakube-01" => ["docker=terrakube-ui|azbuilder/terrakube-ui:2.24|0.0.0.0:3000->3000/tcp|terrakube|ui|", Out("db-01", 5432, "java")],
            "uptime-01" => ["docker=uptime-kuma|louislam/uptime-kuma:1|0.0.0.0:3001->3001/tcp|uptime|kuma|"],
            "db-01" =>
            [
                "db=pg postgres", "db=pg forgejo", "db=pg nextcloud", "db=pg terrakube",
                In(5432, "forgejo-01", "postgres"), $"pgconn=postgres: forgejo forgejo {LinksDemoIp("forgejo-01")}({port}) idle",
                In(5432, "nextcloud-01", "postgres"), $"pgconn=postgres: nextcloud nextcloud {LinksDemoIp("nextcloud-01")}({port}) idle",
                In(5432, "terrakube-01", "postgres"), $"pgconn=postgres: terrakube terrakube {LinksDemoIp("terrakube-01")}({port}) idle"
            ],
            "redis-01" => [In(6379, "nextcloud-01", "redis-server")],
            _ => []
        };
    }

    /// <summary>Address lists of the datacenter referenced by the rules of the scenario VMs (set with the initial firewall).</summary>
    private void SeedLinksDemoSets()
    {
        _FwSets["proxy"] = ("Reverse proxy", [new() { ["cidr"] = LinksDemoIp("traefik-01"), ["comment"] = "traefik-01" }]);
        _FwSets["admin"] = ("Administration", [new() { ["cidr"] = "172.21.0.5", ["comment"] = "wilco" }, new() { ["cidr"] = "172.21.9.0/24" }]);
        _FwSets["apps"] = ("Applications",
        [
            new() { ["cidr"] = LinksDemoIp("forgejo-01") }, new() { ["cidr"] = LinksDemoIp("nextcloud-01") }, new() { ["cidr"] = LinksDemoIp("terrakube-01") }
        ]);
    }

    /// <summary>GET …/firewall/options of a scenario VM: enabled (except terrakube-01), inbound refused, outbound allowed.</summary>
    private static Dictionary<string, object?> LinksDemoFirewallOptions(FakeGuest g)
    {
        var options = new Dictionary<string, object?> { ["policy_in"] = "DROP", ["policy_out"] = "ACCEPT" };
        if (_LinksDemoVms.First(v => v.VmId == g.VmId).Firewall)
            options["enable"] = 1;
        return options;
    }

    /// <summary>GET …/firewall/rules of a scenario VM, in order.</summary>
    private static List<Dictionary<string, object?>> LinksDemoFirewallRules(FakeGuest g) =>
        g.Config.GetValueOrDefault("name") switch
        {
            "traefik-01" => [Rule(0, null, macro: "Web", comment: "web"), Rule(1, null, source: "+admin", macro: "SSH", comment: "administration")],
            "forgejo-01" => [Rule(0, null, source: "+admin", macro: "SSH", comment: "administration"), Rule(1, "3000", source: "+proxy", comment: "Forgejo via Traefik")],
            "nextcloud-01" => [Rule(0, null, source: "+proxy", macro: "HTTP", comment: "Nextcloud via Traefik"), Rule(1, null, source: "+admin", macro: "SSH", comment: "administration")],
            "uptime-01" => [Rule(0, "3001", source: "+proxy", comment: "Uptime Kuma via Traefik")],
            "db-01" => [Rule(0, null, source: "+apps", macro: "PostgreSQL", comment: "bases des applications"), Rule(1, null, source: "+admin", macro: "SSH", comment: "administration")],
            "redis-01" => [Rule(0, null, source: "+admin", macro: "SSH", comment: "administration"), Rule(1, "6379", source: "172.21.0.55", comment: "Nextcloud seul")],
            _ => []
        };
}
