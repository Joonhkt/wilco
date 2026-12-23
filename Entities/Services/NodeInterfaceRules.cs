using Entities.Resources;

namespace Entities.Services;

/// <summary>Labels of the Network tab of a node (pure core, tested): the raw Proxmox words in plain words.</summary>
public static class NodeInterfaceRules
{
    /// <summary>
    ///     Method of an interface read in Proxmox (static, dhcp, manual, auto) in plain words; an unknown value (loopback, ovs…)
    ///     is returned as is, an empty value gives an empty string.
    /// </summary>
    public static string Method(string? method) => method?.Trim().ToLowerInvariant() switch
    {
        null or "" => "",
        "static" => Messages.NodeInterface_Method_Static,
        "dhcp" => Messages.NodeInterface_Method_Dhcp,
        "manual" => Messages.NodeInterface_Method_Manual,
        "auto" => Messages.NodeInterface_Method_Auto,
        _ => method.Trim()
    };

    /// <summary>Type of an interface (bridge, vnet, eth, OVS…) in plain words; "vnet" becomes "SDN network", an unknown value is returned as is.</summary>
    public static string Type(string? type) => type switch
    {
        "bridge" => Messages.NodeInterface_Type_Bridge,
        "vnet" => Messages.NodeInterface_Type_Vnet,
        "eth" => Messages.NodeInterface_Type_Eth,
        "OVSBridge" => Messages.NodeInterface_Type_OvsBridge,
        "OVSBond" => Messages.NodeInterface_Type_OvsBond,
        "OVSPort" => Messages.NodeInterface_Type_OvsPort,
        "OVSIntPort" => Messages.NodeInterface_Type_OvsIntPort,
        "vlan" => "VLAN",
        "bond" or "alias" => type,
        _ => type ?? ""
    };

    /// <summary>
    ///     Boot of an interface: "manual" when it is not brought up at boot (no "auto"), empty for a NIC
    ///     (always brought up by the system), for an SDN network (no autostart field) and for an interface that is up. Written apart from the state,
    ///     not stuck to "active".
    /// </summary>
    public static string Boot(bool autostart, string? type) => autostart || type is "eth" or "vnet" ? "" : Messages.NodeInterface_Boot_Manual;
}
