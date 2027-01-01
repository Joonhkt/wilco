using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Wilco.FakePve;

/// <summary>
///     "Add a node" wizard (new host), SSH key simulated with the script's behaviour: "host-facts" (the host as seen by
///     itself, JSON in the API format), "ntp", "repos", "dns", "nic-names" (reboot 5 s later, for 10 s), "net-apply" / "net-keep" /
///     "net-revert" (plan on standard input, automatic rollback after the delay), "iperf-server" / "iperf", "accounts", "exporter",
///     "tfa-root" (without the TOTP address, never sent to the fake Proxmox) and their removals, "upgrade" of the spare node. Anomalies of the
///     spare node for the demo: cards named enp1s0f0… (eno1… on the members), NTP absent (+4 s) and UTC time zone, a single bridge
///     vmbr0 with no bond or VLAN.
/// </summary>
public sealed partial class FakePveState
{
    /// <summary>Clock lead of the spare node (NTP absent).</summary>
    internal const int SpareClockDriftSeconds = 4;

    /// <summary>NTP servers of the fake cluster members.</summary>
    private static readonly string[] _MemberNtpServers = ["ntp1.demo.example.local", "ntp2.demo.example.local"];

    private static readonly string[] _Inet = ["inet"];

    private readonly Dictionary<string, FakeHostSetup> _HostSetups = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (Dictionary<string, object?> Options, List<Dictionary<string, object?>> Rules)> _HostFirewalls = new(StringComparer.Ordinal);
    private readonly List<(string Id, long Created)> _RootTotp = [];
    private long? _RootRecovery;

    /// <summary>Nodes that entered through "join" (pvecm add): new, without the firewall rules of the original nodes.</summary>
    private readonly HashSet<string> _JoinedNodes = new(StringComparer.Ordinal);

    /// <summary>What the script put on a host (spare node, or member after it has been added).</summary>
    private sealed class FakeHostSetup
    {
        public string Timezone { get; set; } = "Europe/Paris";
        public bool Ntp { get; set; } = true;
        public List<string> NtpServers { get; set; } = [.. _MemberNtpServers];
        public List<string>? Repos { get; set; }
        public (string Search, List<string> Servers)? Dns { get; set; }

        /// <summary>Network of the spare node as long as it is not in the cluster (a member: that of <see cref="Network" />).</summary>
        public List<Dictionary<string, object?>>? Network { get; set; }

        public List<Dictionary<string, object?>>? NetworkBefore { get; set; }
        public DateTimeOffset? RevertAt { get; set; }
        /// <summary>Reboot after "nic-names": the host stops at <see cref="RebootFrom" /> (5 s later, like the script), comes back at <see cref="RebootUntil" />.</summary>
        public DateTimeOffset? RebootFrom { get; set; }

        public DateTimeOffset? RebootUntil { get; set; }
        public bool Upgraded { get; set; }
        public HashSet<string> Accounts { get; } = new(StringComparer.Ordinal);
        public bool Exporter { get; set; }
        public bool ExporterByWilco { get; set; }
    }

    /// <summary>Host settings; the spare node starts with its anomalies.</summary>
    private FakeHostSetup HostSetup(string node)
    {
        if (_HostSetups.TryGetValue(node, out var setup))
            return setup;
        setup = new FakeHostSetup();
        if (node == SpareName())
        {
            setup.Timezone = "UTC";
            setup.Ntp = false;
            setup.NtpServers = ["2.debian.pool.ntp.org"];
            setup.Network = SpareNetwork();
        }

        _HostSetups[node] = setup;
        return setup;
    }

    /// <summary>Original network of the spare node: four cards enp1s0f0…, vmbr0 on the first one, its address.</summary>
    private List<Dictionary<string, object?>> SpareNetwork()
    {
        var address = string.Create(CultureInfo.InvariantCulture, $"{SiteNet(Options.Seed, 0)}.{10 + _Nodes.Count + 1}");
        var list = Enumerable.Range(0, 4).Select(i => new Dictionary<string, object?>
        {
            ["iface"] = $"enp1s0f{i}", ["type"] = "eth", ["method"] = "manual", ["method6"] = "manual", ["families"] = _Inet, ["exists"] = 1,
            ["active"] = i == 0 ? 1 : null, ["priority"] = i + 1
        }).ToList();
        list.Add(new Dictionary<string, object?>
        {
            ["iface"] = "vmbr0", ["type"] = "bridge", ["method"] = "static", ["method6"] = "manual", ["families"] = _Inet, ["active"] = 1,
            ["autostart"] = 1, ["address"] = address, ["netmask"] = "24", ["cidr"] = $"{address}/24", ["gateway"] = $"{SiteNet(Options.Seed, 0)}.1",
            ["bridge_ports"] = "enp1s0f0", ["bridge_stp"] = "off", ["bridge_fd"] = "0", ["priority"] = 5
        });
        return list;
    }

    /// <summary>The automatic network rollback has happened: the old configuration comes back.</summary>
    private static void TickRevert(FakeHostSetup setup)
    {
        if (setup.RevertAt is { } at && DateTimeOffset.UtcNow >= at && setup.NetworkBefore is { } before)
            (setup.Network, setup.NetworkBefore, setup.RevertAt) = (before, null, null);
    }

    /// <summary>Network of the spare node (tests).</summary>
    public IReadOnlyList<IReadOnlyDictionary<string, object?>> SpareInterfaces()
    {
        lock (_Lock)
        {
            var setup = HostSetup(SpareName());
            TickRevert(setup);
            return setup.Network!.Select(i => (IReadOnlyDictionary<string, object?>)new Dictionary<string, object?>(i)).ToList();
        }
    }

    /// <summary>
    ///     New host command on the spare node or on a member; null: not one of these. Raises a connection
    ///     error during the reboot that follows "nic-names".
    /// </summary>
    private object? OnboardingSsh(string node, string? command, string? input, Func<int, string[], object> answer)
    {
        var parts = (command ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var word = parts.FirstOrDefault() ?? "";
        var argument = parts.Length > 1 ? parts[1] : "";
        var spare = node == SpareName() && _Nodes.All(n => n.Name != node);
        var setup = HostSetup(node);
        TickRevert(setup);
        if (setup is { RebootFrom: { } from, RebootUntil: { } until } && DateTimeOffset.UtcNow >= from)
        {
            if (DateTimeOffset.UtcNow < until)
                throw new FakePveException(500, $"ssh: connect to host {node} port 22: Connection refused");
            (setup.RebootFrom, setup.RebootUntil) = (null, null);
        }

        // Tests: "governor" refused on the new host (Set up interrupted midway, after accounts and exporter).
        if (word == "governor" && node == HostGovernorRefusedOn)
            return answer(3, [$"governor « {argument} » refusé sur {node}"]);
        if (word is not ("host-facts" or "ntp" or "repos" or "dns" or "nic-names" or "net-apply" or "net-keep" or "net-revert" or "iperf-server" or "iperf"
            or "accounts" or "accounts-remove" or "exporter" or "exporter-remove" or "tfa-root" or "tfa-root-remove" or "tfa-recovery") && !(spare && word == "upgrade"))
            return null;
        if (Options.SshScriptVersion < 20 || parts.Length > 2)
            return answer(2, [$"commande refusée : {command}"]);

        switch (word)
        {
            case "host-facts":
                return answer(0, [.. HostFacts(node, spare, setup, argument)]);
            case "ntp":
                var ntp = argument.Split(',');
                if (ntp.Length < 2)
                    return answer(2, [$"commande refusée : {command}"]);
                if (ntp[0] != "_")
                    setup.Timezone = ntp[0];
                (setup.NtpServers, setup.Ntp) = ([.. ntp[1..]], true);
                return answer(0, ["ntp=set"]);
            case "repos":
                setup.Repos = [.. argument.Split(',')];
                return answer(0, ["repos=set"]);
            case "dns":
                var dns = argument.Split(',');
                setup.Dns = (dns[0], [.. dns[1..]]);
                return answer(0, ["dns=set"]);
            case "nic-names" when spare:
                var renames = argument.Split(',').Select(p => p.Split(':')).ToDictionary(p => p[0], p => p[1], StringComparer.Ordinal);
                if (renames.Keys.Any(old => setup.Network!.All(i => (string?)i["iface"] != old)))
                    return answer(3, [$"carte {renames.Keys.First(old => setup.Network!.All(i => (string?)i["iface"] != old))} introuvable sur {node}"]);
                foreach (var iface in setup.Network!)
                {
                    if (renames.TryGetValue((string)iface["iface"]!, out var renamed))
                        iface["iface"] = renamed;
                    foreach (var key in new[] { "bridge_ports", "slaves" })
                        if (iface.GetValueOrDefault(key) is string ports)
                            iface[key] = string.Join(' ', ports.Split(' ').Select(p => renames.GetValueOrDefault(p, p)));
                }

                (setup.RebootFrom, setup.RebootUntil) = (DateTimeOffset.UtcNow.AddSeconds(5), DateTimeOffset.UtcNow.AddSeconds(15));
                return answer(0, [$"renamed={argument}", "reboot=5"]);
            case "net-apply" when spare:
                if (setup.NetworkBefore is not null)
                    return answer(3, [$"réseau déjà appliqué sur {node}, en attente de « Garder »"]);
                var plan = (input ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                if (plan.Length == 0 || !int.TryParse(argument, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds))
                    return answer(2, [$"commande refusée : {command}"]);
                var before = setup.Network!.Select(i => new Dictionary<string, object?>(i)).ToList();
                foreach (var line in plan)
                    ApplyNetLine(setup.Network!, line);
                (setup.NetworkBefore, setup.RevertAt) = (before, DateTimeOffset.UtcNow.AddSeconds(seconds));
                return answer(0, [$"applied={plan.Length}", $"revert={seconds}"]);
            case "net-keep" or "net-revert" when spare:
                if (setup.NetworkBefore is null)
                    return answer(3, [$"aucun réseau en attente sur {node} : l'ancienne configuration est revenue"]);
                if (word == "net-revert")
                    setup.Network = setup.NetworkBefore;
                (setup.NetworkBefore, setup.RevertAt) = (null, null);
                return answer(0, [word == "net-keep" ? "kept=1" : "reverted=1"]);
            case "iperf-server":
                return answer(0, ["iperf-server=5201"]);
            case "iperf":
                var bonded = spare ? setup.Network!.Any(i => (string?)i["type"] == "bond") : true;
                return answer(0, [bonded ? "gbits=9.41" : "gbits=0.94"]);
            case "accounts":
                var created = argument.Split(',').Where(n => n != "root" && setup.Accounts.Add(n)).ToList();
                return answer(0, [.. created.Select(n => $"created={n}")]);
            case "accounts-remove":
                return answer(0, [.. argument.Split(',').Where(setup.Accounts.Remove).Select(n => $"removed={n}")]);
            case "exporter":
                if (setup.Exporter)
                    return answer(0, ["exporter=present"]);
                (setup.Exporter, setup.ExporterByWilco) = (true, true);
                return answer(0, ["exporter=installed"]);
            case "exporter-remove":
                if (!setup.ExporterByWilco)
                    return answer(3, [$"exporteur pas installé par wilco sur {node} : laissé"]);
                (setup.Exporter, setup.ExporterByWilco) = (false, false);
                return answer(0, ["exporter=removed"]);
            case "tfa-root":
                if (argument.Length != 6 || !argument.All(char.IsAsciiDigit))
                    return answer(2, [$"commande refusée : {command}"]);
                var id = string.Create(CultureInfo.InvariantCulture, $"totp-{_RootTotp.Count + 1:x4}c0c0");
                _RootTotp.Add((id, DateTimeOffset.UtcNow.ToUnixTimeSeconds()));
                return answer(0, [$"tfa={id}"]);
            case "tfa-recovery":
                // Pvesh create /access/tfa/root@pam --type recovery, 10 codes returned once; refused if there are some already.
                if (Options.SshScriptVersion < 50 || argument.Length > 0)
                    return answer(2, [$"commande refusée : {command}"]);
                if (_RootRecovery is not null)
                    return answer(3, ["user 'root@pam' already has recovery keys"]);
                _RootRecovery = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                return answer(0, [.. Enumerable.Range(1, 10).Select(i => string.Create(CultureInfo.InvariantCulture, $"recovery={i:x4}-{i * 7919 % 65536:x4}-{i * 104729 % 65536:x4}-c0c0"))]);
            case "tfa-root-remove":
                return _RootTotp.RemoveAll(t => t.Id == argument) > 0
                    ? answer(0, [$"tfa-removed={argument}"])
                    : answer(3, [$"TOTP {argument} pas posé par wilco : laissé"]);
            case "upgrade":
                setup.Upgraded = true;
                return answer(0, ["Reading package lists...", "Calculating upgrade...", "0 upgraded, 0 newly installed, 0 to remove and 0 not upgraded."]);
            default:
                return answer(2, [$"commande refusée : {command}"]);
        }
    }

    /// <summary>"host-facts": the time, then the same JSON as the API (versions, repositories, time, DNS, network), NTP, exporter, pings, PBS.</summary>
    private IEnumerable<string> HostFacts(string node, bool spare, FakeHostSetup setup, string argument)
    {
        var drift = spare && !setup.Ntp ? SpareClockDriftSeconds : 0;
        var now = DateTimeOffset.UtcNow.AddSeconds(drift);
        var member = _Nodes[0].Name;
        string Json(object? value) => JsonSerializer.Serialize(value);
        yield return $"clock={now.ToUnixTimeSeconds()}";
        yield return $"versions={Json(AptVersions(spare ? _Nodes[^1].Name : node))}";
        var repositories = AptRepositories(spare ? member : node);
        yield return $"repositories={Json(setup.Repos is { } repos ? WithRepos(repositories, repos) : repositories)}";
        yield return $"time={Json(new Dictionary<string, object?> { ["time"] = now.ToUnixTimeSeconds(), ["timezone"] = setup.Timezone })}";
        var dns = NodeDns(spare ? member : node);
        if (setup.Dns is { } set)
        {
            dns = new Dictionary<string, object?> { ["search"] = set.Search };
            for (var i = 0; i < set.Servers.Count; i++)
                dns[$"dns{i + 1}"] = set.Servers[i];
        }

        yield return $"dns={Json(dns)}";
        yield return $"network={Json(spare ? setup.Network : Network(node))}";
        yield return $"subscription={(Options.Seed == 1 ? "active" : "notfound")}";
        yield return $"ntp={(setup.Ntp ? 1 : 0)}";
        yield return $"ntp-servers={string.Join(',', setup.NtpServers)}";
        yield return $"exporter={(setup.Exporter ? 1 : 0)}";
        var (pings, pbs) = argument.Split('/', 2) is [var head, var tail] ? (head, tail) : (argument, "");
        foreach (var ip in pings.Split(',', StringSplitOptions.RemoveEmptyEntries))
            yield return $"ping={ip}:{(Answers(ip) || ip.StartsWith("10.0.42", StringComparison.Ordinal) || LinkNetwork(ip) ? "0.305" : "-")}";
        foreach (var host in pbs.Split(',', StringSplitOptions.RemoveEmptyEntries))
            yield return $"tcp={host}:1";
    }

    // Dedicated networks of the next corosync links (172.27.x, like /cluster/config/nodes): reachable from the spare node.
    private static bool LinkNetwork(string ip) => ip.Split('.') is ["172", "27", _, _];

    /// <summary>Repositories set by "repos": the "standard-repos" list follows (status 1 for those, 0 for the others already configured).</summary>
    private static Dictionary<string, object?> WithRepos(Dictionary<string, object?> repositories, List<string> handles)
    {
        var copy = new Dictionary<string, object?>(repositories);
        copy["standard-repos"] = ((IEnumerable<Dictionary<string, object?>>)repositories["standard-repos"]!).Select(r =>
        {
            var repo = new Dictionary<string, object?>(r);
            if (handles.Contains((string)repo["handle"]!))
                repo["status"] = 1;
            else if (repo.ContainsKey("status"))
                repo["status"] = 0;
            return repo;
        }).ToArray();
        return copy;
    }

    /// <summary>A "net-apply" line ("create|update name key=value…") applied to the spare node's network, like pvesh.</summary>
    private static void ApplyNetLine(List<Dictionary<string, object?>> network, string line)
    {
        var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var (create, name) = (parts[0] == "create", parts[1]);
        var iface = network.FirstOrDefault(i => (string?)i["iface"] == name);
        if (iface is null)
        {
            if (!create)
                throw new FakePveException(500, $"interface '{name}' does not exist");
            iface = new Dictionary<string, object?>
            {
                ["iface"] = name, ["method"] = "manual", ["method6"] = "manual", ["families"] = _Inet, ["active"] = 1, ["priority"] = network.Count + 1
            };
            network.Add(iface);
        }

        // Like Proxmox: without "cidr6" in the update, the IPv6 address goes.
        if (!parts.Any(p => p.StartsWith("cidr6=", StringComparison.Ordinal)))
            iface.Remove("cidr6");
        foreach (var pair in parts.Skip(2))
        {
            var (key, value) = (pair[..pair.IndexOf('=', StringComparison.Ordinal)], pair[(pair.IndexOf('=', StringComparison.Ordinal) + 1)..].Replace(',', ' '));
            switch (key)
            {
                case "mtu" or "vlan-id" or "autostart" or "bridge_vlan_aware":
                    iface[key] = int.Parse(value, CultureInfo.InvariantCulture);
                    break;
                case "delete":
                    foreach (var deleted in value.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                        iface.Remove(deleted);
                    break;
                case "cidr":
                    iface["cidr"] = value;
                    iface["address"] = value.Split('/')[0];
                    iface["netmask"] = value.Split('/')[1];
                    iface["method"] = "static";
                    break;
                default:
                    iface[key] = value;
                    break;
            }
        }
    }

    /// <summary>GET /access/tfa: those of the fake cluster, plus the root@pam TOTP set by "tfa-root".</summary>
    internal List<Dictionary<string, object?>> AccessTfaWithRoot()
    {
        lock (_Lock)
        {
            var list = AccessTfa();
            if (_RootTotp.Count > 0 || _RootRecovery is not null)
                list.Add(new Dictionary<string, object?>
                {
                    ["userid"] = "root@pam",
                    ["entries"] = _RootTotp.Select(t => new Dictionary<string, object?>
                    {
                        ["id"] = t.Id, ["type"] = "totp", ["description"] = "wilco", ["created"] = t.Created, ["enable"] = 1
                    }).Concat(_RootRecovery is { } at
                        ? [new Dictionary<string, object?> { ["id"] = "recovery", ["type"] = "recovery", ["description"] = "", ["created"] = at }]
                        : []).ToArray()
                });
            return list;
        }
    }

    /// <summary>Linux accounts created by "accounts" on a host (tests).</summary>
    public IReadOnlyList<string> HostAccounts(string node)
    {
        lock (_Lock)
            return [.. HostSetup(node).Accounts.Order(StringComparer.Ordinal)];
    }

    /// <summary>Prometheus exporter put on a host (tests).</summary>
    public bool HostExporter(string node)
    {
        lock (_Lock)
            return HostSetup(node).Exporter;
    }

    // ------------------------------------------------------------------ host firewall (GET/PUT /nodes/{node}/firewall/options, rules)

    /// <summary>Firewall of a host: the original nodes have two rules (SSH and interface from administration), a new node none.</summary>
    private (Dictionary<string, object?> Options, List<Dictionary<string, object?>> Rules) HostFirewall(string node)
    {
        EnsureNode(node);
        if (_HostFirewalls.TryGetValue(node, out var firewall))
            return firewall;
        var original = !_JoinedNodes.Contains(node);
        firewall = original
            ? (new Dictionary<string, object?> { ["enable"] = 1, ["log_level_in"] = "nolog", ["nosmurfs"] = 1, ["tcpflags"] = 1 },
                [
                    new() { ["pos"] = 0, ["type"] = "in", ["action"] = "ACCEPT", ["enable"] = 1, ["source"] = $"{SiteNet(Options.Seed, 0)}.0/24", ["proto"] = "tcp", ["dport"] = "22", ["comment"] = "SSH" },
                    new() { ["pos"] = 1, ["type"] = "in", ["action"] = "ACCEPT", ["enable"] = 1, ["source"] = $"{SiteNet(Options.Seed, 0)}.0/24", ["proto"] = "tcp", ["dport"] = "8006", ["comment"] = "Interface" }
                ])
            : (new Dictionary<string, object?>(), []);
        _HostFirewalls[node] = firewall;
        return firewall;
    }

    internal Dictionary<string, object?> HostFirewallOptions(string node)
    {
        lock (_Lock)
            return new Dictionary<string, object?>(HostFirewall(node).Options);
    }

    internal void SetHostFirewallOptions(string node, IReadOnlyDictionary<string, string> form)
    {
        lock (_Lock)
        {
            EnsureAllowed($"/nodes/{node}", "Sys.Modify");
            var options = HostFirewall(node).Options;
            foreach (var (key, value) in form.Where(f => f.Key != "digest"))
                options[key] = int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number) ? number : value;
        }
    }

    /// <summary>GET /nodes/{node}/firewall/rules: rules renumbered, one "digest" for the whole host.fw file, like Proxmox.</summary>
    public List<Dictionary<string, object?>> HostFirewallRules(string node)
    {
        lock (_Lock)
        {
            var digest = HostFwDigest(node);
            return HostFirewall(node).Rules.Select((r, i) => new Dictionary<string, object?>(r) { ["pos"] = i, ["digest"] = digest }).ToList();
        }
    }

    /// <summary>Version of the host.fw file: content fingerprint, it changes on every modification (under the lock).</summary>
    private string HostFwDigest(string node)
    {
        var (options, rules) = HostFirewall(node);
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { options, rules }))))[..40];
    }

    /// <summary>
    ///     Tests: rule number N (from 1) received by POST …/firewall/rules of a host is refused as by a pmxcfs lock taken
    ///     elsewhere (copy interrupted midway); 0: none.
    /// </summary>
    internal int HostFirewallRuleFailsAt { get; set; }

    /// <summary>Tests: "governor" refused on this host ("Set up" interrupted after the accounts and the exporter); null: never.</summary>
    internal string? HostGovernorRefusedOn { get; set; }

    private int _HostFirewallRulePosts;

    /// <summary>POST /nodes/{node}/firewall/rules: rule always inserted at the top ("pos" ignored), like Proxmox.</summary>
    internal void AddHostFirewallRule(string node, IReadOnlyDictionary<string, string> form)
    {
        lock (_Lock)
        {
            EnsureAllowed($"/nodes/{node}", "Sys.Modify");
            if (HostFirewallRuleFailsAt > 0 && ++_HostFirewallRulePosts == HostFirewallRuleFailsAt)
                throw new FakePveException(500, "cfs-lock 'file-firewall' error: got lock request timeout");
            var rules = HostFirewall(node).Rules;
            if (form.GetValueOrDefault("type") is not ("in" or "out" or "group") || form.GetValueOrDefault("action") is not { Length: > 0 })
                throw FakePveException.Param("type", "value must be in, out or group");
            var rule = form.Where(f => f.Key is not ("pos" or "digest"))
                .ToDictionary(f => f.Key, f => (object?)(int.TryParse(f.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) && f.Key is "enable" or "log" ? n : f.Value));
            // Like pve-firewall (create_rule): always at the top, "pos" is ignored.
            rules.Insert(0, rule);
        }
    }

    /// <summary>DELETE …/firewall/rules/{pos} of a host; "digest" (query parameter): refused if the file has changed.</summary>
    internal void DeleteHostFirewallRule(string node, int pos, string? digest = null)
    {
        lock (_Lock)
        {
            EnsureAllowed($"/nodes/{node}", "Sys.Modify");
            var rules = HostFirewall(node).Rules;
            if (pos < 0 || pos >= rules.Count)
                throw new FakePveException(500, $"no rule at position {pos}");
            if (!string.IsNullOrEmpty(digest) && !string.Equals(digest, HostFwDigest(node), StringComparison.Ordinal))
                throw new FakePveException(500, "detected modified configuration - file changed by other user? Try again.");
            rules.RemoveAt(pos);
        }
    }
}

/// <summary>Host firewall routes (FakePveState.NouvelHote).</summary>
internal static class FakePveNouvelHoteApi
{
    public static void Map(RouteGroupBuilder api, FakePveState state)
    {
        var fw = api.MapGroup("/nodes/{node}/firewall");
        fw.MapGet("/options", (string node) => FakePveApp.Data(state.HostFirewallOptions(node)));
        fw.MapPut("/options", async (string node, HttpRequest request) =>
        {
            state.SetHostFirewallOptions(node, await FakePveApp.FormAsync(request));
            return FakePveApp.Data(null);
        });
        fw.MapGet("/rules", (string node) => FakePveApp.Data(state.HostFirewallRules(node)));
        fw.MapPost("/rules", async (string node, HttpRequest request) =>
        {
            state.AddHostFirewallRule(node, await FakePveApp.FormAsync(request));
            return FakePveApp.Data(null);
        });
        fw.MapDelete("/rules/{pos:int}", (string node, int pos, string? digest) =>
        {
            state.DeleteHostFirewallRule(node, pos, digest);
            return FakePveApp.Data(null);
        });
    }
}
