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

/// <summary>
///     Network step: the network of the model host (first online member) copied to the new host (<see cref="NodeNetworkPlanRules" />),
///     applied by "net-apply" with automatic revert (timer set on the host: it reverts by itself if the key can no longer reach it), kept
///     by "net-keep", cancelled by "net-revert"; throughput measured by iperf3.
/// </summary>
internal sealed partial class NodeOnboardingService
{
    public async Task<NodeNetworkPlanDto> NetworkPlanAsync(string datacenterId, NodeNetworkRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        Validate(request.Name, request.Address, request.Link1);
        await EnsureNewHostAsync(datacenterId, request.Name, request.Address, request.Link1, ct);
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var (dto, _) = await PlanAsync(datacenter, request, user, ct);
        return dto;
    }

    public async Task<NodeNetworkApplyDto> ApplyNetworkAsync(string datacenterId, NodeNetworkRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        Validate(request.Name, request.Address, request.Link1);
        await EnsureNewHostAsync(datacenterId, request.Name, request.Address, request.Link1, ct);
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var (dto, plan) = await PlanAsync(datacenter, request, user, ct);
        if (dto.Blocked is { } blocked)
            throw ApiException.InvalidState(blocked);
        if (plan is null || NodeSshRules.NetPlanInput(plan.Lines) is not { } input)
            throw ApiException.InvalidState(Messages.Onboard_NetNothing);
        var seconds = (int)settings.GetInteger(NouvelHoteSettings.NetworkRevertSeconds);
        var run = await ssh.RunAsync(datacenter, request.Name, NodeSshCommand.NetApply, user, _ => Task.CompletedTask, ct, NodeSshRules.NetApplyArgument(seconds),
            request.Address, input, F(Messages.Onboard_Audit_Network, request.Name, string.Join(Words.Semicolon, plan.Changes), seconds));
        // Counted after sending: the host timer has been running since it received the script, never earlier than the screen.
        var revertAt = time.GetUtcNow().AddSeconds(seconds);
        var reachable = (await ssh.RunAsync(datacenter, request.Name, NodeSshCommand.Check, user, _ => Task.CompletedTask, ct, address: request.Address)).Success;
        if (!run.Success)
        {
            // Connection lost (the network changed under the key): the revert timer is set before applying, the host comes back by itself.
            if (!reachable)
                return new NodeNetworkApplyDto { RevertAt = revertAt, Seconds = seconds, Reachable = false, Message = run.Error };
            throw ApiException.InvalidState(run.Tail is { Length: > 0 } tail ? $"{run.Error} {tail}" : run.Error ?? Messages.Onboard_NetNothing);
        }

        logger.LogInformation("Nouvel hôte {Node} de {Datacenter} : réseau appliqué par {User}, retour dans {Seconds} s sauf « Garder »", request.Name,
            datacenter.Name, user.Email, seconds);
        return new NodeNetworkApplyDto { RevertAt = revertAt, Seconds = seconds, Reachable = reachable };
    }

    public async Task KeepNetworkAsync(string datacenterId, NodeJoinRequest request, AppUser user, CancellationToken ct) =>
        await NetworkCommandAsync(datacenterId, request, NodeSshCommand.NetKeep, Messages.Onboard_Audit_NetworkKeep, user, ct);

    public async Task RevertNetworkAsync(string datacenterId, NodeJoinRequest request, AppUser user, CancellationToken ct) =>
        await NetworkCommandAsync(datacenterId, request, NodeSshCommand.NetRevert, Messages.Onboard_Audit_NetworkRevert, user, ct);

    private async Task NetworkCommandAsync(string datacenterId, NodeJoinRequest request, NodeSshCommand command, string audited, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        Validate(request.Name, request.Address);
        await EnsureNewHostAsync(datacenterId, request.Name, request.Address, request.Link1, ct);
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var run = await ssh.RunAsync(datacenter, request.Name, command, user, _ => Task.CompletedTask, ct, address: request.Address,
            auditDetails: F(audited, request.Name));
        if (command == NodeSshCommand.NetRevert && run.ExitCode == NodeSshRules.NetNotInServiceExit)
            throw ApiException.InvalidState(F(Messages.NodeNet_NotInService, request.Name));
        if (!run.Success)
            throw ApiException.InvalidState(run.Tail is { Length: > 0 } tail ? $"{run.Error} {tail}" : run.Error ?? "");
    }

    public async Task<NodeIperfDto> IperfAsync(string datacenterId, NodeNetworkRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        Validate(request.Name, request.Address);
        await EnsureNewHostAsync(datacenterId, request.Name, request.Address, request.Link1, ct);
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var (dto, _) = await PlanAsync(datacenter, request, user, ct);
        if (dto.Member is not { } member || dto.IperfTarget is not { } target)
            throw ApiException.InvalidState(Messages.Onboard_NoMember);
        var server = await ssh.RunAsync(datacenter, member, NodeSshCommand.IperfServer, user, _ => Task.CompletedTask, ct,
            auditDetails: F(Messages.Onboard_Audit_Iperf, member, request.Name));
        if (!server.Success)
            throw ApiException.InvalidState(server.Error ?? "");
        var run = await ssh.RunAsync(datacenter, request.Name, NodeSshCommand.Iperf, user, _ => Task.CompletedTask, ct, target, request.Address,
            auditDetails: F(Messages.Onboard_Audit_Iperf, request.Name, member));
        if (!run.Success || NodeSshRules.AnswerValues(run.Output, "gbits") is not [var text, ..]
                         || !double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var gbits))
            throw ApiException.InvalidState(run.Error ?? F(Messages.Onboard_IperfFailed, member));
        return new NodeIperfDto { Member = member, Gbits = gbits };
    }

    /// <summary>Plan of the new host: network of the model host (API), its own (SSH key), Corosync addresses to name the VLANs.</summary>
    private async Task<(NodeNetworkPlanDto Dto, NetworkPlan? Plan)> PlanAsync(DatacenterRecord datacenter, NodeNetworkRequest request, AppUser user, CancellationToken ct)
    {
        inventory.Invalidate(datacenter.Id);
        var nodes = await inventory.GetNodesAsync(datacenter, ct);
        var member = nodes.Where(n => n.Online && n.Name != request.Name).Select(n => n.Name).Order(StringComparer.Ordinal).FirstOrDefault();
        var seconds = (int)settings.GetInteger(NouvelHoteSettings.NetworkRevertSeconds);
        if (member is null)
            return (new NodeNetworkPlanDto { Blocked = Messages.Onboard_NoMember, RevertSeconds = seconds }, null);
        var reader = clients.CreateReader(datacenter);
        IReadOnlyList<PlanIface> model;
        try
        {
            model = NodeNetworkPlanRules.Read(await reader.GetAsync<JsonElement>($"nodes/{Uri.EscapeDataString(member)}/network", ct: ct));
        }
        catch (ApiException ex)
        {
            return (new NodeNetworkPlanDto { Member = member, Blocked = F(Messages.Onboard_NetMemberUnread, member, ex.Message), RevertSeconds = seconds }, null);
        }

        var (facts, _, error) = await HostFactsAsync(datacenter, request.Name, request.Address, [], [], user, ct);
        if (facts?.Network is not { } network)
            return (new NodeNetworkPlanDto { Member = member, Blocked = error ?? F(Messages.Onboard_FactsUnreadable, request.Name), RevertSeconds = seconds }, null);
        var corosync = (await CorosyncTargetsAsync(reader, request.Name, true, ct)).Select(t => t.Address).ToHashSet(StringComparer.Ordinal);
        var plan = NodeNetworkPlanRules.Plan(model, NodeNetworkPlanRules.Read(network), request.Address, request.Name, request.Mode, request.Vlans, request.Jumbo, corosync);
        // Throughput measured to the model on its jumbo frames network if it has one (Ceph, migrations), otherwise on its address.
        var jumboBridge = model.Where(i => i.Type is "bridge" or "vlan" && i.Mtu > HostRules.DefaultMtu && i.Cidr is not null).Select(i => i.Cidr!.Split('/')[0])
            .FirstOrDefault(NodeSshRules.IsRouteTarget);
        var memberIp = nodes.FirstOrDefault(n => n.Name == member)?.Ip;
        return (new NodeNetworkPlanDto
        {
            Member = member, Bond = plan.Bond, Slaves = plan.Slaves, Mode = plan.Mode, Vlans = plan.Vlans, JumboMtu = plan.JumboMtu, Jumbo = plan.Jumbo,
            Changes = plan.Changes, Blocked = plan.Blocked, RevertSeconds = seconds,
            IperfTarget = jumboBridge ?? (NodeSshRules.IsRouteTarget(memberIp) ? memberIp : null)
        }, plan);
    }
}
