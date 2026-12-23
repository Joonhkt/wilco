using Entities.Constants;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     Arming actions of the MCP tools of the "Sensitive actions: firewall" groups: each carries the code of the same on-screen
///     action (docs/numeros.md: 51, "same code as edit", no new one), only holds for the tool that requested it (never recognized by
///     the veto) and names its object and value in the request: the scope (cluster, nodes/…, groups/…, vnets/…), the rule, the list, the alias.
/// </summary>
public static partial class TokenArmingRules
{
    // ------------------------------------------------------------------ outils MCP : pare-feu
    public const string FirewallOptions = "fw-options";
    public const string FirewallRuleAdd = "fw-rule-add";
    public const string FirewallRuleEdit = "fw-rule-edit";
    public const string FirewallRuleDelete = "fw-rule-delete";
    public const string FirewallAccessRules = "fw-access-rules";
    public const string FirewallObjectAdd = "fw-object-add";
    public const string FirewallObjectEdit = "fw-object-edit";
    public const string FirewallObjectDelete = "fw-object-delete";

    private static IEnumerable<TokenArmingGesture> SParefeuGestures() =>
    [
        new(FirewallOptions, 51, Messages.TokenArming_Gesture_FirewallOptions, McpOnly: true, OnDatacenter: true, FreeName: true),
        new(FirewallRuleAdd, 51, Messages.TokenArming_Gesture_FirewallRuleAdd, McpOnly: true, OnDatacenter: true, FreeName: true),
        new(FirewallRuleEdit, 51, Messages.TokenArming_Gesture_FirewallRuleEdit, McpOnly: true, OnDatacenter: true, FreeName: true),
        new(FirewallRuleDelete, 51, Messages.TokenArming_Gesture_FirewallRuleDelete, McpOnly: true, OnDatacenter: true, FreeName: true),
        new(FirewallAccessRules, 51, Messages.TokenArming_Gesture_FirewallAccessRules, McpOnly: true, OnDatacenter: true, FreeName: true),
        new(FirewallObjectAdd, 51, Messages.TokenArming_Gesture_FirewallObjectAdd, McpOnly: true, OnDatacenter: true, FreeName: true),
        new(FirewallObjectEdit, 51, Messages.TokenArming_Gesture_FirewallObjectEdit, McpOnly: true, OnDatacenter: true, FreeName: true),
        new(FirewallObjectDelete, 51, Messages.TokenArming_Gesture_FirewallObjectDelete, McpOnly: true, OnDatacenter: true, FreeName: true)
    ];

    /// <summary>
    ///     Capability (Permissions page) of the API action that each action of these groups takes up: "Node maintenance" on the whole
    ///     datacenter, like each action of the datacenter firewall; null for an unknown action.
    /// </summary>
    private static string? SParefeuCapability(string gesture) => _SParefeuIds.Contains(gesture) ? Capabilities.NodesMaintenance : null;

    private static readonly HashSet<string> _SParefeuIds = new(StringComparer.Ordinal)
    {
        FirewallOptions, FirewallRuleAdd, FirewallRuleEdit, FirewallRuleDelete, FirewallAccessRules, FirewallObjectAdd, FirewallObjectEdit, FirewallObjectDelete
    };
}
