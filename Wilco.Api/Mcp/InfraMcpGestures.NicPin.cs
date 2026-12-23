using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using Wilco.Api.Controllers;

namespace Wilco.Api.Mcp;

/// <summary>
///     Pinning of the network card names of a node through the MCP server: same service as "Pin and restart" of Health;
///     its own arming action (2359), whose request names the node and the cards ("pve1 : enp1s0 → nic0"), rechecked at the time of acting.
/// </summary>
internal sealed partial class InfraMcpGestures
{
    [McpServerTool(Name = "pin_network_cards", Title = "Pin the network card names of a node", Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Pin the physical NIC names of a node (enp1s0 becomes nic0), like Pin and restart (Health): node drained, rebooted and brought back. Cards of the current proposal. A job." + Arming)]
    [McpMirror(typeof(NetworkAlignmentController), nameof(NetworkAlignmentController.PinAsync))]
    public Task<string> PinNetworkCardsAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description("Node name.")] [Required] [MaxLength(64)] string node, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            var dc = await gate.DatacenterAsync(datacenter, ct, Tool());
            await gate.CheckAsync(Mirror(), new McpTarget(dc.Id), Tool(), true, ct);
            var target = node.Trim();
            var wanted = await PinNameAsync(dc.Id, target, ct);
            var record = await inventory.GetDatacenterAsync(dc.Id, ct);
            return await gate.RunArmedAsync([new McpGesture(record, TokenArmingRules.NicPin, null, wanted)], async () =>
            {
                // Proposal re-read under the approval: cards other than those approved are never pinned.
                if (await PinNameAsync(dc.Id, target, ct) != wanted)
                    throw new McpException(Messages.Error_Mcp_NicPinChanged);
                return InfraMcpRules.Job(string.Format(C, Messages.Mcp_What_NicPin, wanted),
                    await alignment.PinAsync(dc.Id, new NicPinRequest { Nodes = [target] }, gate.User, ct));
            }, ct);
        });

    /// <summary>Pinning proposed for this node (cards not excluded), as a request name; no card: refusal.</summary>
    private async Task<string> PinNameAsync(string datacenterId, string node, CancellationToken ct)
    {
        var cards = (await alignment.GetAsync(datacenterId, ct)).Cards.Where(c => c.Node == node && c.Excluded is null).ToList();
        return cards.Count > 0 && TokenArmingRules.NicPinName(node, cards.Select(c => (c.From, c.To))) is var name && TokenArmingRules.IsNicPinName(name)
            ? name
            : throw new McpException(string.Format(C, Messages.Error_Mcp_NicPinNone, node));
    }
}
