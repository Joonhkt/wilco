using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Wilco.FakePve;

/// <summary>
///     Adding a node and full cluster shutdown, in the real format: GET /cluster/config/join (join information, like Proxmox's "Join
///     Information"); a spare node outside the cluster (the next one in the series: pve-node-04 for 3 nodes), reachable through the simulated
///     SSH key ("check", "join-facts", "join": pvecm add, checks of the script); stopping and powering on the nodes are those of
///     maintenance (POST /nodes/{node}/status, <see cref="PowerOn" />). Test helper: boot order of a VM ("startup").
/// </summary>
public sealed partial class FakePveState
{
    /// <summary>Spare node, outside the cluster, ready to join it: the next one in the series.</summary>
    public string SpareNode
    {
        get
        {
            lock (_Lock)
                return SpareName();
        }
    }

    private string SpareName() => string.Create(CultureInfo.InvariantCulture, $"{Options.NodePrefix}-{_Nodes.Count + 1:00}");

    /// <summary>Address of the spare node: the one it would have in the series (SiteNet(graine, 0).{10 + rang}).</summary>
    public string SpareAddress
    {
        get
        {
            lock (_Lock)
                return string.Create(CultureInfo.InvariantCulture, $"{SiteNet(Options.Seed, 0)}.{10 + _Nodes.Count + 1}");
        }
    }

    /// <summary>SHA-256 fingerprint of a node's pve-ssl certificate, in the Proxmox format (like GET /nodes/{node}/certificates/info).</summary>
    private string NodeFingerprint(string node) =>
        string.Join(':', SHA256.HashData(Encoding.UTF8.GetBytes($"{Options.ClusterName}/{node}")).Select(b => b.ToString("X2", CultureInfo.InvariantCulture)));

    /// <summary>
    ///     GET /cluster/config/join: nodes of corosync.conf with the address and fingerprint of their API, proposed node (the one answering), totem;
    ///     a standalone node is not in a cluster (500, like Proxmox).
    /// </summary>
    internal Dictionary<string, object?> JoinInfo()
    {
        lock (_Lock)
        {
            TickNodes();
            if (_Nodes.Count < 2)
                throw new FakePveException(500, "unable to read file '/etc/pve/corosync.conf' - No such file or directory");
            var nodes = _Nodes.Select((n, i) =>
            {
                var node = new Dictionary<string, object?>
                {
                    ["name"] = n.Name, ["nodeid"] = (i + 1).ToString(CultureInfo.InvariantCulture), ["pve_addr"] = n.Ip, ["pve_fp"] = NodeFingerprint(n.Name),
                    ["quorum_votes"] = "1", ["ring0_addr"] = n.Ip
                };
                for (var link = 1; link < Options.CorosyncLinks; link++)
                    node[$"ring{link}_addr"] = $"172.27.{Options.Seed + 10 * (link - 1)}.{i + 1}";
                return node;
            }).ToList();
            var interfaces = Enumerable.Range(0, Options.CorosyncLinks)
                .ToDictionary(l => l.ToString(CultureInfo.InvariantCulture), l => (object?)new Dictionary<string, object?> { ["linknumber"] = l.ToString(CultureInfo.InvariantCulture) });
            return new Dictionary<string, object?>
            {
                ["config_digest"] = "5e117e4f1d04a7695dd5d137fa86f6a4a767048c",
                ["nodelist"] = nodes,
                ["preferred_node"] = _Nodes[0].Name,
                ["totem"] = new Dictionary<string, object?>
                {
                    ["cluster_name"] = Options.ClusterName, ["config_version"] = _Nodes.Count.ToString(CultureInfo.InvariantCulture), ["interface"] = interfaces,
                    ["ip_version"] = "ipv4-6", ["link_mode"] = "passive", ["secauth"] = "on", ["version"] = "2"
                }
            };
        }
    }

    /// <summary>
    ///     SSH key simulated on the spare node (outside the cluster): "check", "join-facts &lt;ip&gt;" (version, VMs, cluster, ping of the member),
    ///     "join membre,empreinte,lien0[,lien1]" (pvecm add: cluster member, fingerprint of its certificate, quorum). Null: it is not that node.
    /// </summary>
    private object? SpareSsh(string node, string? command, string? input = null)
    {
        lock (_Lock)
        {
            TickNodes();
            if (_Nodes.Any(n => n.Name == node) || node != SpareName())
                return null;
            var hostKey = $"SHA256:fake-{node}-host-key";
            object Answer(int exit, params string[] output) => new { exit, hostKey, output };
            // Preparation of the new host (FakePveState.NouvelHote).
            if (OnboardingSsh(node, command, input, Answer) is { } onboarding)
                return onboarding;
            var parts = (command ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var argument = parts.Length > 1 ? parts[1] : "";
            switch (parts.FirstOrDefault())
            {
                case "check" when parts.Length == 1:
                    return Answer(0, $"wilco-maint {FakeScriptVersion.Text(Options.SshScriptVersion)} {node}");
                case "self-update" when Options.SshScriptVersion >= 2:
                    return Answer(0, $"wilco-maint {FakeScriptVersion.Text(Options.SshScriptVersion)} {node}");
                case "join-facts" when parts.Length == 2 && Options.SshScriptVersion >= 12:
                    var reach = _Nodes.Any(n => n.Online && n.Ip == argument);
                    return Answer(0, $"pve={((Dictionary<string, object?>)Version())["version"]}", "guests=0", "cluster=0", $"reach={(reach ? 1 : 0)}");
                case "join" when parts.Length == 2 && Options.SshScriptVersion >= 12:
                    return Join(node, argument, Answer);
                default:
                    return Answer(2, $"commande refusée : {command}");
            }
        }
    }

    /// <summary>pvecm add on the spare node: checks of the script, then those of Proxmox (member, fingerprint, quorum); the node comes online.</summary>
    private object Join(string node, string argument, Func<int, string[], object> answer)
    {
        var fields = argument.Split(',');
        if (fields.Length is < 3 or > 4 || fields.Any(f => f.Length == 0))
            return answer(2, [$"commande refusée : join {argument}"]);
        var (member, fingerprint, link0) = (fields[0], fields[1], fields[2]);
        var target = _Nodes.FirstOrDefault(n => n.Ip == member);
        if (target is null || !target.Online)
            return answer(255, [$"500 Can't connect to {member}:8006 (Connection refused)"]);
        if (fingerprint != NodeFingerprint(target.Name))
            return answer(255, [$"Error: fingerprint mismatch for {member}"]);
        if (fields.Length == 3 && Options.CorosyncLinks > 1)
            return answer(255, ["missing link1 address for cluster with 2 links"]);
        if (_Nodes.Count(n => n.Online) * 2 <= _Nodes.Count)
            return answer(255, ["cluster not ready - no quorum?"]);

        _Nodes.Add(new FakeNode { Name = node, Ip = link0, StartedAt = DateTimeOffset.UtcNow, MaxMem = NodeMemory });
        _JoinedNodes.Add(node);
        return answer(0,
        [
            $"Establishing API connection with host '{member}'", "Login succeeded.", "check cluster join API version", "Request addition of this node",
            "Join request OK, finishing setup locally", "stopping pve-cluster service", "backup old database to '/var/lib/pve-cluster/backup/config-1760563200.sql.gz'",
            "waiting for quorum...OK", "(re)generate node files", "generate new node certificate", "merge authorized SSH keys",
            "generated new node certificate, restart pveproxy and pvedaemon services", $"successfully added node '{node}' to cluster.", $"joined={node}"
        ]);
    }

    /// <summary>Boot order of a VM ("startup: order=N"), for the full shutdown tests.</summary>
    public void SetStartupOrder(int vmId, int order)
    {
        lock (_Lock)
            _Guests.First(g => g.VmId == vmId).Config["startup"] = string.Create(CultureInfo.InvariantCulture, $"order={order}");
    }

    /// <summary>Full boot order of a VM ("startup", e.g. "order=1,up=30"), for the bulk start tests.</summary>
    public void SetStartup(int vmId, string startup)
    {
        lock (_Lock)
            _Guests.First(g => g.VmId == vmId).Config["startup"] = startup;
    }

    /// <summary>Nodes of the cluster and their state (tests).</summary>
    public IReadOnlyList<(string Name, bool Online)> NodeStates()
    {
        lock (_Lock)
            return [.. _Nodes.Select(n => (n.Name, n.Online))];
    }

    /// <summary>Running VMs of the cluster (tests).</summary>
    public IReadOnlyList<int> RunningGuests()
    {
        lock (_Lock)
            return [.. _Guests.Where(g => g.Status == "running").Select(g => g.VmId).Order()];
    }
}

/// <summary>Routes for adding a node (FakePveState.AjoutNoeud).</summary>
internal static class FakePveAjoutNoeudApi
{
    public static void Map(RouteGroupBuilder api, FakePveState state) =>
        api.MapGet("/cluster/config/join", () => FakePveApp.Data(state.Audited("/", state.JoinInfo)));
}
