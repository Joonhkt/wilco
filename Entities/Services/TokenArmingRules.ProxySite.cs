using Entities.Constants;
using Entities.Resources;

namespace Entities.Services;

/// <summary>Arming actions of the MCP tools for the sites of a reverse proxy: codes 4451 to 4453 (docs/numeros.md), armed on production.</summary>
public static partial class TokenArmingRules
{
    public const string ProxySiteAdd = "proxy-site-add";
    public const string ProxySiteEdit = "proxy-site-edit";
    public const string ProxySiteRemove = "proxy-site-remove";

    private static IEnumerable<TokenArmingGesture> ProxySiteGestures() =>
    [
        new(ProxySiteAdd, 51, Messages.TokenArming_Gesture_ProxySiteAdd, McpOnly: true, OnDatacenter: true, FreeName: true),
        new(ProxySiteEdit, 52, Messages.TokenArming_Gesture_ProxySiteEdit, McpOnly: true, OnDatacenter: true, FreeName: true),
        new(ProxySiteRemove, 53, Messages.TokenArming_Gesture_ProxySiteRemove, McpOnly: true, OnDatacenter: true, FreeName: true)
    ];

    /// <summary>Capability that opens these actions: that of the API action (manage permissions: Infra admin only).</summary>
    private static string? ProxySiteCapability(string gesture) =>
        gesture is ProxySiteAdd or ProxySiteEdit or ProxySiteRemove ? Capabilities.RightsManage : null;
}
