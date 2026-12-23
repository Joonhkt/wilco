using Entities.Constants;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     Arming actions of the MCP tools of the "Sensitive actions: network" groups: each carries the code of the same on-screen
///     action (docs/numeros.md, no new one: corosync 58 and 59, aligned names 57, network of a node 62 and 63, SDN 51), only holds for
///     the tool that requested it (never recognized by the veto) and names its object and value in the request: the link and its addresses, the node
///     and its interface, the zone, the VNet, the subnet, the address, or the applied changes.
/// </summary>
public static partial class TokenArmingRules
{
    // ------------------------------------------------------------------ MCP tools: network (1)
    public const string CorosyncLinkEdit = "corosync-link-edit";
    public const string CorosyncLinkRemove = "corosync-link-remove";
    public const string NetworkAlign = "network-align";
    public const string NodeNetSave = "node-net-save";
    public const string NodeNetDelete = "node-net-delete";
    public const string NodeNetCancel = "node-net-cancel";
    public const string NodeNetApply = "node-net-apply";
    public const string NodeNetKeep = "node-net-keep";
    public const string NodeNetRevert = "node-net-revert";

    // ------------------------------------------------------------------ MCP tools: network (2)
    public const string SdnZoneCreate = "sdn-zone-create";
    public const string SdnZoneEdit = "sdn-zone-edit";
    public const string SdnZoneDelete = "sdn-zone-delete";
    public const string SdnVnetCreate = "sdn-vnet-create";
    public const string SdnVnetEdit = "sdn-vnet-edit";
    public const string SdnVnetDelete = "sdn-vnet-delete";
    public const string SdnSubnetCreate = "sdn-subnet-create";
    public const string SdnSubnetEdit = "sdn-subnet-edit";
    public const string SdnIpReserve = "sdn-ip-reserve";
    public const string SdnIpRelease = "sdn-ip-release";
    public const string SdnApply = "sdn-apply";
    public const string SdnRollback = "sdn-rollback";
    public const string SdnNewVnet = "sdn-new-vnet";

    private static IEnumerable<TokenArmingGesture> SReseauGestures() =>
    [
        new(CorosyncLinkEdit, 58, Messages.TokenArming_Gesture_CorosyncLinkEdit, McpOnly: true, OnDatacenter: true, FreeName: true),
        new(CorosyncLinkRemove, 59, Messages.TokenArming_Gesture_CorosyncLinkRemove, McpOnly: true, OnDatacenter: true, FreeName: true),
        new(NetworkAlign, 57, Messages.TokenArming_Gesture_NetworkAlign, McpOnly: true, OnDatacenter: true, FreeName: true),
        new(NodeNetSave, 62, Messages.TokenArming_Gesture_NodeNetSave, McpOnly: true, OnDatacenter: true, FreeName: true),
        new(NodeNetDelete, 62, Messages.TokenArming_Gesture_NodeNetDelete, McpOnly: true, OnDatacenter: true, FreeName: true),
        new(NodeNetCancel, 63, Messages.TokenArming_Gesture_NodeNetCancel, McpOnly: true, OnDatacenter: true, FreeName: true),
        new(NodeNetApply, 63, Messages.TokenArming_Gesture_NodeNetApply, McpOnly: true, OnDatacenter: true, FreeName: true),
        new(NodeNetKeep, 63, Messages.TokenArming_Gesture_NodeNetKeep, McpOnly: true, OnDatacenter: true, FreeName: true),
        new(NodeNetRevert, 63, Messages.TokenArming_Gesture_NodeNetRevert, McpOnly: true, OnDatacenter: true, FreeName: true),
        new(SdnZoneCreate, 51, Messages.TokenArming_Gesture_SdnZoneCreate, McpOnly: true, OnDatacenter: true, FreeName: true),
        new(SdnZoneEdit, 51, Messages.TokenArming_Gesture_SdnZoneEdit, McpOnly: true, OnDatacenter: true, FreeName: true),
        new(SdnZoneDelete, 51, Messages.TokenArming_Gesture_SdnZoneDelete, McpOnly: true, OnDatacenter: true, FreeName: true),
        new(SdnVnetCreate, 51, Messages.TokenArming_Gesture_SdnVnetCreate, McpOnly: true, OnDatacenter: true, FreeName: true),
        new(SdnVnetEdit, 51, Messages.TokenArming_Gesture_SdnVnetEdit, McpOnly: true, OnDatacenter: true, FreeName: true),
        new(SdnVnetDelete, 51, Messages.TokenArming_Gesture_SdnVnetDelete, McpOnly: true, OnDatacenter: true, FreeName: true),
        new(SdnSubnetCreate, 51, Messages.TokenArming_Gesture_SdnSubnetCreate, McpOnly: true, OnDatacenter: true, FreeName: true),
        new(SdnSubnetEdit, 51, Messages.TokenArming_Gesture_SdnSubnetEdit, McpOnly: true, OnDatacenter: true, FreeName: true),
        new(SdnIpReserve, 51, Messages.TokenArming_Gesture_SdnIpReserve, McpOnly: true, OnDatacenter: true, FreeName: true),
        new(SdnIpRelease, 51, Messages.TokenArming_Gesture_SdnIpRelease, McpOnly: true, OnDatacenter: true, FreeName: true),
        new(SdnApply, 51, Messages.TokenArming_Gesture_SdnApply, McpOnly: true, OnDatacenter: true, FreeName: true),
        new(SdnRollback, 51, Messages.TokenArming_Gesture_SdnRollback, McpOnly: true, OnDatacenter: true, FreeName: true),
        new(SdnNewVnet, 51, Messages.TokenArming_Gesture_SdnNewVnet, McpOnly: true, OnDatacenter: true, FreeName: true)
    ];

    /// <summary>
    ///     Capability (Permissions page) of the API action that each action of these groups takes up: "Node maintenance" on the datacenter,
    ///     like each action taken up; null for an unknown action.
    /// </summary>
    private static string? SReseauCapability(string gesture) => _SReseauIds.Contains(gesture) ? Capabilities.NodesMaintenance : null;

    private static readonly HashSet<string> _SReseauIds = new(StringComparer.Ordinal)
    {
        CorosyncLinkEdit, CorosyncLinkRemove, NetworkAlign, NodeNetSave, NodeNetDelete, NodeNetCancel, NodeNetApply, NodeNetKeep, NodeNetRevert,
        SdnZoneCreate, SdnZoneEdit, SdnZoneDelete, SdnVnetCreate, SdnVnetEdit, SdnVnetDelete, SdnSubnetCreate, SdnSubnetEdit, SdnIpReserve,
        SdnIpRelease, SdnApply, SdnRollback, SdnNewVnet
    };
}
