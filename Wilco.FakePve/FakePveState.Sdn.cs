using System.Globalization;
using System.Text.Json;

namespace Wilco.FakePve;

/// <summary>
///     SDN of the fake Proxmox (SDN page, Network report, new VM): configuration and configuration in place ("running"), each with its
///     zones, VNets and subnets; "pending=1" compares the two like Proxmox (state new / changed / deleted, pending values under
///     "pending"); PUT /cluster/sdn starts the "reloadnetworkall" task, which copies the configuration and updates each online node
///     (an offline node keeps its "pending" zones). Errors in the real format (500 and reason).
/// </summary>
public sealed partial class FakePveState
{
    private FakeSdn? _SdnConfig;
    private FakeSdn? _SdnRunning;
    private int _SdnVersion;
    private readonly Dictionary<string, int> _SdnNodeVersions = new(StringComparer.Ordinal);

    private FakeSdn SdnConfig => _SdnConfig ??= SeedSdn();
    private FakeSdn SdnRunning => _SdnRunning ??= SeedSdn();

    /// <summary>Without SDN.Audit (FAKEPVE_DENY), Proxmox returns empty lists of zones and VNets, without an error.</summary>
    private bool SdnHidden => Options.DeniedPrivileges.Contains("SDN.Audit", StringComparer.Ordinal);

    /// <summary>GET /cluster/sdn/vnets (configuration): VNets of the scenario (see <see cref="SeedSdn" />) and those created since.</summary>
    internal List<Dictionary<string, object?>> SdnVnets()
    {
        lock (_Lock)
            return SdnHidden ? [] : SdnConfig.Vnets.Values.Select(v => new Dictionary<string, object?>(v)).ToList();
    }

    /// <summary>GET /nodes/{node}/network?type=vnet: the applied VNets (current SDN state), in the format of a node's interfaces.</summary>
    internal List<Dictionary<string, object?>> AppliedVnetInterfaces()
    {
        lock (_Lock)
            return SdnHidden
                ? []
                : SdnRunning.Vnets.Keys.OrderBy(n => n, StringComparer.Ordinal)
                    .Select(n => new Dictionary<string, object?> { ["iface"] = n, ["type"] = "vnet", ["active"] = 1, ["exists"] = 1, ["priority"] = 1 }).ToList();
    }

    /// <summary>GET /cluster/sdn/zones (configuration).</summary>
    internal List<Dictionary<string, object?>> SdnZones()
    {
        lock (_Lock)
            return SdnHidden ? [] : SdnConfig.Zones.Values.Select(z => new Dictionary<string, object?>(z)).ToList();
    }

    /// <summary>GET /cluster/sdn/vnets/{vnet}/subnets (configuration) ; VNet inconnu : 500.</summary>
    internal List<Dictionary<string, object?>> SdnSubnets(string vnet)
    {
        lock (_Lock)
        {
            if (!SdnConfig.Vnets.ContainsKey(vnet))
                throw new FakePveException(500, $"vnet '{vnet}' does not exist");
            return SdnConfig.Subnets.Values.Where(s => Equals(s["vnet"], vnet)).Select(s => new Dictionary<string, object?>(s)).ToList();
        }
    }

    /// <summary>"pending=1" list of a type (zones, vnets, subnets of a VNet), like PVE::Network::SDN::pending_config.</summary>
    internal List<Dictionary<string, object?>> SdnPending(string kind, string? vnet = null)
    {
        lock (_Lock)
        {
            Tick();
            if (vnet is not null && !SdnConfig.Vnets.ContainsKey(vnet) && !SdnRunning.Vnets.ContainsKey(vnet))
                throw new FakePveException(500, $"vnet '{vnet}' does not exist");
            var (running, config, idKey) = kind switch
            {
                "zones" => (SdnRunning.Zones, SdnConfig.Zones, "zone"),
                "vnets" => (SdnRunning.Vnets, SdnConfig.Vnets, "vnet"),
                _ => (Of(SdnRunning.Subnets, vnet), Of(SdnConfig.Subnets, vnet), "subnet")
            };
            return SdnHidden && kind != "subnets" ? [] : Pending(running, config, idKey);
        }

        static Dictionary<string, Dictionary<string, object?>> Of(Dictionary<string, Dictionary<string, object?>> subnets, string? vnet) =>
            subnets.Where(s => Equals(s.Value["vnet"], vnet)).ToDictionary(s => s.Key, s => s.Value, StringComparer.Ordinal);
    }

    /// <summary>GET /nodes/{node}/sdn/zones: zones in place, "available" if the node has applied the latest version, otherwise "pending".</summary>
    internal List<Dictionary<string, object?>> SdnNodeZones(string node)
    {
        lock (_Lock)
        {
            Tick();
            EnsureNode(node);
            if (_Nodes.First(n => n.Name == node) is { Online: false })
                throw new FakePveException(595, $"Connection refused (node '{node}' is offline)");
            var status = _SdnNodeVersions.GetValueOrDefault(node) == _SdnVersion ? "available" : "pending";
            return SdnRunning.Zones.Keys.Select(z => new Dictionary<string, object?> { ["zone"] = z, ["status"] = status }).ToList();
        }
    }

    /// <summary>POST /cluster/sdn/zones.</summary>
    internal void SdnCreateZone(IReadOnlyDictionary<string, string> form)
    {
        EnsureAllowed("/sdn/zones", "SDN.Allocate");
        lock (_Lock)
        {
            var id = SdnId(form, "zone");
            if (SdnConfig.Zones.ContainsKey(id))
                throw new FakePveException(500, $"create sdn zone object failed: sdn zone object ID '{id}' already defined");
            var type = form.GetValueOrDefault("type") ?? throw new FakePveException(400, "Parameter verification failed.");
            if (type is "vlan" or "qinq" && !form.ContainsKey("bridge"))
                throw new FakePveException(400, "Parameter verification failed.");
            if (type == "qinq" && !form.ContainsKey("tag"))
                throw FakePveException.Param("tag", "property is missing");
            if (type == "vxlan" && !form.ContainsKey("peers"))
                throw new FakePveException(400, "Parameter verification failed.");
            var zone = new Dictionary<string, object?> { ["zone"] = id, ["type"] = type, ["digest"] = "f00d" };
            SdnSet(zone, form, "zone", "type");
            SdnConfig.Zones[id] = zone;
        }
    }

    /// <summary>PUT /cluster/sdn/zones/{zone}.</summary>
    internal void SdnUpdateZone(string id, IReadOnlyDictionary<string, string> form)
    {
        lock (_Lock)
        {
            EnsureAllowed($"/sdn/zones/{id}", "SDN.Allocate");
            SdnSet(SdnConfig.Zones.GetValueOrDefault(id) ?? throw new FakePveException(500, $"sdn zone '{id}' does not exist"), form, "zone", "type");
        }
    }

    /// <summary>DELETE /cluster/sdn/zones/{zone}: refused as long as a VNet uses it.</summary>
    internal void SdnDeleteZone(string id)
    {
        lock (_Lock)
        {
            EnsureAllowed($"/sdn/zones/{id}", "SDN.Allocate");
            if (!SdnConfig.Zones.ContainsKey(id))
                throw new FakePveException(500, $"sdn zone '{id}' does not exist");
            if (SdnConfig.Vnets.Values.FirstOrDefault(v => Equals(v["zone"], id)) is { } used)
                throw new FakePveException(500, $"cannot delete zone '{id}', vnet '{used["vnet"]}' is using it");
            SdnConfig.Zones.Remove(id);
        }
    }

    /// <summary>POST /cluster/sdn/vnets: existing zone, number required in a VLAN zone and unique within its zone.</summary>
    internal void SdnCreateVnet(IReadOnlyDictionary<string, string> form)
    {
        EnsureAllowed("/sdn/zones", "SDN.Allocate");
        lock (_Lock)
        {
            var id = SdnId(form, "vnet");
            if (SdnConfig.Vnets.ContainsKey(id))
                throw new FakePveException(500, $"create sdn vnet object failed: sdn vnet object ID '{id}' already defined");
            var vnet = new Dictionary<string, object?> { ["vnet"] = id, ["type"] = "vnet", ["digest"] = "f00d" };
            SdnSet(vnet, form, "vnet", "type");
            SdnCheckVnet(id, vnet);
            SdnConfig.Vnets[id] = vnet;
        }
    }

    /// <summary>PUT /cluster/sdn/vnets/{vnet}.</summary>
    internal void SdnUpdateVnet(string id, IReadOnlyDictionary<string, string> form)
    {
        lock (_Lock)
        {
            EnsureAllowed($"/sdn/vnets/{id}", "SDN.Allocate");
            var current = SdnConfig.Vnets.GetValueOrDefault(id) ?? throw new FakePveException(500, $"sdn vnet '{id}' does not exist");
            var next = new Dictionary<string, object?>(current);
            SdnSet(next, form, "vnet", "type");
            SdnCheckVnet(id, next);
            SdnConfig.Vnets[id] = next;
        }
    }

    /// <summary>DELETE /cluster/sdn/vnets/{vnet}: refused as long as it has subnets.</summary>
    internal void SdnDeleteVnet(string id)
    {
        lock (_Lock)
        {
            EnsureAllowed($"/sdn/vnets/{id}", "SDN.Allocate");
            if (!SdnConfig.Vnets.ContainsKey(id))
                throw new FakePveException(500, $"sdn vnet '{id}' does not exist");
            if (SdnConfig.Subnets.Values.Any(s => Equals(s["vnet"], id)))
                throw new FakePveException(500, $"cannot delete vnet '{id}', it has subnets");
            SdnConfig.Vnets.Remove(id);
        }
    }

    /// <summary>POST /cluster/sdn/vnets/{vnet}/subnets: identifier "zone-network-mask".</summary>
    internal void SdnCreateSubnet(string vnet, IReadOnlyDictionary<string, string> form)
    {
        EnsureAllowed("/sdn/zones", "SDN.Allocate");
        lock (_Lock)
        {
            var owner = SdnConfig.Vnets.GetValueOrDefault(vnet) ?? throw new FakePveException(500, $"vnet '{vnet}' does not exist");
            var cidr = form.GetValueOrDefault("subnet") ?? throw new FakePveException(400, "Parameter verification failed.");
            var parts = cidr.Split('/');
            if (parts.Length != 2 || !System.Net.IPAddress.TryParse(parts[0], out _))
                throw new FakePveException(400, "Parameter verification failed.");
            var zone = (string)owner["zone"]!;
            var id = $"{zone}-{parts[0]}-{parts[1]}";
            if (SdnConfig.Subnets.ContainsKey(id))
                throw new FakePveException(500, $"create sdn subnet object failed: sdn subnet object ID '{id}' already defined");
            var subnet = new Dictionary<string, object?>
            {
                ["subnet"] = id, ["id"] = id, ["cidr"] = cidr, ["network"] = parts[0], ["mask"] = parts[1], ["type"] = "subnet", ["vnet"] = vnet,
                ["zone"] = zone, ["dhcp-range"] = Array.Empty<string>(), ["digest"] = "f00d"
            };
            SdnSet(subnet, form, "subnet", "type");
            SdnConfig.Subnets[id] = subnet;
        }
    }

    /// <summary>PUT /cluster/sdn/vnets/{vnet}/subnets/{id}.</summary>
    internal void SdnUpdateSubnet(string vnet, string id, IReadOnlyDictionary<string, string> form)
    {
        lock (_Lock)
        {
            EnsureAllowed($"/sdn/vnets/{vnet}", "SDN.Allocate");
            var subnet = SdnConfig.Subnets.GetValueOrDefault(id) is { } found && Equals(found["vnet"], vnet)
                ? found
                : throw new FakePveException(500, $"sdn subnet '{id}' does not exist");
            SdnSet(subnet, form, "subnet", "type");
        }
    }

    /// <summary>DELETE /cluster/sdn/vnets/{vnet}/subnets/{id}.</summary>
    internal void SdnDeleteSubnet(string vnet, string id)
    {
        lock (_Lock)
        {
            EnsureAllowed($"/sdn/vnets/{vnet}", "SDN.Allocate");
            if (!(SdnConfig.Subnets.GetValueOrDefault(id) is { } found && Equals(found["vnet"], vnet)))
                throw new FakePveException(500, $"sdn subnet '{id}' does not exist");
            SdnConfig.Subnets.Remove(id);
        }
    }

    /// <summary>
    ///     PUT /cluster/sdn: "reloadnetworkall" task on the first online node; when it ends, the configuration becomes the one in place and
    ///     each online node has applied it.
    /// </summary>
    internal string SdnApply()
    {
        lock (_Lock)
        {
            Tick();
            EnsureAllowed("/sdn", "SDN.Allocate");
            var node = _Nodes.FirstOrDefault(n => n.Online)?.Name ?? throw new FakePveException(500, "no online node");
            return NewTask(node, "reloadnetworkall", "", () =>
            {
                _SdnRunning = SdnConfig.Clone();
                _SdnVersion++;
                foreach (var online in _Nodes.Where(n => n.Online))
                    _SdnNodeVersions[online.Name] = _SdnVersion;
            }, "Reloading network config on all nodes");
        }
    }

    /// <summary>POST /cluster/sdn/rollback (PVE 8.4+): the configuration goes back to the one in place; nothing is reloaded on the nodes.</summary>
    internal void SdnRollback()
    {
        lock (_Lock)
        {
            Tick();
            EnsureAllowed("/sdn", "SDN.Allocate");
            _SdnConfig = SdnRunning.Clone();
        }
    }

    // ------------------------------------------------------------------ aides

    /// <summary>Values of a form (except the fixed keys), "delete" removing the listed keys; dhcp-range as a list, numbers as integers.</summary>
    private static void SdnSet(Dictionary<string, object?> target, IReadOnlyDictionary<string, string> form, params string[] fixedKeys)
    {
        foreach (var (key, value) in form.Where(kv => kv.Key != "delete" && kv.Key != "digest" && !fixedKeys.Contains(kv.Key)))
        {
            target[key] = key switch
            {
                "tag" or "mtu" or "snat" when int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var number) => number,
                "tag" or "mtu" or "snat" => throw new FakePveException(400, "Parameter verification failed."),
                // Several "dhcp-range" (repeated key) arrive joined by commas: one range per "start-address=".
                "dhcp-range" => value.Length == 0 ? Array.Empty<string>() : value.Split(",start-address=").Select((r, i) => i == 0 ? r : $"start-address={r}").ToArray(),
                _ => value
            };
        }

        foreach (var key in (form.GetValueOrDefault("delete") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            target.Remove(key);
    }

    private static string SdnId(IReadOnlyDictionary<string, string> form, string key)
    {
        var id = form.GetValueOrDefault(key) ?? "";
        return id.Length is >= 2 and <= 8 && char.IsAsciiLetterLower(id[0]) && id.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c))
            ? id
            : throw new FakePveException(400, "Parameter verification failed.");
    }

    /// <summary>Existing zone, number required in a VLAN zone, not the same number twice in a zone.</summary>
    private void SdnCheckVnet(string id, Dictionary<string, object?> vnet)
    {
        var zoneId = vnet.GetValueOrDefault("zone") as string ?? throw new FakePveException(400, "Parameter verification failed.");
        var zone = SdnConfig.Zones.GetValueOrDefault(zoneId) ?? throw new FakePveException(500, $"zone '{zoneId}' doesn't exist");
        var tag = vnet.GetValueOrDefault("tag") as int?;
        if (zone["type"] is "vlan" or "qinq" or "vxlan" && tag is null)
            throw new FakePveException(500, $"missing vlan tag");
        if (tag is not null && SdnConfig.Vnets.Values.FirstOrDefault(v => !Equals(v["vnet"], id) && Equals(v["zone"], zoneId) && Equals(v.GetValueOrDefault("tag"), tag)) is { } other)
            throw new FakePveException(500, $"tag {tag} already exist in vnet {other["vnet"]}");
    }

    /// <summary>Like PVE::Network::SDN::pending_config: objects in place and configured ones compared key by key.</summary>
    private static List<Dictionary<string, object?>> Pending(Dictionary<string, Dictionary<string, object?>> running,
        Dictionary<string, Dictionary<string, object?>> config, string idKey)
    {
        var result = new Dictionary<string, Dictionary<string, object?>>(StringComparer.Ordinal);
        foreach (var (id, run) in running)
        {
            var entry = result[id] = new Dictionary<string, object?>();
            var pending = new Dictionary<string, object?>();
            string? state = null;
            config.TryGetValue(id, out var conf);
            foreach (var (key, value) in run.Where(kv => kv.Key != "digest"))
            {
                entry[key] = value;
                if (conf is null)
                    state = "deleted";
                else if (!conf.TryGetValue(key, out var next))
                {
                    pending[key] = "deleted";
                    state = "changed";
                }
                else if (Json(value) != Json(next))
                    state = "changed";
            }

            if (state is not null)
            {
                entry["state"] = state;
                entry["pending"] = pending;
            }
        }

        foreach (var (id, conf) in config)
        {
            running.TryGetValue(id, out var run);
            var entry = result.TryGetValue(id, out var found) ? found : result[id] = new Dictionary<string, object?>();
            var pending = entry.GetValueOrDefault("pending") as Dictionary<string, object?> ?? new Dictionary<string, object?>();
            foreach (var (key, value) in conf.Where(kv => kv.Key != "digest"))
            {
                if (key is "type" or "vnet" || key == idKey)
                    entry[key] = value;
                else if (run is null || !run.TryGetValue(key, out var before) || Json(before) != Json(value))
                    pending[key] = value;
            }

            if (run is null)
                entry["state"] = "new";
            else if (pending.Count > 0 && !entry.ContainsKey("state"))
                entry["state"] = "changed";
            if (pending.Count > 0 || entry.ContainsKey("state"))
                entry["pending"] = pending;
        }

        foreach (var (id, entry) in result)
        {
            entry[idKey] = id;
            entry["digest"] = null;
        }

        return result.Values.ToList();

        static string Json(object? value) => JsonSerializer.Serialize(value);
    }

    /// <summary>
    ///     SDN of the scenario: VLAN zone "vlans" on vmbr0; VNets vnet20 ("dmz") and vnet30 ("back"), each with a subnet
    ///     SiteNet(graine, vlan).0/24 with gateway .1; clients: one VNet per client VLAN (v200…, alias = client code), without
    ///     a subnet; with FAKEPVE_SDN_VLANS, as many extra empty VNets (VLAN 1000 and up, alias "client-NNN").
    ///     Nothing with FAKEPVE_NO_SDN.
    /// </summary>
    private FakeSdn SeedSdn()
    {
        var sdn = new FakeSdn();
        if (Options.NoSdn)
            return sdn;
        sdn.Zones["vlans"] = new Dictionary<string, object?> { ["zone"] = "vlans", ["type"] = "vlan", ["bridge"] = "vmbr0", ["ipam"] = "pve", ["digest"] = "f00d" };
        var vnets = new List<(string Name, int Tag, string Alias)> { ("vnet20", 20, "dmz"), ("vnet30", 30, "back") };
        vnets.AddRange((Options.Seed == MetzSeed ? MetzClients : []).Select((client, i) => (string.Create(CultureInfo.InvariantCulture, $"v{200 + i}"), 200 + i, client.Code)));
        vnets.AddRange(Enumerable.Range(1000, Options.SdnExtraVlans).Select(tag =>
            (string.Create(CultureInfo.InvariantCulture, $"v{tag}"), tag, string.Create(CultureInfo.InvariantCulture, $"client-{tag - 999:000}"))));
        foreach (var (name, tag, alias) in vnets)
            sdn.Vnets[name] = new Dictionary<string, object?> { ["vnet"] = name, ["zone"] = "vlans", ["tag"] = tag, ["alias"] = alias, ["type"] = "vnet", ["digest"] = "f00d" };
        if (Options.ClientVlans && Options.Seed == MetzSeed)
            SeedClientVlans(sdn);
        foreach (var (vnet, vlan) in new[] { ("vnet20", 20), ("vnet30", 30) })
        {
            var network = string.Create(CultureInfo.InvariantCulture, $"{SiteNet(Options.Seed, vlan)}.0");
            var id = $"vlans-{network}-24";
            sdn.Subnets[id] = new Dictionary<string, object?>
            {
                ["subnet"] = id, ["cidr"] = $"{network}/24", ["gateway"] = string.Create(CultureInfo.InvariantCulture, $"{SiteNet(Options.Seed, vlan)}.1"),
                ["type"] = "subnet", ["vnet"] = vnet, ["zone"] = "vlans", ["network"] = network, ["mask"] = "24", ["digest"] = "f00d"
            };
        }

        return sdn;
    }

    /// <summary>VLANs of the zones of the first 3 Metz clients (no. 10 to 12, default plan), see <see cref="FakePveOptions.ClientVlans" />.</summary>
    private static void SeedClientVlans(FakeSdn sdn)
    {
        for (var i = 0; i < 3; i++)
        {
            var cc = 10 + i;
            foreach (var (suffix, zone) in FakeMetzClients.Zones.Where(z => !(cc == 12 && z.Zone == 3)))
            {
                var name = string.Create(CultureInfo.InvariantCulture, $"{suffix}{cc}");
                sdn.Vnets[name] = new Dictionary<string, object?>
                {
                    ["vnet"] = name, ["zone"] = "vlans", ["tag"] = FakeMetzClients.ZoneTag(cc, zone), ["alias"] = MetzClients[i].Code, ["type"] = "vnet", ["digest"] = "f00d"
                };
                // Deliberate mismatch with the fake Terrakube: the range of no. 10's 3rd zone has been changed by hand.
                int? third = cc == 10 && zone == 3 ? 110 : null;
                var network = FakeMetzClients.ZoneNetwork(cc, zone, third);
                var id = $"vlans-{network}-24";
                sdn.Subnets[id] = new Dictionary<string, object?>
                {
                    ["subnet"] = id, ["cidr"] = $"{network}/24", ["gateway"] = FakeMetzClients.ZoneGateway(cc, zone, third),
                    ["type"] = "subnet", ["vnet"] = name, ["zone"] = "vlans", ["network"] = network, ["mask"] = "24", ["digest"] = "f00d"
                };
            }
        }
    }

    /// <summary>Zones, VNets and subnets (by identifier, in creation order).</summary>
    private sealed class FakeSdn
    {
        public Dictionary<string, Dictionary<string, object?>> Zones { get; private init; } = new(StringComparer.Ordinal);
        public Dictionary<string, Dictionary<string, object?>> Vnets { get; private init; } = new(StringComparer.Ordinal);
        public Dictionary<string, Dictionary<string, object?>> Subnets { get; private init; } = new(StringComparer.Ordinal);

        public FakeSdn Clone() => new()
        {
            Zones = Copy(Zones), Vnets = Copy(Vnets), Subnets = Copy(Subnets)
        };

        private static Dictionary<string, Dictionary<string, object?>> Copy(Dictionary<string, Dictionary<string, object?>> items) =>
            items.ToDictionary(kv => kv.Key, kv => new Dictionary<string, object?>(kv.Value), StringComparer.Ordinal);
    }
}

/// <summary>SDN routes of the fake Proxmox (FakePveState.Sdn).</summary>
internal static class FakePveSdnApi
{
    /// <summary>GET /cluster/sdn: the index of the sub-parts, like Proxmox.</summary>
    private static readonly string[] _Index = ["vnets", "zones", "controllers", "ipams", "dns"];

    public static void Map(RouteGroupBuilder api, FakePveState state)
    {
        api.MapGet("/cluster/sdn", () => FakePveApp.Data(_Index.Select(id => new { id }).ToList()));
        api.MapPut("/cluster/sdn", () => FakePveApp.Data(state.SdnApply()));
        api.MapPost("/cluster/sdn/rollback", () => { state.SdnRollback(); return FakePveApp.Data(null); });
        api.MapGet("/cluster/sdn/zones", (int? pending) => FakePveApp.Data(pending == 1 ? state.SdnPending("zones") : state.SdnZones()));
        api.MapPost("/cluster/sdn/zones", async (HttpRequest request) =>
        {
            state.SdnCreateZone(await FakePveApp.FormAsync(request));
            return FakePveApp.Data(null);
        });
        api.MapPut("/cluster/sdn/zones/{zone}", async (string zone, HttpRequest request) =>
        {
            state.SdnUpdateZone(zone, await FakePveApp.FormAsync(request));
            return FakePveApp.Data(null);
        });
        api.MapDelete("/cluster/sdn/zones/{zone}", (string zone) =>
        {
            state.SdnDeleteZone(zone);
            return FakePveApp.Data(null);
        });
        api.MapGet("/cluster/sdn/vnets", (int? pending) => FakePveApp.Data(pending == 1 ? state.SdnPending("vnets") : state.SdnVnets()));
        api.MapPost("/cluster/sdn/vnets", async (HttpRequest request) =>
        {
            state.SdnCreateVnet(await FakePveApp.FormAsync(request));
            return FakePveApp.Data(null);
        });
        api.MapPut("/cluster/sdn/vnets/{vnet}", async (string vnet, HttpRequest request) =>
        {
            state.SdnUpdateVnet(vnet, await FakePveApp.FormAsync(request));
            return FakePveApp.Data(null);
        });
        api.MapDelete("/cluster/sdn/vnets/{vnet}", (string vnet) =>
        {
            state.SdnDeleteVnet(vnet);
            return FakePveApp.Data(null);
        });
        api.MapGet("/cluster/sdn/vnets/{vnet}/subnets", (string vnet, int? pending) =>
            FakePveApp.Data(pending == 1 ? state.SdnPending("subnets", vnet) : state.SdnSubnets(vnet)));
        api.MapPost("/cluster/sdn/vnets/{vnet}/subnets", async (string vnet, HttpRequest request) =>
        {
            state.SdnCreateSubnet(vnet, await FakePveApp.FormAsync(request));
            return FakePveApp.Data(null);
        });
        api.MapPut("/cluster/sdn/vnets/{vnet}/subnets/{subnet}", async (string vnet, string subnet, HttpRequest request) =>
        {
            state.SdnUpdateSubnet(vnet, subnet, await FakePveApp.FormAsync(request));
            return FakePveApp.Data(null);
        });
        api.MapDelete("/cluster/sdn/vnets/{vnet}/subnets/{subnet}", (string vnet, string subnet) =>
        {
            state.SdnDeleteSubnet(vnet, subnet);
            return FakePveApp.Data(null);
        });
        api.MapGet("/nodes/{node}/sdn/zones", (string node) => FakePveApp.Data(state.SdnNodeZones(node)));
    }
}
