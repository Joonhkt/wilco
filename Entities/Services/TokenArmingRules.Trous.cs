using Entities.Constants;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     Arming actions of the MCP tools of the additions: version upgrade of a node (no. 47, named node) and immediate
///     run of a schedule (no. 85, named schedule). Each carries the number of the same on-screen action (docs/numeros.md, no
///     new one), only holds for the tool that requested it and names its object in the request.
/// </summary>
public static partial class TokenArmingRules
{
    // ------------------------------------------------------------------ MCP tools: additions
    public const string MaintenanceMajor = "maintenance-major";
    public const string PlannerRun = "planner-run";

    private static IEnumerable<TokenArmingGesture> TrousGestures() =>
    [
        new(MaintenanceMajor, 47, Messages.TokenArming_Gesture_MaintenanceMajor, McpOnly: true, OnDatacenter: true, FreeName: true),
        new(PlannerRun, 85, Messages.TokenArming_Gesture_PlannerRun, McpOnly: true, OnDatacenter: true, FreeName: true)
    ];

    /// <summary>Both API actions are checked under "Node maintenance"; null for another action.</summary>
    private static string? TrousCapability(string gesture) => gesture is MaintenanceMajor or PlannerRun ? Capabilities.NodesMaintenance : null;
}
