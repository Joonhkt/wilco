using System.Globalization;

namespace Wilco.FakePve;

/// <summary>
///     Editable network of a node ("Align names"): POST /nodes/{node}/network (create), DELETE …/{iface} (remove), PUT
///     (apply, "srvreload" task), DELETE /nodes/{node}/network (cancel the pending changes). Like Proxmox: changes
///     stay pending (interfaces.new) until "apply", the read then returns the pending configuration and the "changes" attribute;
///     "apply" first replaces the file, then reloads (ifreload): a failed reload leaves the file replaced. A name already
///     taken or a port already used by another bridge is refused (500).
/// </summary>
public sealed partial class FakePveState
{
    private readonly Dictionary<string, List<Dictionary<string, object?>>> _LiveNetwork = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<Dictionary<string, object?>>> _PendingNetwork = new(StringComparer.Ordinal);

    /// <summary>Nodes whose next network apply fails (tests: cancelling the pending changes).</summary>
    internal HashSet<string> FailNetworkApply { get; } = new(StringComparer.Ordinal);

    /// <summary>Commands of the maintenance key that run but whose answer is lost, once: the connection breaks (tests).</summary>
    internal HashSet<(string Node, string Verb)> LoseSshAnswer { get; } = [];

    /// <summary>Nodes whose next network apply is accepted but its answer lost: the changes are still pending when read again (tests).</summary>
    internal HashSet<string> LoseNetworkApplyAnswer { get; } = new(StringComparer.Ordinal);

    /// <summary>Creations of a network interface of a node held until the test releases them (null: none).</summary>
    internal FakeCorosyncHold? NetworkCreateHold { get; set; }

    /// <summary>Network read like Proxmox: the pending configuration if there is one, with "changes" (differences), otherwise the one in place.</summary>
    internal (List<Dictionary<string, object?>> Network, string? Changes) NetworkView(string node)
    {
        lock (_Lock)
        {
            TickNetGuard(node);
            if (!_PendingNetwork.TryGetValue(node, out var pending))
                return (Network(node), null);
            var live = Network(node);
            var names = live.Select(i => i["iface"]).ToHashSet();
            var changes = string.Join('\n', pending.Where(i => !names.Contains(i["iface"])).Select(i => $"+iface {i["iface"]}")
                .Concat(live.Where(i => pending.All(p => !Equals(p["iface"], i["iface"]))).Select(i => $"-iface {i["iface"]}")));
            return ([.. pending.Select(i => new Dictionary<string, object?>(i))], changes.Length > 0 ? changes : "~ changed");
        }
    }

    /// <summary>Tests: a change typed by hand stays pending on the node (comment of the first bridge).</summary>
    internal void AddPendingNetworkForTest(string node)
    {
        lock (_Lock)
            Pending(node).First(i => Equals(i["type"], "bridge"))["comments"] = "changé à la main\n";
    }

    /// <summary>Pending changes of the node (tests).</summary>
    internal bool HasPendingNetwork(string node)
    {
        lock (_Lock)
            return _PendingNetwork.ContainsKey(node);
    }

    /// <summary>
    ///     Installation "by hand" (tests, demo): the node's bridge <paramref name="from" /> bears the name <paramref name="to" />, and the network
    ///     cards of the node's VMs and containers plugged into it follow.
    /// </summary>
    internal void RenameBridgeForTest(string node, string from, string to)
    {
        var network = Network(node);
        lock (_Lock)
        {
            foreach (var item in network.Where(i => Equals(i["iface"], from)))
                item["iface"] = to;
            _LiveNetwork[node] = network;
            foreach (var guest in _Guests.Where(g => g.Node == node))
            {
                foreach (var key in guest.Config.Keys.Where(k => k.StartsWith("net", StringComparison.Ordinal)).ToList())
                {
                    if (guest.Config[key] is string net && net.Split(',').Contains($"bridge={from}"))
                        guest.Config[key] = string.Join(',', net.Split(',').Select(p => p == $"bridge={from}" ? $"bridge={to}" : p));
                }
            }
        }
    }

    /// <summary>Tests: a value of an interface of the node.</summary>
    internal void SetNetworkForTest(string node, string iface, string key, object value)
    {
        var network = Network(node);
        lock (_Lock)
        {
            network.Single(i => Equals(i["iface"], iface))[key] = value;
            _LiveNetwork[node] = network;
        }
    }

    /// <summary>Tests: a second network card (net1) of the node's first non-template VM plugged into <paramref name="bridge" />; returns its number.</summary>
    internal int AttachGuestForTest(string node, string bridge)
    {
        lock (_Lock)
        {
            var guest = _Guests.First(g => g.Node == node && g.Type == "qemu" && !g.Template);
            guest.Config["net1"] = $"virtio=BC:24:11:EE:EE:01,bridge={bridge},firewall=1";
            return guest.VmId;
        }
    }

    /// <summary>Network in place of an already modified node (copy), otherwise null: the generated one.</summary>
    internal List<Dictionary<string, object?>>? LiveNetwork(string node) =>
        _LiveNetwork.TryGetValue(node, out var live) ? live.Select(i => new Dictionary<string, object?>(i)).ToList() : null;

    private List<Dictionary<string, object?>> Pending(string node)
    {
        if (!_PendingNetwork.TryGetValue(node, out var pending))
        {
            _PendingNetwork[node] = pending = Network(node);
        }

        return pending;
    }

    internal void NetworkCreate(string node, IReadOnlyDictionary<string, string> form)
    {
        lock (_Lock)
        {
            EnsureNode(node);
            var name = form.GetValueOrDefault("iface") ?? throw new FakePveException(400, "Parameter verification failed.");
            var pending = Pending(node);
            if (pending.Any(i => Equals(i["iface"], name)))
                throw new FakePveException(500, $"interface '{name}' already exists");
            foreach (var port in (form.GetValueOrDefault("bridge_ports") ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                if (pending.FirstOrDefault(i => i.GetValueOrDefault("bridge_ports") is string ports && ports.Split(' ').Contains(port)) is { } user)
                    throw new FakePveException(500, $"{port} is already used on interface '{user["iface"]}'");
            }

            var item = new Dictionary<string, object?> { ["iface"] = name, ["families"] = new[] { "inet" }, ["method"] = "manual", ["method6"] = "manual" };
            foreach (var (key, value) in form.Where(kv => kv.Key != "iface"))
            {
                item[key] = key is "mtu" or "bridge_vlan_aware" or "autostart" && int.TryParse(value, CultureInfo.InvariantCulture, out var number) ? number : value;
                if (key == "cidr")
                {
                    item["method"] = "static";
                    item["address"] = value.Split('/')[0];
                    item["netmask"] = value.Split('/').ElementAtOrDefault(1);
                }
            }

            pending.Add(item);
        }
    }

    /// <summary>PUT /nodes/{node}/network/{iface}: interface modified as pending (type required, "delete" empties the listed fields).</summary>
    internal void NetworkUpdate(string node, string iface, IReadOnlyDictionary<string, string> form)
    {
        lock (_Lock)
        {
            EnsureNode(node);
            if (!form.ContainsKey("type"))
                throw FakePveException.Param("type", "property is missing and it is not optional");
            var item = Pending(node).FirstOrDefault(i => Equals(i["iface"], iface)) ?? throw new FakePveException(500, $"interface '{iface}' does not exist");
            foreach (var key in (form.GetValueOrDefault("delete") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries))
                item.Remove(key);
            // Like Proxmox: the IPv6 address comes from the request alone (absent: "manual"), and the presence of the VLAN option is enough to turn it on.
            if (!form.ContainsKey("cidr6"))
                item.Remove("cidr6");
            foreach (var (key, value) in form.Where(kv => kv.Key is not ("delete" or "type")))
            {
                if (key == "bridge_vlan_aware")
                {
                    item[key] = 1;
                    continue;
                }

                item[key] = key is "mtu" or "bridge_vlan_aware" or "autostart" && int.TryParse(value, CultureInfo.InvariantCulture, out var number) ? number : value;
                if (key == "cidr")
                    (item["method"], item["address"], item["netmask"]) = ("static", value.Split('/')[0], value.Split('/').ElementAtOrDefault(1));
            }
        }
    }

    internal void NetworkDelete(string node, string iface)
    {
        lock (_Lock)
        {
            EnsureNode(node);
            var pending = Pending(node);
            if (pending.RemoveAll(i => Equals(i["iface"], iface)) == 0)
                throw new FakePveException(500, $"interface '{iface}' does not exist");
        }
    }

    internal string NetworkApply(string node)
    {
        lock (_Lock)
        {
            EnsureNode(node);
            if (LoseNetworkApplyAnswer.Remove(node))
                throw new FakePveException(596, "Connection timed out");
            Tick();
            // Like Proxmox: interfaces.new replaces interfaces, then ifreload; a failed reload leaves the file replaced.
            if (_PendingNetwork.Remove(node, out var pending))
                _LiveNetwork[node] = pending;
            CutOnApply(node);
            return NewTask(node, "srvreload", "networking", () =>
            {
                if (FailNetworkApply.Remove(node))
                    throw new FakePveException(500, "ifreload -a failed: exit code 1");
            }, "reloading network config");
        }
    }

    internal void NetworkRevert(string node)
    {
        lock (_Lock)
        {
            EnsureNode(node);
            _PendingNetwork.Remove(node);
        }
    }
}

/// <summary>Network write routes of a node of the fake Proxmox (FakePveState.ReseauNoeud).</summary>
internal static class FakePveReseauNoeudApi
{
    public static void Map(RouteGroupBuilder api, FakePveState state)
    {
        api.MapPost("/nodes/{node}/network", async (string node, HttpRequest request) =>
        {
            if (state.NetworkCreateHold is { } hold && hold.Node == node)
                await hold.WaitAsync();
            state.NetworkCreate(node, await FakePveApp.FormAsync(request));
            return FakePveApp.Data(null);
        });
        api.MapPut("/nodes/{node}/network/{iface}", async (string node, string iface, HttpRequest request) =>
        {
            state.NetworkUpdate(node, iface, await FakePveApp.FormAsync(request));
            return FakePveApp.Data(null);
        });
        api.MapDelete("/nodes/{node}/network/{iface}", (string node, string iface) =>
        {
            state.NetworkDelete(node, iface);
            return FakePveApp.Data(null);
        });
        api.MapPut("/nodes/{node}/network", (string node) => FakePveApp.Data(state.NetworkApply(node)));
        api.MapDelete("/nodes/{node}/network", (string node) =>
        {
            state.NetworkRevert(node);
            return FakePveApp.Data(null);
        });
    }
}
