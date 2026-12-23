using System.Globalization;

namespace Wilco.FakePve;

/// <summary>
///     Firewall and SDN, in the real Proxmox format: datacenter security groups (create, comment,
///     delete, rules at "groups/{g}/{pos}"), node rule modified or moved, firewall logs (node, VM: [{ n, t }]), firewall
///     of a VNet (options and forward rules, PVE 8.3+), "pve" IPAM (status, reservation, release by POST/DELETE …/vnets/{v}/ips),
///     DNS servers. 0/1 booleans, 500 errors with the Proxmox reason.
/// </summary>
public sealed partial class FakePveState
{
    private SortedDictionary<string, (string? Comment, List<Dictionary<string, object?>> Rules)>? _FwGroups;
    private readonly Dictionary<string, Dictionary<string, object?>> _VnetFwOptions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<Dictionary<string, object?>>> _VnetFwRules = new(StringComparer.Ordinal);

    /// <summary>Reservations made by hand in the IPAM, per VNet: address → MAC (null: without).</summary>
    private readonly Dictionary<string, SortedDictionary<string, string?>> _IpamReserved = new(StringComparer.Ordinal);

    /// <summary>Initial groups: "web" (HTTP and HTTPS open to all), set on the first read (under the lock).</summary>
    private SortedDictionary<string, (string? Comment, List<Dictionary<string, object?>> Rules)> FwGroups =>
        _FwGroups ??= new(StringComparer.Ordinal) { ["web"] = ("Serveurs web", FirewallWebGroup()) };

    // ------------------------------------------------------------------ security groups

    internal List<Dictionary<string, object?>> FirewallGroups()
    {
        lock (_Lock)
        {
            EnsureFirewall();
            var digest = FwDigest();
            return [.. FwGroups.Select(g => new Dictionary<string, object?> { ["group"] = g.Key, ["comment"] = g.Value.Comment, ["digest"] = digest })];
        }
    }

    internal List<Dictionary<string, object?>> FirewallGroup(string group)
    {
        lock (_Lock)
        {
            EnsureFirewall();
            var digest = FwDigest();
            return FwGroups.TryGetValue(group, out var g)
                ? [.. g.Rules.Select((r, i) => new Dictionary<string, object?>(r) { ["pos"] = i, ["digest"] = digest })]
                : throw new FakePveException(500, $"no such security group '{group}'");
        }
    }

    /// <summary>POST /cluster/firewall/groups: creates, or with "rename" renames (to itself: comment changed).</summary>
    internal void SaveFirewallGroup(IReadOnlyDictionary<string, string> form)
    {
        lock (_Lock)
        {
            EnsureFirewall();
            CheckFwDigest(form.GetValueOrDefault("digest"));
            var name = form.GetValueOrDefault("group") ?? throw FakePveException.Param("group", "property is missing");
            var comment = form.GetValueOrDefault("comment") is { Length: > 0 } c ? c : null;
            if (form.TryGetValue("rename", out var rename))
            {
                if (!FwGroups.Remove(rename, out var existing))
                    throw new FakePveException(500, $"no such security group '{rename}'");
                FwGroups[name] = (comment, existing.Rules);
                return;
            }

            if (FwGroups.Keys.Any(k => string.Equals(k, name, StringComparison.OrdinalIgnoreCase)))
                throw new FakePveException(500, $"security group '{name}' already exists");
            FwGroups[name] = (comment, []);
        }
    }

    /// <summary>DELETE /cluster/firewall/groups/{g}: refused as long as it has rules, like Proxmox.</summary>
    internal void DeleteFirewallGroup(string group)
    {
        lock (_Lock)
        {
            EnsureFirewall();
            if (!FwGroups.TryGetValue(group, out var g))
                throw new FakePveException(500, $"no such security group '{group}'");
            if (g.Rules.Count > 0)
                throw new FakePveException(500, $"Security group '{group}' is not empty");
            FwGroups.Remove(group);
        }
    }

    internal void AddFirewallGroupRule(string group, IReadOnlyDictionary<string, string> form)
    {
        lock (_Lock)
        {
            EnsureFirewall();
            CheckFwDigest(form.GetValueOrDefault("digest"));
            var rules = GroupRules(group);
            var rule = new Dictionary<string, object?>();
            Apply(rule, form);
            rules.Insert(0, rule);
        }
    }

    internal void UpdateFirewallGroupRule(string group, int pos, IReadOnlyDictionary<string, string> form)
    {
        lock (_Lock)
        {
            EnsureFirewall();
            CheckFwDigest(form.GetValueOrDefault("digest"));
            CheckMove(form);
            var rules = GroupRules(group);
            var edited = EditRule(rules, pos, form);
            if (!ReferenceEquals(edited, rules))
            {
                rules.Clear();
                rules.AddRange(edited);
            }
        }
    }

    internal void DeleteFirewallGroupRule(string group, int pos, string? digest)
    {
        lock (_Lock)
        {
            EnsureFirewall();
            CheckFwDigest(digest);
            var rules = GroupRules(group);
            if (pos < 0 || pos >= rules.Count)
                throw MissingRule(pos);
            rules.RemoveAt(pos);
        }
    }

    /// <summary>Tests: every "moveto" of a node or group rule is refused (pmxcfs lock taken elsewhere).</summary>
    internal bool FirewallMoveFails { get; set; }

    private void CheckMove(IReadOnlyDictionary<string, string> form)
    {
        if (FirewallMoveFails && form.ContainsKey("moveto"))
            throw new FakePveException(500, "cfs-lock 'file-firewall' error: got lock request timeout");
    }

    private List<Dictionary<string, object?>> GroupRules(string group) =>
        FwGroups.TryGetValue(group, out var g) ? g.Rules : throw new FakePveException(500, $"no such security group '{group}'");

    /// <summary>PUT …/rules/{pos} of a list: "moveto" moves the rule before the one at this position, otherwise fields and "delete".</summary>
    private static List<Dictionary<string, object?>> EditRule(List<Dictionary<string, object?>> rules, int pos, IReadOnlyDictionary<string, string> form)
    {
        if (pos < 0 || pos >= rules.Count)
            throw MissingRule(pos);
        if (form.TryGetValue("moveto", out var text))
        {
            var moveto = int.Parse(text, CultureInfo.InvariantCulture);
            var rule = rules[pos];
            var moved = new List<Dictionary<string, object?>>();
            for (var i = 0; i < rules.Count; i++)
            {
                if (i == pos)
                    continue;
                if (i == moveto)
                    moved.Add(rule);
                moved.Add(rules[i]);
            }

            if (moveto >= rules.Count)
                moved.Add(rule);
            return moved;
        }

        var current = rules[pos];
        Apply(current, form);
        foreach (var key in (form.GetValueOrDefault("delete") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries))
            current.Remove(key);
        return rules;
    }

    // ------------------------------------------------------------------ node: modified rule, log

    internal void UpdateHostFirewallRule(string node, int pos, IReadOnlyDictionary<string, string> form)
    {
        lock (_Lock)
        {
            EnsureAllowed($"/nodes/{node}", "Sys.Modify");
            CheckMove(form);
            var rules = HostFirewall(node).Rules;
            var edited = EditRule(rules, pos, form);
            if (!ReferenceEquals(edited, rules))
            {
                rules.Clear();
                rules.AddRange(edited);
            }
        }
    }

    /// <summary>GET …/firewall/log (node or VM): a few lines in the pve-firewall format, oldest first, "limit" honoured.</summary>
    internal List<Dictionary<string, object?>> FirewallLog(string device, string target, int? limit)
    {
        var net = SiteNet(Options.Seed, 0);
        string[] lines =
        [
            $"0 5 - 11/Nov/2026:09:12:00 +0100 starting pvefw logger",
            $"0 6 {device} 11/Nov/2026:09:12:30 +0100 ACCEPT: IN=vmbr0 OUT= MAC=bc:24:11:00:00:01 SRC={net}.12 DST={target} LEN=60 PROTO=TCP SPT=51210 DPT=8006 SYN",
            $"0 6 {device} 11/Nov/2026:09:13:48 +0100 policy DROP: IN=vmbr0 OUT= MAC=bc:24:11:00:00:02 SRC=198.51.100.7 DST={target} LEN=60 PROTO=TCP SPT=51312 DPT=23 SYN",
            $"0 6 {device} 11/Nov/2026:09:14:02 +0100 policy DROP: IN=vmbr0 OUT= MAC=bc:24:11:00:00:02 SRC=198.51.100.7 DST={target} LEN=60 PROTO=TCP SPT=51320 DPT=23 SYN"
        ];
        var take = Math.Clamp(limit ?? 50, 1, lines.Length);
        return [.. lines.Skip(lines.Length - take).Select((t, i) => new Dictionary<string, object?> { ["n"] = i + 1, ["t"] = t })];
    }

    // ------------------------------------------------------------------ firewall of a VNet

    internal Dictionary<string, object?> VnetFirewallOptions(string vnet)
    {
        lock (_Lock)
        {
            EnsureVnet(vnet);
            return new Dictionary<string, object?>(_VnetFwOptions.GetValueOrDefault(vnet) ?? []) { ["digest"] = VnetDigest(vnet) };
        }
    }

    internal void SetVnetFirewallOptions(string vnet, IReadOnlyDictionary<string, string> form)
    {
        lock (_Lock)
        {
            EnsureVnet(vnet);
            var options = _VnetFwOptions.TryGetValue(vnet, out var o) ? o : _VnetFwOptions[vnet] = [];
            foreach (var (key, value) in form.Where(f => f.Key is "enable" or "policy_forward" or "log_level_forward"))
            {
                if (key == "policy_forward" && value is not ("ACCEPT" or "DROP"))
                    throw Invalid(key, value);
                options[key] = key == "enable" ? (value == "1" ? 1 : 0) : value;
            }
        }
    }

    internal List<Dictionary<string, object?>> VnetFirewallRules(string vnet)
    {
        lock (_Lock)
        {
            EnsureVnet(vnet);
            var digest = VnetDigest(vnet);
            return [.. VnetRules(vnet).Select((r, i) => new Dictionary<string, object?>(r) { ["pos"] = i, ["digest"] = digest })];
        }
    }

    internal void AddVnetFirewallRule(string vnet, IReadOnlyDictionary<string, string> form)
    {
        lock (_Lock)
        {
            EnsureVnet(vnet);
            if (form.GetValueOrDefault("type") != "forward")
                throw FakePveException.Param("type", "only 'forward' rules are allowed for vnets");
            var rule = new Dictionary<string, object?>();
            Apply(rule, form);
            VnetRules(vnet).Insert(0, rule);
        }
    }

    internal void UpdateVnetFirewallRule(string vnet, int pos, IReadOnlyDictionary<string, string> form)
    {
        lock (_Lock)
        {
            EnsureVnet(vnet);
            _VnetFwRules[vnet] = EditRule(VnetRules(vnet), pos, form);
        }
    }

    internal void DeleteVnetFirewallRule(string vnet, int pos)
    {
        lock (_Lock)
        {
            EnsureVnet(vnet);
            var rules = VnetRules(vnet);
            if (pos < 0 || pos >= rules.Count)
                throw MissingRule(pos);
            rules.RemoveAt(pos);
        }
    }

    private List<Dictionary<string, object?>> VnetRules(string vnet) =>
        _VnetFwRules.TryGetValue(vnet, out var rules) ? rules : _VnetFwRules[vnet] = [];

    private string VnetDigest(string vnet) =>
        Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(System.Text.Json.JsonSerializer.Serialize(new
        {
            options = _VnetFwOptions.GetValueOrDefault(vnet), rules = _VnetFwRules.GetValueOrDefault(vnet)
        }))))[..40];

    private void EnsureVnet(string vnet)
    {
        if (!SdnConfig.Vnets.ContainsKey(vnet))
            // A VNet absent or without a firewall: Proxmox 8.3+ answers 400 "Bad Request", with no other detail.
            throw new FakePveException(400, "Bad Request");
    }

    // ------------------------------------------------------------------ IPAM and DNS

    /// <summary>GET /cluster/sdn/ipams: the Proxmox IPAM only.</summary>
    internal static List<Dictionary<string, object?>> SdnIpams() => [new() { ["ipam"] = "pve", ["type"] = "pve", ["digest"] = "f00d" }];

    /// <summary>GET /cluster/sdn/dns: a demo PowerDNS.</summary>
    internal static List<Dictionary<string, object?>> SdnDnsServers() =>
        [new() { ["dns"] = "powerdns1", ["type"] = "powerdns", ["url"] = "http://10.0.0.53:8081/api/v1/servers/localhost", ["ttl"] = 3600, ["digest"] = "f00d" }];

    /// <summary>
    ///     GET /cluster/sdn/ipams/pve/status: the gateway of each subnet ("gateway" 1), a VM in vnet20 and the reservations
    ///     made by hand; like Proxmox, only for a zone with DHCP ("dhcp"): a VLAN zone never appears there, its
    ///     reservations stay kept (and releasable) without being listed.
    /// </summary>
    internal List<Dictionary<string, object?>> IpamStatus(string ipam)
    {
        if (ipam != "pve")
            throw new FakePveException(500, $"ipam '{ipam}' does not exist");
        lock (_Lock)
        {
            var entries = new List<Dictionary<string, object?>>();
            foreach (var subnet in SdnConfig.Subnets.Values)
            {
                var vnet = (string?)subnet["vnet"];
                var cidr = (string?)subnet["cidr"];
                if (SdnConfig.Zones.GetValueOrDefault((string?)subnet["zone"] ?? "")?.GetValueOrDefault("dhcp") is null)
                    continue;
                if (subnet.GetValueOrDefault("gateway") is string gateway)
                    entries.Add(new() { ["zone"] = subnet["zone"], ["vnet"] = vnet, ["subnet"] = cidr, ["ip"] = gateway, ["gateway"] = 1 });
                if (vnet == "vnet20" && cidr is not null)
                    entries.Add(new()
                    {
                        ["zone"] = subnet["zone"], ["vnet"] = vnet, ["subnet"] = cidr, ["ip"] = $"{cidr[..cidr.LastIndexOf('.')]}.21", ["mac"] = "BC:24:11:3A:5C:01",
                        ["hostname"] = "app-demo1", ["vmid"] = 101
                    });
                foreach (var (ip, mac) in _IpamReserved.GetValueOrDefault(vnet ?? "") ?? [])
                {
                    if (InCidr(ip, cidr))
                        entries.Add(new() { ["zone"] = subnet["zone"], ["vnet"] = vnet, ["subnet"] = cidr, ["ip"] = ip, ["mac"] = mac });
                }
            }

            return entries;
        }
    }

    /// <summary>POST /cluster/sdn/vnets/{v}/ips: zone and ip required, address already taken refused.</summary>
    internal void ReserveIp(string vnet, IReadOnlyDictionary<string, string> form)
    {
        EnsureAllowed("/sdn/zones", "SDN.Allocate");
        lock (_Lock)
        {
            EnsureVnet(vnet);
            var ip = form.GetValueOrDefault("ip") ?? throw FakePveException.Param("ip", "property is missing");
            if (form.GetValueOrDefault("zone") is null)
                throw FakePveException.Param("zone", "property is missing");
            var reserved = _IpamReserved.TryGetValue(vnet, out var r) ? r : _IpamReserved[vnet] = new(StringComparer.Ordinal);
            if (reserved.ContainsKey(ip))
                throw new FakePveException(500, $"IP '{ip}' already exist");
            reserved[ip] = form.GetValueOrDefault("mac");
        }
    }

    /// <summary>DELETE /cluster/sdn/vnets/{v}/ips?zone=&amp;ip=.</summary>
    internal void ReleaseIp(string vnet, string? zone, string? ip)
    {
        EnsureAllowed("/sdn/zones", "SDN.Allocate");
        lock (_Lock)
        {
            EnsureVnet(vnet);
            if (zone is null || ip is null)
                throw new FakePveException(400, "Parameter verification failed.");
            if (!(_IpamReserved.GetValueOrDefault(vnet)?.Remove(ip) ?? false))
                throw new FakePveException(500, $"IP '{ip}' does not exist");
        }
    }

    private static bool InCidr(string ip, string? cidr)
    {
        if (cidr?.Split('/') is not [var network, var prefixText] || !int.TryParse(prefixText, CultureInfo.InvariantCulture, out var prefix)
                                                                  || !System.Net.IPAddress.TryParse(ip, out var address)
                                                                  || !System.Net.IPAddress.TryParse(network, out var start))
            return false;
        return System.Net.IPNetwork.Parse($"{start}/{prefix}").Contains(address);
    }
}

/// <summary>Firewall and SDN routes (FakePveState.PareFeuSdn).</summary>
internal static class FakePvePareFeuSdnApi
{
    public static void Map(RouteGroupBuilder api, FakePveState state)
    {
        var fw = api.MapGroup("/cluster/firewall");
        fw.MapGet("/groups", () => FakePveApp.Data(state.FirewallGroups()));
        fw.MapPost("/groups", async (HttpRequest request) => Done(state.SaveFirewallGroup, await FakePveApp.FormAsync(request)));
        fw.MapGet("/groups/{group}", (string group) => FakePveApp.Data(state.FirewallGroup(group)));
        fw.MapPost("/groups/{group}", async (string group, HttpRequest request) => Done(form => state.AddFirewallGroupRule(group, form), await FakePveApp.FormAsync(request)));
        fw.MapDelete("/groups/{group}", (string group) => Done(_ => state.DeleteFirewallGroup(group), null));
        fw.MapPut("/groups/{group}/{pos:int}", async (string group, int pos, HttpRequest request) =>
            Done(form => state.UpdateFirewallGroupRule(group, pos, form), await FakePveApp.FormAsync(request)));
        fw.MapDelete("/groups/{group}/{pos:int}", (string group, int pos, string? digest) => Done(_ => state.DeleteFirewallGroupRule(group, pos, digest), null));

        api.MapPut("/nodes/{node}/firewall/rules/{pos:int}", async (string node, int pos, HttpRequest request) =>
            Done(form => state.UpdateHostFirewallRule(node, pos, form), await FakePveApp.FormAsync(request)));
        api.MapGet("/nodes/{node}/firewall/log", (string node, int? limit) => FakePveApp.Data(state.FirewallLog("PVEFW-HOST-IN", node, limit)));
        api.MapGet("/nodes/{node}/{type:regex(^(qemu|lxc)$)}/{vmid:int}/firewall/log", (string node, string type, int vmid, int? limit) =>
            FakePveApp.Data(state.Guest(node, type, vmid) is not null ? state.FirewallLog(string.Create(CultureInfo.InvariantCulture, $"tap{vmid}i0-IN"), $"vm{vmid}", limit) : null));

        var vnet = api.MapGroup("/cluster/sdn/vnets/{vnet}");
        vnet.MapGet("/firewall/options", (string vnet) => FakePveApp.Data(state.VnetFirewallOptions(vnet)));
        vnet.MapPut("/firewall/options", async (string vnet, HttpRequest request) => Done(form => state.SetVnetFirewallOptions(vnet, form), await FakePveApp.FormAsync(request)));
        vnet.MapGet("/firewall/rules", (string vnet) => FakePveApp.Data(state.VnetFirewallRules(vnet)));
        vnet.MapPost("/firewall/rules", async (string vnet, HttpRequest request) => Done(form => state.AddVnetFirewallRule(vnet, form), await FakePveApp.FormAsync(request)));
        vnet.MapPut("/firewall/rules/{pos:int}", async (string vnet, int pos, HttpRequest request) =>
            Done(form => state.UpdateVnetFirewallRule(vnet, pos, form), await FakePveApp.FormAsync(request)));
        vnet.MapDelete("/firewall/rules/{pos:int}", (string vnet, int pos) => Done(_ => state.DeleteVnetFirewallRule(vnet, pos), null));
        vnet.MapPost("/ips", async (string vnet, HttpRequest request) => Done(form => state.ReserveIp(vnet, form), await FakePveApp.FormAsync(request)));
        vnet.MapDelete("/ips", (string vnet, string? zone, string? ip) => Done(_ => state.ReleaseIp(vnet, zone, ip), null));

        api.MapGet("/cluster/sdn/ipams", () => FakePveApp.Data(FakePveState.SdnIpams()));
        api.MapGet("/cluster/sdn/ipams/{ipam}", (string ipam) =>
            FakePveApp.Data(FakePveState.SdnIpams().FirstOrDefault(i => (string?)i["ipam"] == ipam) ?? throw new FakePveException(500, $"sdn '{ipam}' does not exist")));
        api.MapGet("/cluster/sdn/ipams/{ipam}/status", (string ipam) => FakePveApp.Data(state.IpamStatus(ipam)));
        api.MapGet("/cluster/sdn/dns", () => FakePveApp.Data(FakePveState.SdnDnsServers()));
    }

    private static IResult Done(Action<IReadOnlyDictionary<string, string>> effect, IReadOnlyDictionary<string, string>? form)
    {
        effect(form ?? new Dictionary<string, string>(StringComparer.Ordinal));
        return FakePveApp.Data(null);
    }
}
