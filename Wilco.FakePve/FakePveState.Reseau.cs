using System.Globalization;

namespace Wilco.FakePve;

/// <summary>
///     Network report: PVE firewall (datacenter and VM; SDN: FakePveState.Sdn), and the gateway VM (FAKEPVE_GATEWAY_VM) whose address is the
///     nodes' gateway (SiteNet(graine, 0).1). Real format: 0/1 booleans, fields absent when they have their default.
/// </summary>
public sealed partial class FakePveState
{
    /// <summary>Number of the gateway VM (pfSense) added by <see cref="FakePveOptions.GatewayVm" />.</summary>
    public const int GatewayVmId = 199;

    /// <summary>Gateway VM: running, QEMU agent, address SiteNet(graine, 0).1 (cloud-init), on the last node.</summary>
    private void SeedGatewayVm()
    {
        var gateway = new FakeGuest
        {
            VmId = GatewayVmId, Type = "qemu", Node = _Nodes[^1].Name, Status = "running", StartedAt = DateTimeOffset.UtcNow.AddDays(-12)
        };
        gateway.Config["name"] = $"{Options.ClusterName.Split('-').Last()}-pfsense";
        gateway.Config["cores"] = "2";
        gateway.Config["sockets"] = "1";
        gateway.Config["memory"] = "4096";
        gateway.Config["ostype"] = "other";
        gateway.Config["onboot"] = "1";
        gateway.Config["agent"] = "1";
        gateway.Config["scsi0"] = $"local-lvm:vm-{GatewayVmId}-disk-0,size=32G";
        gateway.Config["net0"] = $"virtio=BC:24:11:{Options.Seed:X2}:FE:01,bridge=vmbr0";
        gateway.Config["ipconfig0"] = string.Create(CultureInfo.InvariantCulture, $"ip={SiteNet(Options.Seed, 0)}.1/24");
        gateway.Config["tags"] = "passerelle";
        _Guests.Add(gateway);
    }

    /// <summary>GET /cluster/firewall/options: datacenter firewall enabled, inbound refused by default.</summary>
    internal static Dictionary<string, object?> ClusterFirewallOptions() => new() { ["enable"] = 1, ["policy_in"] = "DROP", ["policy_out"] = "ACCEPT" };

    /// <summary>
    ///     GET /cluster/firewall/rules: the Proxmox interface open to the datacenter's administration network; on the first fake cluster,
    ///     also open to the Lyon network (172.22.0.0/24), and SSH open to all sources (to be checked).
    /// </summary>
    internal List<Dictionary<string, object?>> ClusterFirewallRules()
    {
        var rules = new List<Dictionary<string, object?>> { Rule(0, "8006", source: $"{SiteNet(Options.Seed, 0)}.0/24", comment: "admin") };
        if (Options.Seed == 1)
        {
            rules.Add(Rule(1, "8006", source: "172.22.0.0/24", comment: "admin-lyon"));
            rules.Add(Rule(2, null, macro: "SSH", comment: "ssh-admin"));
        }

        return rules;
    }

    /// <summary>Firewall of a VM changed through the API (enabled or not): takes precedence over the one derived from its network card.</summary>
    private readonly Dictionary<int, bool> _GuestFwEnabled = [];

    /// <summary>Inbound and outbound policies set by PUT …/firewall/options (firewall profiles), per VM.</summary>
    private readonly Dictionary<int, Dictionary<string, string>> _GuestFwPolicies = [];

    private static readonly string[] _PolicyKeys = ["policy_in", "policy_out"];

    private static readonly string[] _OptionKeys = ["macfilter", "ipfilter", "log_level_in", "log_level_out"];

    /// <summary>Rules added to a VM through the API, at the top (like Proxmox), before those derived from its network card.</summary>
    private readonly Dictionary<int, List<Dictionary<string, object?>>> _GuestFwAdded = [];

    /// <summary>GET …/firewall/options of a VM, with the activation changed through the API.</summary>
    internal Dictionary<string, object?> GuestFirewallOptionsNow(FakeGuest g)
    {
        var options = IsLinksDemo(g) ? LinksDemoFirewallOptions(g) : GuestFirewallOptions(g);
        lock (_Lock)
        {
            if (_GuestFwEnabled.TryGetValue(g.VmId, out var enabled))
            {
                if (enabled)
                    options["enable"] = 1;
                else
                    options.Remove("enable");
            }

            foreach (var (key, value) in _GuestFwPolicies.GetValueOrDefault(g.VmId) ?? [])
                options[key] = key is "macfilter" or "ipfilter" ? (value == "1" ? 1 : 0) : value;
        }

        return options;
    }

    /// <summary>PUT …/firewall/options of a VM: "enable" 0/1, "policy_in" and "policy_out" (ACCEPT, DROP, REJECT).</summary>
    internal void SetGuestFirewall(FakeGuest g, IReadOnlyDictionary<string, string> form)
    {
        lock (_Lock)
        {
            if (form.TryGetValue("enable", out var enable))
                _GuestFwEnabled[g.VmId] = enable == "1";
            // Filters and log ("Firewall options" card): kept as is, 0/1 booleans.
            foreach (var key in _OptionKeys.Where(form.ContainsKey))
                (_GuestFwPolicies.TryGetValue(g.VmId, out var extra) ? extra : _GuestFwPolicies[g.VmId] = [])[key] = form[key];
            foreach (var key in _PolicyKeys.Where(form.ContainsKey))
            {
                if (form[key] is not ("ACCEPT" or "DROP" or "REJECT"))
                    throw FakePveException.Param($"{key}", $"value '{form[key]}' does not have a value in the enumeration 'ACCEPT, REJECT, DROP'");
                (_GuestFwPolicies.TryGetValue(g.VmId, out var policies) ? policies : _GuestFwPolicies[g.VmId] = [])[key] = form[key];
            }
        }
    }

    /// <summary>
    ///     GET …/firewall/rules of a VM: those derived from its network card as long as the API has not touched them, then the list held here; positions
    ///     renumbered, one "digest" for the VM's whole file (it changes on every write), like Proxmox.
    /// </summary>
    internal List<Dictionary<string, object?>> GuestFirewallRulesNow(FakeGuest g)
    {
        lock (_Lock)
        {
            var rules = _GuestFwAdded.TryGetValue(g.VmId, out var kept) ? kept : Seeded(g);
            var digest = GuestFwDigest(rules);
            return [.. rules.Select((r, i) => new Dictionary<string, object?>(r) { ["pos"] = i, ["digest"] = digest })];
        }
    }

    /// <summary>POST …/firewall/rules of a VM: rule inserted at the top (type and action required, dport with proto).</summary>
    internal void AddGuestFirewallRule(FakeGuest g, IReadOnlyDictionary<string, string> form)
    {
        var rule = new Dictionary<string, object?>();
        Apply(rule, form);
        if (!rule.ContainsKey("type") || !rule.ContainsKey("action"))
            throw FakePveException.Param("type", "property is missing");
        lock (_Lock)
            GuestFwRules(g).Insert(0, rule);
    }

    /// <summary>
    ///     PUT …/firewall/rules/{pos} of a VM: received fields applied, "delete" clears the emptied fields; "digest": refused in the
    ///     Proxmox format if the file has changed (500 error).
    /// </summary>
    internal void UpdateGuestFirewallRule(FakeGuest g, int pos, IReadOnlyDictionary<string, string> form)
    {
        lock (_Lock)
        {
            var rules = GuestFwRules(g);
            CheckGuestFwDigest(rules, form.GetValueOrDefault("digest"));
            if (pos < 0 || pos >= rules.Count)
                throw MissingRule(pos);
            var current = rules[pos];
            Apply(current, form);
            if (form.TryGetValue("delete", out var delete))
                foreach (var key in delete.Split(',', StringSplitOptions.RemoveEmptyEntries))
                    current.Remove(key);
        }
    }

    /// <summary>DELETE …/firewall/rules/{pos} of a VM; "digest" (query parameter): refused if the file has changed.</summary>
    internal void DeleteGuestFirewallRule(FakeGuest g, int pos, string? digest)
    {
        lock (_Lock)
        {
            var rules = GuestFwRules(g);
            CheckGuestFwDigest(rules, digest);
            if (pos < 0 || pos >= rules.Count)
                throw MissingRule(pos);
            rules.RemoveAt(pos);
        }
    }

    /// <summary>Rules of a VM held here (under the lock): on the first write, those derived from its network card.</summary>
    private List<Dictionary<string, object?>> GuestFwRules(FakeGuest g)
    {
        if (!_GuestFwAdded.TryGetValue(g.VmId, out var list))
            _GuestFwAdded[g.VmId] = list = Seeded(g);
        return list;
    }

    /// <summary>Rules derived from the network card, without position or version (set on read).</summary>
    private List<Dictionary<string, object?>> Seeded(FakeGuest g) =>
        [.. (IsLinksDemo(g) ? LinksDemoFirewallRules(g) : GuestFirewallRules(g)).Select(r => r.Where(kv => kv.Key is not ("pos" or "digest")).ToDictionary())];

    private static string GuestFwDigest(List<Dictionary<string, object?>> rules) =>
        Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(System.Text.Json.JsonSerializer.Serialize(rules))))[..40];

    private static void CheckGuestFwDigest(List<Dictionary<string, object?>> rules, string? digest)
    {
        if (!string.IsNullOrEmpty(digest) && !string.Equals(digest, GuestFwDigest(rules), StringComparison.Ordinal))
            throw new FakePveException(500, "detected modified configuration - file changed by other user? Try again.");
    }

    /// <summary>GET …/firewall/options of a VM: enabled if its card has "firewall" ticked, except one VM in five (an oversight to report).</summary>
    internal static Dictionary<string, object?> GuestFirewallOptions(FakeGuest g)
    {
        var options = new Dictionary<string, object?> { ["policy_in"] = "DROP", ["policy_out"] = "ACCEPT" };
        if ((g.Config.GetValueOrDefault("net0") ?? "").Contains("firewall=1", StringComparison.Ordinal) && g.VmId % 5 != 4)
            options["enable"] = 1;
        return options;
    }

    /// <summary>GET …/firewall/rules of a VM: web for VLAN 20 (dmz), database from the dmz for others, SSH open to all for one.</summary>
    internal List<Dictionary<string, object?>> GuestFirewallRules(FakeGuest g)
    {
        var net = g.Config.GetValueOrDefault("net0") ?? "";
        if (net.Contains("tag=20", StringComparison.Ordinal))
            return [Rule(0, "80,443", comment: "web")];
        if (g.VmId % 4 == 2)
            return [Rule(0, "3306", source: $"{SiteNet(Options.Seed, 20)}.0/24", comment: "base depuis dmz")];
        return g.VmId % 7 == 3 ? [Rule(0, null, macro: "SSH", comment: "ssh")] : [];
    }

    private static Dictionary<string, object?> Rule(int pos, string? dport, string? source = null, string? macro = null, string? comment = null)
    {
        var rule = new Dictionary<string, object?> { ["pos"] = pos, ["type"] = "in", ["action"] = "ACCEPT", ["enable"] = 1, ["digest"] = "f00d" };
        if (dport is not null)
        {
            rule["dport"] = dport;
            rule["proto"] = "tcp";
        }

        if (source is not null)
            rule["source"] = source;
        if (macro is not null)
            rule["macro"] = macro;
        if (comment is not null)
            rule["comment"] = comment;
        return rule;
    }
}

/// <summary>Routes of the Network report of the fake Proxmox (FakePveState.Reseau).</summary>
internal static class FakePveReseauApi
{
    public static void Map(RouteGroupBuilder api, FakePveState state)
    {
        // Datacenter firewall: read and modified by FakePvePareFeuApi (Firewall tab of the datacenter page).
        FakePvePareFeuApi.Map(api, state);
        var guest = api.MapGroup("/nodes/{node}/{type:regex(^(qemu|lxc)$)}/{vmid:int}/firewall");
        guest.MapGet("/options", (string node, string type, int vmid) => FakePveApp.Data(state.GuestFirewallOptionsNow(state.Guest(node, type, vmid))));
        guest.MapGet("/rules", (string node, string type, int vmid) => FakePveApp.Data(state.GuestFirewallRulesNow(state.Guest(node, type, vmid))));
        // Aliases and lists specific to a VM: none in the demo (the rules reference those of the datacenter), in the real format of an empty list.
        guest.MapGet("/aliases", (string node, string type, int vmid) => FakePveApp.Data(state.Guest(node, type, vmid) is not null ? Array.Empty<object>() : null));
        guest.MapGet("/ipset", (string node, string type, int vmid) => FakePveApp.Data(state.Guest(node, type, vmid) is not null ? Array.Empty<object>() : null));
        guest.MapPut("/options", async (string node, string type, int vmid, HttpRequest request) =>
        {
            state.SetGuestFirewall(state.Guest(node, type, vmid), await FakePveApp.FormAsync(request));
            return FakePveApp.Data(null);
        });
        guest.MapPost("/rules", async (string node, string type, int vmid, HttpRequest request) =>
        {
            state.AddGuestFirewallRule(state.Guest(node, type, vmid), await FakePveApp.FormAsync(request));
            return FakePveApp.Data(null);
        });
        guest.MapPut("/rules/{pos:int}", async (string node, string type, int vmid, int pos, HttpRequest request) =>
        {
            state.UpdateGuestFirewallRule(state.Guest(node, type, vmid), pos, await FakePveApp.FormAsync(request));
            return FakePveApp.Data(null);
        });
        guest.MapDelete("/rules/{pos:int}", (string node, string type, int vmid, int pos, string? digest) =>
        {
            state.DeleteGuestFirewallRule(state.Guest(node, type, vmid), pos, digest);
            return FakePveApp.Data(null);
        });
    }
}
