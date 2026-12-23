using System.Globalization;
using System.Text.Json;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using static Entities.Localization.Text;

namespace Wilco.Api.Proxmox;

/// <summary>
///     Quorum of a cluster (pure core, tested). Each node counts for its votes ("quorum_votes" of /cluster/config/nodes, one by
///     default like the Proxmox setting) and a connected QDevice brings one more. Quorum requires more than half of the expected votes: with 2 nodes without a QDevice, losing one
///     node loses it, and the survivor carrying VMs under HA isolates itself (fence) instead of restarting them.
/// </summary>
internal static class QuorumRules
{
    /// <summary>
    ///     GET /cluster/config/qdevice: empty object without a QDevice (no corosync-qdevice socket); otherwise the fields of
    ///     "corosync-qdevice-tool -sv" ("Model", "QNetd host", "State"…).
    /// </summary>
    public static (QDeviceState State, string? Host) ParseQDevice(JsonElement data)
    {
        if (data.ValueKind != JsonValueKind.Object)
            return (QDeviceState.Unknown, null);
        var fields = PveJson.TextMap(data);
        if (fields.Count == 0)
            return (QDeviceState.Absent, null);

        var host = fields.GetValueOrDefault("QNetd host");
        return fields.TryGetValue("State", out var state) && !state.StartsWith("Connected", StringComparison.OrdinalIgnoreCase)
            ? (QDeviceState.Disconnected, host)
            : (QDeviceState.Connected, host);
    }

    /// <summary>Read error that means "no QDevice": depending on the version, Proxmox answers 500 "QDevice not configured".</summary>
    public static bool MeansNotConfigured(string? message) =>
        message is not null && message.Contains("not configured", StringComparison.OrdinalIgnoreCase);

    /// <summary>Quorum holds: see <see cref="QuorumMajority.Holds" />.</summary>
    public static bool Holds(int presentVotes, int expectedVotes) => QuorumMajority.Holds(presentVotes, expectedVotes);

    /// <summary>
    ///     Does the cluster have quorum now? Expected votes: the nodes and the configured QDevice; present: the online nodes and
    ///     the QDevice if it answers. Null when the answer depends on a QDevice that could not be read.
    /// </summary>
    public static bool? HasQuorum(int nodes, int onlineNodes, QDeviceState qdevice) => ByQDevice(qdevice, (expected, present) =>
        Holds(onlineNodes + present, nodes + expected));

    /// <summary>
    ///     Would losing one more node (among the online ones) lose quorum? Null when the answer depends on a QDevice that
    ///     could not be read. A single node has no quorum to lose.
    /// </summary>
    public static bool? NodeLossBreaksQuorum(int nodes, int onlineNodes, QDeviceState qdevice) =>
        nodes < 2 ? false : LossByQDevice(qdevice, (expected, present) => !Holds(onlineNodes - 1 + present, nodes + expected));

    /// <summary>
    ///     Would quorum fall if all these nodes stopped together ("Zone by zone")? Present votes: those of the online
    ///     nodes outside the group; expected: all. Null when the answer depends on a QDevice that could not be read.
    /// </summary>
    /// <param name="nodes">Cluster nodes: name, votes, online.</param>
    /// <param name="group">Nodes that would stop together.</param>
    /// <param name="qdevice">State of the QDevice.</param>
    public static bool? GroupLossBreaksQuorum(IReadOnlyList<(string Node, int Votes, bool Online)> nodes, IReadOnlyCollection<string> group, QDeviceState qdevice)
    {
        ArgumentNullException.ThrowIfNull(nodes);
        ArgumentNullException.ThrowIfNull(group);
        var expected = nodes.Sum(n => n.Votes);
        var remaining = nodes.Where(n => n.Online && !group.Contains(n.Node, StringComparer.Ordinal)).Sum(n => n.Votes);
        return LossByQDevice(qdevice, (q, p) => !Holds(remaining + p, expected + q));
    }

    /// <summary>
    ///     "Would losing these nodes break quorum" according to the QDevice. Unreadable: it may also be configured and silent (one more
    ///     expected vote, none present), the worst case; the answer only holds if it is the same from the worst (silent) to the best (connected),
    ///     absent being in between. Otherwise unknown (a group: node by node fallback; a single node: warning, never "fits").
    /// </summary>
    private static bool? LossByQDevice(QDeviceState qdevice, Func<int, int, bool> breaks) =>
        qdevice == QDeviceState.Unknown ? breaks(1, 0) == breaks(1, 1) ? breaks(1, 1) : null : ByQDevice(qdevice, breaks);

    /// <summary>
    ///     The rule according to the QDevice (expected vote, present vote): connected (1, 1), unreachable (1, 0), absent (0, 0); unreadable: the
    ///     answer if it is the same with or without it, otherwise null.
    /// </summary>
    private static bool? ByQDevice(QDeviceState qdevice, Func<int, int, bool> rule) => qdevice switch
    {
        QDeviceState.Connected => rule(1, 1),
        QDeviceState.Disconnected => rule(1, 0),
        QDeviceState.Absent => rule(0, 0),
        _ => rule(0, 0) == rule(1, 1) ? rule(0, 0) : null
    };

    /// <summary>
    ///     Votes of each node read from GET /cluster/config/nodes ("quorum_votes", text or number); a missing node or one without a readable
    ///     value keeps one vote.
    /// </summary>
    public static IReadOnlyDictionary<string, int> ParseVotes(JsonElement nodes)
    {
        var votes = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var node in PveJson.Objects(nodes))
        {
            var fields = PveJson.TextMap(node);
            var name = fields.GetValueOrDefault("name") ?? fields.GetValueOrDefault("node");
            if (name is not null && int.TryParse(fields.GetValueOrDefault("quorum_votes"), NumberStyles.None, CultureInfo.InvariantCulture, out var count))
                votes[name] = count;
        }

        return votes;
    }

    /// <summary>
    ///     Quorum according to the votes of each node (online or not): present = votes of the online nodes, expected = all; losing one more
    ///     host removes the online node with the most votes (the worst case).
    /// </summary>
    public static QuorumDto Describe(IReadOnlyList<(int Votes, bool Online)> nodes, QDeviceState qdevice, string? host, string? error)
    {
        ArgumentNullException.ThrowIfNull(nodes);
        var expected = nodes.Sum(n => n.Votes);
        var present = nodes.Where(n => n.Online).Sum(n => n.Votes);
        var heaviest = nodes.Where(n => n.Online).Select(n => n.Votes).DefaultIfEmpty(0).Max();
        return Describe(nodes.Count, nodes.Count(n => n.Online), qdevice, host, error) with
        {
            HasQuorum = ByQDevice(qdevice, (q, p) => Holds(present + p, expected + q)),
            NodeLossBreaksQuorum = nodes.Count < 2 ? false : LossByQDevice(qdevice, (q, p) => !Holds(present - heaviest + p, expected + q))
        };
    }

    public static QuorumDto Describe(int nodes, int onlineNodes, QDeviceState qdevice, string? host, string? error) => new()
    {
        Nodes = nodes,
        OnlineNodes = onlineNodes,
        QDevice = qdevice,
        QDeviceHost = host,
        QDeviceError = error,
        HasQuorum = HasQuorum(nodes, onlineNodes, qdevice),
        NodeLossBreaksQuorum = NodeLossBreaksQuorum(nodes, onlineNodes, qdevice)
    };

    /// <summary>
    ///     Refusal of the "Put under HA" tool on this cluster, or null: a single node, or two nodes without a QDevice (or whose QDevice
    ///     could not be read: when in doubt, we refuse).
    /// </summary>
    public static string? HaRefusal(QuorumDto quorum) => quorum switch
    {
        { Nodes: < 2 } => Messages.N3_Ha_SingleNode,
        { Nodes: 2, QDevice: QDeviceState.Absent } => Messages.N3_Ha_TwoNodes,
        { Nodes: 2, QDevice: QDeviceState.Unknown } => F(Messages.N3_Ha_QDeviceUnknown, quorum.QDeviceError ?? "?"),
        _ => null
    };

    /// <summary>Remark of the HA preview about quorum holding.</summary>
    public static string HaNote(QuorumDto quorum)
    {
        if (quorum.QDevice == QDeviceState.Disconnected)
            return F(Messages.N3_Ha_QDeviceDisconnected, quorum.QDeviceHost ?? "");
        if (quorum.NodeLossBreaksQuorum == true)
            return F(Messages.N3_Capacity_QuorumOffline, quorum.OnlineNodes, quorum.Nodes);
        var qdevice = quorum.QDevice == QDeviceState.Connected ? $" + QDevice {quorum.QDeviceHost}".TrimEnd() : "";
        return F(Messages.N3_Ha_QuorumOk, quorum.Nodes, qdevice);
    }
}
