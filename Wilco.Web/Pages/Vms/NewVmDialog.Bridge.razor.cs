using System.Globalization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Validation;
using static Entities.Localization.Text;

namespace Wilco.Pages.Vms;

/// <summary>
///     Network of "New VM" on a bridge of the chosen node (vmbr0), alone on a datacenter without SDN: optional VLAN, DHCP or a typed address,
///     next free number of the cluster.
/// </summary>
public sealed partial class NewVmDialog
{
    /// <summary>Chosen bridge, never together with a VNet.</summary>
    private NewVmBridgeDto? _Bridge;

    private string? _Vlan;
    private bool _BridgeDhcp = true;
    private string _Address = "";
    private string _Gateway = "";

    private void ResetBridge() => (_Bridge, _Vlan, _BridgeDhcp, _Address, _Gateway) = (null, null, true, "", "");

    /// <summary>Is there something to put in the "Network" list, usable or not?</summary>
    private bool HasNetworks => _Options is { } o && o.Vnets.Count + o.UnusableVnets.Count + o.Bridges.Count > 0;

    private IEnumerable<NewVmBridgeDto> NodeBridges => (_Options?.Bridges ?? []).Where(b => b.Node == _Node).DistinctBy(b => b.Name);

    /// <summary>
    ///     Node chosen: the list takes its bridges. A bridge it does not have gives way to its first one, said under the list; without a usable
    ///     VNet its first one is proposed.
    /// </summary>
    private void FollowNode(NewVmOptionsDto options)
    {
        _VnetOptions =
        [
            .. options.Vnets.Select(v => new SelectOption<string>(v.Name, NewVmLabelRules.VnetLabel(v))
            {
                Disabled = v.SuggestedOctet is null, Hint = v.SuggestedOctet is null ? T("plein") : null
            }),
            .. options.UnusableVnets.Select(v => new SelectOption<string>(v.Name, NewVmLabelRules.VnetLabel(v.Name, v.Alias, v.Tag, null)) { Disabled = true, Hint = v.Reason }),
            .. NodeBridges.Select(b => new SelectOption<string>(b.Name, b.Name)
            {
                Hint = string.Join(" · ", new[] { T("pont de {0}", NodeShown ?? ""), b.VlanAware ? T("VLAN aware") : null, b.Comment }.OfType<string>())
            })
        ];
        if (_Vnet is not null || (_Bridge is null && options.Vnets.Any(v => v.SuggestedOctet is not null)))
            return;
        var wanted = _Bridge?.Name;
        _Bridge = NodeBridges.FirstOrDefault(b => b.Name == wanted) ?? NodeBridges.FirstOrDefault();
        if (wanted is not null && _Bridge?.Name != wanted)
            _VnetOrigin = T("{0} absent de {1}", wanted, NodeShown ?? "");
    }

    /// <summary>Does wilco write the address? For a container, or the first configuration of one ready template; otherwise the system asks for it.</summary>
    private bool TakesAddress => _Kind == CreateKind.Lxc || (ReadyTemplate && !Series);

    private bool FixedAddress => TakesAddress && (ScriptMode || !_BridgeDhcp);

    /// <summary>VLAN as typed, null when it is empty; 0, which the validator refuses, while it is not a whole number.</summary>
    private int? BridgeVlan => _Bridge is null || ScriptMode || string.IsNullOrWhiteSpace(_Vlan) ? null
        : int.TryParse(_Vlan, NumberStyles.None, CultureInfo.InvariantCulture, out var vlan) ? vlan : 0;

    private string? BridgeIp => _Bridge is not null && FixedAddress ? _Address.Trim() : null;

    private string? BridgeGateway => _Bridge is not null && FixedAddress ? TextRules.NullIfBlank(_Gateway) : null;

    /// <summary>Why there is no address to type on the bridge; null: there is one.</summary>
    private string? NoAddressReason =>
        TakesAddress ? null : ReadyTemplate ? Messages.NewVm_Bridge_SeriesDhcp : Messages.NewVm_Bridge_AddressInSystem;

    /// <summary>VLAN, address or gateway to fix on the bridge (the API checks again); null with a VNet.</summary>
    private string? BridgeRefusal =>
        _Bridge is not { } bridge ? null
        : FixedAddress && string.IsNullOrWhiteSpace(_Address) ? string.Format(CultureInfo.CurrentCulture, Messages.NewVm_Block_Ip, Messages.Clone_Ip_Missing)
        : (ScriptMode ? HelperScriptRules.BridgeRefusal(BridgeIp, BridgeGateway) : null) ?? ProxmoxValidator.NewLxcBridge(bridge.Name, BridgeVlan, BridgeIp, BridgeGateway);
}
