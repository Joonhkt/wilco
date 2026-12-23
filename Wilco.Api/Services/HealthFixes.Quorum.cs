using System.Globalization;
using System.Text.Json;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

// Health, actions of the "quorum and network" family. None runs on its own: an action on the quorum or the network
// can bring the cluster down; the dialog says what can break. Never "pvecm expected 1". corosync-missing-link: CorosyncLinkFix.

/// <summary>MTU change of a node: the "net-apply" lines (ports first, then the targeted interface).</summary>
internal sealed record MtuNodeChange(string Node, IReadOnlyList<NetPlanLine> Lines);

/// <summary>Plan of an interface: the lines to send, or the port that wilco refuses to raise (type, VLAN, OVS).</summary>
internal sealed record MtuPlan(IReadOnlyList<NetPlanLine> Lines, string? RefusedPort = null, string? RefusedType = null);

/// <summary>Pure core of the quorum and network actions (tested without Proxmox).</summary>
internal static class QuorumFixRules
{
    /// <summary>Port of the qnetd (corosync-qnetd) on the third host.</summary>
    public const int QnetdPort = 5403;

    private static readonly HashSet<string> _RaisableTypes = new(["eth", "bond", "vlan"], StringComparer.Ordinal);

    /// <summary>Target MTU of a bridge: that of most nodes; on a tie, the largest (jumbo frames already in service do not break).</summary>
    public static int TargetMtu(IReadOnlyDictionary<int, IReadOnlyList<string>> nodesByMtu)
    {
        ArgumentNullException.ThrowIfNull(nodesByMtu);
        return nodesByMtu.OrderByDescending(m => m.Value.Count).ThenByDescending(m => m.Key).Select(m => m.Key).FirstOrDefault(HostRules.DefaultMtu);
    }

    /// <summary>
    ///     "net-apply" lines to bring <paramref name="iface" /> to <paramref name="target" />: its smaller ports raised first
    ///     (NIC, bond or VLAN: the slaves of a bond and the parent of a VLAN before it), then the interface. A smaller OVS port: refusal.
    ///     Missing interface: no line.
    /// </summary>
    public static MtuPlan Plan(IReadOnlyList<HostInterface> interfaces, string iface, int target)
    {
        ArgumentNullException.ThrowIfNull(interfaces);
        var byName = interfaces.GroupBy(i => i.Name, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        if (!byName.TryGetValue(iface, out var root))
            return new MtuPlan([]);
        if (root.Type != "bridge" && !_RaisableTypes.Contains(root.Type))
            return new MtuPlan([], root.Name, root.Type);
        var lines = new List<NetPlanLine>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        (string Port, string Type)? Raise(HostInterface item, bool isRoot)
        {
            if (!seen.Add(item.Name))
                return null;
            foreach (var port in item.Ports.Select(p => byName.GetValueOrDefault(p)).OfType<HostInterface>().Where(p => p.Mtu < target))
            {
                if (!_RaisableTypes.Contains(port.Type))
                    return (port.Name, port.Type);
                if (Raise(port, false) is { } refused)
                    return refused;
            }

            if (item.Mtu != target && (isRoot || item.Mtu < target))
                lines.Add(new NetPlanLine(false, item.Name, [new("mtu", target.ToString(CultureInfo.InvariantCulture))]));
            return null;
        }

        return Raise(root, true) is { } refusal ? new MtuPlan([], refusal.Port, refusal.Type) : new MtuPlan(lines);
    }

    /// <summary>The network read again after "net-apply" does carry the targeted MTU on each interface of the plan.</summary>
    public static bool Applied(IReadOnlyList<HostInterface> after, IReadOnlyList<NetPlanLine> lines, int target)
    {
        ArgumentNullException.ThrowIfNull(after);
        ArgumentNullException.ThrowIfNull(lines);
        return lines.All(l => after.FirstOrDefault(i => i.Name == l.Iface) is { } i && i.Mtu == target);
    }

    /// <summary>Subject of a "port smaller than its bridge" item: "node/bridge/port".</summary>
    public static (string Node, string Bridge, string Port)? PortSubject(string? subject) =>
        (subject ?? "").Split('/') is [{ Length: > 0 } node, { Length: > 0 } bridge, { Length: > 0 } port] ? (node, bridge, port) : null;
}

/// <summary>
///     dc-quorum: diagnosis by the cluster state (online nodes); nodes off: each powered back on by its IPMI
///     (<c>NodeHardwareService.PowerOnAsync</c>, arming, "NodePowerOn" audit). All on (isolated node): the isolated node is named from
///     the reading of the links of each node (<see cref="CorosyncRules.IsolatedNodes" />) and corosync is restarted on it only, through the
///     "corosync-restart" verb of the script (arming, audit 2254); frozen (silent SSH), "Restart through IPMI". Isolated one not found:
///     corosync restarted on each node, one by one, stop at the first failure. Never "pvecm expected 1".
/// </summary>
internal sealed class QuorumLostFix(IInventoryService inventory, INodeHardwareService hardware, NodeSshService ssh, INodeTuningService? tuning = null,
    IProxmoxClientFactory? clients = null) : IHealthFix
{
    public IReadOnlyCollection<string> Checks { get; } = [HealthCheckIds.QuorumLost];
    public bool IsSafeAuto => false;
    public bool IsDeletion => false;
    public bool IsHeavyRead => true;

    /// <summary>The action of the plan: power on nodes that are off, restart corosync, or restart a frozen node through IPMI.</summary>
    private enum Move
    {
        PowerOn,
        Restart,
        PowerCycle
    }

    /// <summary>Isolated node named by the reading of the links (null: unreadable, or nobody stands apart).</summary>
    private async Task<(string Node, bool Frozen)?> IsolatedAsync(DatacenterRecord datacenter, IReadOnlyList<NodeSummary> nodes, CancellationToken ct)
    {
        if (tuning is null || clients is null)
            return null;
        try
        {
            var names = CorosyncRules.NodeNames(await clients.CreateReader(datacenter).GetAsync<JsonElement>("cluster/config/nodes", ct: ct));
            var outputs = await tuning.CorosyncLinkOutputsAsync(datacenter, nodes, ct);
            var isolated = CorosyncRules.IsolatedNodes(outputs, names, [.. nodes.Select(n => n.Name)]);
            return isolated is [var node] ? (node, !outputs.ContainsKey(node)) : null;
        }
        catch (ApiException)
        {
            return null;
        }
    }

    private async Task<(HealthFixDiagnosis Diagnosis, IReadOnlyList<string> Nodes, Move Move)> PlanAsync(HealthFixContext context, CancellationToken ct)
    {
        var datacenter = await inventory.GetDatacenterAsync(context.TargetId, ct);
        var nodes = await inventory.GetNodesAsync(datacenter, ct);
        var offline = nodes.Where(n => !n.Online).Select(n => n.Name).Order(StringComparer.Ordinal).ToList();
        if (offline.Count == 0)
        {
            var all = nodes.Select(n => n.Name).Order(StringComparer.Ordinal).ToList();
            if (await IsolatedAsync(datacenter, nodes, ct) is not { } isolated)
            {
                return (new HealthFixDiagnosis(Messages.Sante_Fix_Quorum_AllOn, Messages.Sante_Fix_Quorum_Restart, "bi-arrow-repeat", ObjectList.Lines(all)),
                    all, Move.Restart);
            }

            if (!isolated.Frozen)
            {
                return (new HealthFixDiagnosis(F(Messages.Sante_Fix_Quorum_Isolated, isolated.Node), Messages.Sante_Fix_Quorum_Restart, "bi-arrow-repeat", isolated.Node),
                    [isolated.Node], Move.Restart);
            }

            // Frozen: on but silent. The cold restart follows the same safeguards as "Restart through the IPMI" of a silent node.
            var cause = F(Messages.Sante_Fix_Quorum_Frozen, isolated.Node);
            var card = await hardware.GetAsync(context.TargetId, isolated.Node, ct);
            if (card.Card is null || !card.Read)
                return (new HealthFixDiagnosis(cause, Blocker: F(Messages.Sante_Fix_Quorum_NoCard, isolated.Node, card.Error ?? Messages.Sante_Fix_Quorum_CardMissing)), [], Move.PowerCycle);
            if (NodeHardwareRules.PowerCycleRefusal(nodes, isolated.Node, frozenByLinks: true) is { } refusal)
                return (new HealthFixDiagnosis(cause, Blocker: refusal), [], Move.PowerCycle);
            var running = NodeHardwareRules.GuestsThatMayRun(await inventory.GetGuestsAsync(datacenter, ct), isolated.Node).Select(g => g.Name).Take(5).ToList();
            return running.Count > 0
                ? (new HealthFixDiagnosis(cause, Blocker: F(Messages.Hardware_PowerCycleGuests, isolated.Node, ObjectList.Block(running))), [], Move.PowerCycle)
                : (new HealthFixDiagnosis(cause, Messages.Sante_Fix_PowerCycle_Gesture, "bi-arrow-repeat", isolated.Node), [isolated.Node], Move.PowerCycle);
        }

        var ready = new List<string>();
        var refused = new List<string>();
        foreach (var node in offline)
        {
            var dto = await hardware.GetAsync(context.TargetId, node, ct);
            if (dto.Card is not null && dto.Read && dto.CanPowerOn)
                ready.Add(node);
            else
                refused.Add(F(Messages.Sante_Fix_Quorum_NoCard, node, dto.Card is null ? Messages.Sante_Fix_Quorum_CardMissing : dto.Error ?? Messages.Sante_Fix_Quorum_CardOn));
        }

        var line = F(Words.Of(offline.Count, Messages.Sante_Fix_Quorum_CauseOne, Messages.Sante_Fix_Quorum_Cause), offline.Count == 1 ? offline[0] : ObjectList.Block(offline), nodes.Count);
        return ready.Count == 0
            ? (new HealthFixDiagnosis(line, Messages.Sante_Fix_Quorum_Gesture, "bi-power", Blocker: ObjectList.Lines(refused)), [], Move.PowerOn)
            : (new HealthFixDiagnosis(refused.Count == 0 ? line : ObjectList.Lines([line, .. refused]), Messages.Sante_Fix_Quorum_Gesture, "bi-power",
                ObjectList.Lines(ready)), ready, Move.PowerOn);
    }

    public async Task<HealthFixDiagnosis> DiagnoseAsync(HealthFixContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        return (await PlanAsync(context, ct)).Diagnosis;
    }

    public async Task<OperationResult> ApplyAsync(HealthFixContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        var (diagnosis, nodes, move) = await PlanAsync(context, ct);
        if (diagnosis.Blocker is not null || nodes.Count == 0)
            throw ApiException.InvalidState(diagnosis.Blocker ?? diagnosis.Cause);
        if (move == Move.PowerCycle)
        {
            // The plan has just read the links again: the node is isolated and frozen, its inventory "online" is not a refusal.
            await hardware.PowerCycleAsync(context.TargetId, nodes[0], context.User, ct, frozenByLinks: true);
            return new OperationResult();
        }

        if (move == Move.Restart)
            return await HealthFixScript.EachAsync(ssh, await inventory.GetDatacenterAsync(context.TargetId, ct), nodes, NodeSshCommand.CorosyncRestart,
                context.User, ct);
        // One by one: each power-on is armed and audited by the IPMI service; a refusal stops what follows (nothing else is attempted).
        foreach (var node in nodes)
            await hardware.PowerOnAsync(context.TargetId, node, context.User, ct);
        return new OperationResult();
    }
}

/// <summary>
///     quorum-qdevice: diagnosis from wilco (QDevice address read in <c>/cluster/config/qdevice</c>, port 5403 of the qnetd); qnetd
///     reached: corosync-qdevice restarted on each node, one by one ("qdevice-restart" verb, arming, audit 2256). qnetd silent:
///     it is restarted on the third host, where the application has no key, action greyed with the reason.
/// </summary>
internal sealed class QDeviceDownFix(IInventoryService inventory, IProxmoxClientFactory clients, INodeReachability reach, ISettingsService settings,
    NodeSshService ssh) : IHealthFix
{
    public IReadOnlyCollection<string> Checks { get; } = [HealthCheckIds.QDeviceDown];
    public bool IsSafeAuto => false;
    public bool IsDeletion => false;

    public async Task<HealthFixDiagnosis> DiagnoseAsync(HealthFixContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        var datacenter = await inventory.GetDatacenterAsync(context.TargetId, ct);
        string? host;
        try
        {
            (_, host) = QuorumRules.ParseQDevice(await clients.CreateReader(datacenter).GetAsync<JsonElement>("cluster/config/qdevice", ct: ct));
        }
        catch (ApiException)
        {
            host = null;
        }

        if (string.IsNullOrWhiteSpace(host))
            return new HealthFixDiagnosis(HealthFixService.CauseOf(context.Finding), Messages.Sante_Fix_QDevice_Gesture, "bi-arrow-repeat",
                Blocker: Messages.Sante_Fix_QDevice_NoHost);
        // The light read of the line does not probe qnetd over TCP; the dialog does.
        if (context.Light)
            return new HealthFixDiagnosis(HealthFixService.CauseOf(context.Finding), Messages.Sante_Fix_QDevice_Gesture, "bi-arrow-repeat", host);
        var timeout = TimeSpan.FromSeconds(Math.Max(1, settings.GetInteger(MaintenanceSettings.ReturnProbeTimeoutSeconds)));
        var reached = (await reach.ConnectAsync(host, QuorumFixRules.QnetdPort, timeout, ct)).Reached;
        var cause = string.Format(CultureInfo.CurrentCulture, reached ? Messages.Sante_Fix_QDevice_QnetdUp : Messages.Sante_Fix_QDevice_QnetdDown, host);
        if (!reached)
            return new HealthFixDiagnosis(cause, Messages.Sante_Fix_QDevice_Gesture, "bi-arrow-repeat", host, Messages.Sante_Fix_QDevice_ThirdHost);
        var nodes = (await inventory.GetNodesAsync(datacenter, ct)).Where(n => n.Online).Select(n => n.Name).Order(StringComparer.Ordinal);
        return new HealthFixDiagnosis(cause, Messages.Sante_Fix_QDevice_Gesture, "bi-arrow-repeat", ObjectList.Lines(nodes));
    }

    public async Task<OperationResult> ApplyAsync(HealthFixContext context, CancellationToken ct)
    {
        var diagnosis = await DiagnoseAsync(context, ct);
        if (diagnosis.Blocker is { } blocker)
            throw ApiException.InvalidState(blocker);
        var datacenter = await inventory.GetDatacenterAsync(context.TargetId, ct);
        var nodes = (await inventory.GetNodesAsync(datacenter, ct)).Where(n => n.Online).Select(n => n.Name).Order(StringComparer.Ordinal).ToList();
        return await HealthFixScript.EachAsync(ssh, datacenter, nodes, NodeSshCommand.QDeviceRestart, context.User, ct);
    }
}

/// <summary>
///     network-bridge-mtu ("Align the MTU") and network-port-mtu ("Raise the port MTU"): network of each node read again, targeted MTU (that
///     of most nodes, or that of the bridge for a port), then through the maintenance key, one node at a time: "net-apply" (ports
///     first, the old configuration comes back on its own after the configured delay), check (the node answers, the MTU is read again),
///     "net-keep". Failed check: "net-revert" and stop; node lost: stop, it comes back on its own. Never done on its own.
/// </summary>
internal sealed class MtuAlignFix(IInventoryService inventory, IProxmoxClientFactory clients, NodeSshService ssh, ISettingsService settings) : IHealthFix
{
    public IReadOnlyCollection<string> Checks { get; } = [HealthCheckIds.BridgeMtu, HealthCheckIds.PortMtu];
    public bool IsSafeAuto => false;
    public bool IsDeletion => false;

    private sealed record Plan(HealthFixDiagnosis Diagnosis, DatacenterRecord? Datacenter = null, string Iface = "", int Target = 0,
        IReadOnlyList<MtuNodeChange>? Changes = null);

    private int RevertSeconds => (int)Math.Clamp(settings.GetInteger(NouvelHoteSettings.NetworkRevertSeconds), NodeSshRules.NetRevertMinSeconds,
        NodeSshRules.NetRevertMaxSeconds);

    private static async Task<IReadOnlyList<HostInterface>> ReadAsync(ProxmoxClient reader, string node, CancellationToken ct) =>
        HostRules.Interfaces(await reader.GetAsync<JsonElement>($"nodes/{Uri.EscapeDataString(node)}/network", ct: ct));

    private async Task<Plan> PlanAsync(HealthFixContext context, CancellationToken ct)
    {
        var cause = HealthFixService.CauseOf(context.Finding);
        var port = context.Check == HealthCheckIds.PortMtu;
        var gesture = port ? Messages.Sante_Fix_MtuPort_Gesture : Messages.Sante_Fix_Mtu_Gesture;
        Plan Blocked(string blocker) => new(new HealthFixDiagnosis(cause, gesture, "bi-ethernet", Blocker: blocker));

        var datacenter = await inventory.GetDatacenterAsync(context.TargetId, ct);
        var nodes = await inventory.GetNodesAsync(datacenter, ct);
        var reader = clients.CreateReader(datacenter);
        var read = new Dictionary<string, IReadOnlyList<HostInterface>>(StringComparer.Ordinal);
        string iface;
        int target;
        if (port)
        {
            if (QuorumFixRules.PortSubject(context.Subject) is not { } subject)
                return Blocked(F(Messages.Sante_Fix_Mtu_Unread, context.Subject, ""));
            if (nodes.FirstOrDefault(n => n.Name == subject.Node) is not { Online: true })
                return Blocked(F(Messages.Sante_Fix_Mtu_NodeOffline, subject.Node));
            try
            {
                read[subject.Node] = await ReadAsync(reader, subject.Node, ct);
            }
            catch (ApiException ex)
            {
                return Blocked(F(Messages.Sante_Fix_Mtu_Unread, subject.Node, ex.Message));
            }

            if (read[subject.Node].FirstOrDefault(i => i.Name == subject.Bridge) is not { } bridge)
                return Blocked(Messages.Sante_Fix_Mtu_Nothing);
            iface = subject.Port;
            target = bridge.Mtu;
        }
        else
        {
            iface = context.Subject ?? "";
            foreach (var node in nodes)
            {
                if (!node.Online)
                    return Blocked(F(Messages.Sante_Fix_Mtu_NodeOffline, node.Name));
                try
                {
                    read[node.Name] = await ReadAsync(reader, node.Name, ct);
                }
                catch (ApiException ex)
                {
                    return Blocked(F(Messages.Sante_Fix_Mtu_Unread, node.Name, ex.Message));
                }
            }

            if (HostRules.BridgeMtuMismatches(read).FirstOrDefault(m => m.Bridge == iface) is not { } mismatch)
                return Blocked(Messages.Sante_Fix_Mtu_Nothing);
            target = QuorumFixRules.TargetMtu(mismatch.NodesByMtu);
        }

        var changes = new List<MtuNodeChange>();
        foreach (var (node, interfaces) in read.OrderBy(r => r.Key, StringComparer.Ordinal))
        {
            var plan = QuorumFixRules.Plan(interfaces, iface, target);
            if (plan.RefusedPort is { } refused)
                return Blocked(F(Messages.Sante_Fix_Mtu_PortKind, refused, node, plan.RefusedType));
            if (plan.Lines.Count > 0)
                changes.Add(new MtuNodeChange(node, plan.Lines));
        }

        if (changes.Count == 0)
            return Blocked(Messages.Sante_Fix_Mtu_Nothing);
        var list = ObjectList.Block(changes.Select(c => $"{c.Node} : {string.Join(", ", c.Lines.Select(l => l.Iface))}"));
        return new Plan(new HealthFixDiagnosis(F(Messages.Sante_Fix_Mtu_Cause, iface, HostRules.Number(target), list, RevertSeconds), gesture, "bi-ethernet",
            F(Messages.Sante_Fix_Mtu_Target, iface, HostRules.Number(target), ObjectList.Block(changes.Select(c => c.Node)))), datacenter, iface, target, changes);
    }

    public async Task<HealthFixDiagnosis> DiagnoseAsync(HealthFixContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        return (await PlanAsync(context, ct)).Diagnosis;
    }

    public async Task<OperationResult> ApplyAsync(HealthFixContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        var plan = await PlanAsync(context, ct);
        if (plan.Diagnosis.Blocker is { } blocker)
            throw ApiException.InvalidState(blocker);
        if (plan is not { Datacenter: { } datacenter, Changes: { } changes })
            throw ApiException.InvalidState(Messages.Sante_Fix_Mtu_Nothing);

        var seconds = RevertSeconds;
        var reader = clients.CreateReader(datacenter);
        try
        {
            // One node at a time: a lost node stops everything, the others keep their network.
            foreach (var change in changes)
                await ApplyNodeAsync(datacenter, reader, change, plan, seconds, context.User, ct);
        }
        finally
        {
            inventory.Invalidate(datacenter.Id);
        }

        return new OperationResult();
    }

    private async Task ApplyNodeAsync(DatacenterRecord datacenter, ProxmoxClient reader, MtuNodeChange change, Plan plan, int seconds, AppUser user,
        CancellationToken ct)
    {
        var node = change.Node;
        var input = NodeSshRules.NetPlanInput(change.Lines) ?? throw ApiException.InvalidState(Messages.Sante_Fix_Mtu_Nothing);
        var mtu = HostRules.Number(plan.Target);
        var ifaces = string.Join(", ", change.Lines.Select(l => l.Iface));
        var run = await ssh.RunAsync(datacenter, node, NodeSshCommand.NetApply, user, _ => Task.CompletedTask, ct, NodeSshRules.NetApplyArgument(seconds),
            input: input, auditDetails: F(Messages.Sante_Fix_Mtu_Audit, ifaces, mtu, node, seconds), auditAction: AuditActions.NodeMtu);
        var answers = (await ssh.RunAsync(datacenter, node, NodeSshCommand.Check, user, _ => Task.CompletedTask, ct)).Success;
        if (!answers)
            throw ApiException.InvalidState(F(Messages.Sante_Fix_Mtu_Lost, node, seconds));
        if (!run.Success)
            throw ApiException.InvalidState(F(Messages.Sante_Fix_Mtu_Failed, node, run.Tail is { Length: > 0 } tail ? $"{run.Error} {tail}" : run.Error));

        IReadOnlyList<HostInterface> after;
        try
        {
            after = await ReadAsync(reader, node, ct);
        }
        catch (ApiException)
        {
            after = [];
        }

        if (!QuorumFixRules.Applied(after, change.Lines, plan.Target))
        {
            await ssh.RunAsync(datacenter, node, NodeSshCommand.NetRevert, user, _ => Task.CompletedTask, ct,
                auditDetails: F(Messages.Sante_Fix_Mtu_AuditRevert, ifaces, node), auditAction: AuditActions.NodeMtu);
            throw ApiException.InvalidState(F(Messages.Sante_Fix_Mtu_Failed, node, F(Messages.Sante_Fix_Mtu_NotRead, mtu)));
        }

        var keep = await ssh.RunAsync(datacenter, node, NodeSshCommand.NetKeep, user, _ => Task.CompletedTask, ct,
            auditDetails: F(Messages.Sante_Fix_Mtu_AuditKeep, ifaces, mtu, node), auditAction: AuditActions.NodeMtu);
        if (!keep.Success)
            throw ApiException.InvalidState(F(Messages.Sante_Fix_Mtu_Failed, node, keep.Error));
    }
}
