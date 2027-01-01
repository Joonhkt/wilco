using System.Text.Json;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>
///     Firewall of the VM that carries the application: refuses a change after which nobody could open it any more, on the VM itself (options,
///     rules, profiles) or around it (firewall of the datacenter turned on, security group its rules use). There is no automatic rollback on
///     a VM, and the application is what would repair it. Its ports: the one of its public address and the published ones.
/// </summary>
internal sealed class OwnVmFirewall(
    IInventoryService inventory,
    IProxmoxClientFactory clients,
    INetworkService network,
    IWilcoAddress wilcoAddress,
    PublicAddress.IPublicAddress publicAddress,
    ILogger<OwnVmFirewall> logger)
{
    private int[] Ports =>
        [.. new[] { Uri.TryCreate(publicAddress.Url, UriKind.Absolute, out var url) ? url.Port : 443, 8443, 8080 }.Distinct()];

    /// <summary>Change of the firewall of a VM; the VM of the application is only looked up when the change closes its ports.</summary>
    public async Task CheckGuestAsync(GuestContext context, Func<FirewallState, FirewallState> change, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(change);
        var reader = clients.CreateReader(context.Datacenter);
        var before = await ReadAsync(reader, context.Path, ct);
        var after = change(before);
        var cited = Cited(before.Rules.Concat(after.Rules));
        if (cited.Count == 0 && !ClusterFirewallRules.ClosesOwnPorts(before, after, Ports))
            return;
        if (!(await WilcoGuests.ReadAsync(network, wilcoAddress, context.Datacenter, true, logger, ct)).Contains(context.Guest.VmId))
            return;
        // Rules of the security groups, before and after: a group may be what opens the port.
        var groups = new Dictionary<string, IReadOnlyList<FirewallRuleDto>>(StringComparer.Ordinal);
        foreach (var name in cited)
            groups[name] = ClusterFirewallParsers.Rules(await TolerantReads.OptionalAsync(reader, $"cluster/firewall/groups/{Uri.EscapeDataString(name)}", ct));
        Refuse(context.Guest.Name, before with { Groups = groups }, after with { Groups = groups });
    }

    /// <summary>Change of the datacenter firewall: turned on, it turns on the one of the VM; a security group changes the rules that use it.</summary>
    public async Task CheckClusterAsync(DatacenterRecord datacenter, FirewallState before, FirewallState after, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        if (!after.Enabled || (before.Enabled && ReferenceEquals(before.Groups, after.Groups)))
            return;
        var own = await WilcoGuests.ReadAsync(network, wilcoAddress, datacenter, true, logger, ct);
        if (own.Count == 0)
            return;
        var reader = clients.CreateReader(datacenter);
        foreach (var guest in (await inventory.GetGuestsAsync(datacenter, ct)).Where(g => own.Contains(g.VmId)))
        {
            var state = await ReadAsync(reader, $"nodes/{Uri.EscapeDataString(guest.Node)}/{(guest.Type == GuestType.Lxc ? "lxc" : "qemu")}/{guest.VmId}", ct);
            Refuse(guest.Name, state with { Enabled = state.Enabled && before.Enabled, Groups = before.Groups }, state with { Groups = after.Groups });
        }
    }

    private void Refuse(string guest, FirewallState before, FirewallState after)
    {
        if (ClusterFirewallRules.ClosesOwnPorts(before, after, Ports))
            throw ApiException.InvalidState(F(Messages.GuestFirewall_OwnVm, guest, string.Join(", ", Ports)));
    }

    private static List<string> Cited(IEnumerable<FirewallRuleDto> rules) =>
        [.. rules.Where(r => r.Type == "group").Select(r => r.Action).Distinct(StringComparer.Ordinal)];

    private static async Task<FirewallState> ReadAsync(ProxmoxClient reader, string path, CancellationToken ct)
    {
        var optionsTask = reader.GetAsync<JsonElement>($"{path}/firewall/options", ct: ct);
        var rules = ClusterFirewallParsers.Rules(await reader.GetAsync<JsonElement>($"{path}/firewall/rules", ct: ct));
        var (enabled, policyIn, _) = ClusterFirewallParsers.Options(await optionsTask);
        return new FirewallState(enabled, policyIn, rules, [], [], new Dictionary<string, IReadOnlyList<FirewallRuleDto>>());
    }
}
