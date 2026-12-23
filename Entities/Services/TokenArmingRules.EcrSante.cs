using Entities.Constants;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     Arming actions of the MCP tools of the "Writes: storage, jobs, Health" groups: each carries the code of the same
///     on-screen action (docs/numeros.md, no new one) and only holds for the tool that requested it (never recognized by the veto). PBS server
///     (power on through the card, restart the service): named in the request; stopped task: its UPID; Health replication: the VMs.
/// </summary>
public static partial class TokenArmingRules
{
    // ------------------------------------------------------------------ MCP tools: writes, storage and jobs
    public const string PbsMutePowerOn = "pbs-mute-power-on";
    public const string PbsMuteRestart = "pbs-mute-restart";
    public const string TaskStop = "task-stop";

    // ------------------------------------------------------------------ MCP tools: writes, health
    public const string HealthReplicate = "health-replicate";

    private static IEnumerable<TokenArmingGesture> EcrSanteGestures() =>
    [
        new(PbsMutePowerOn, 11, Messages.TokenArming_Gesture_PbsMutePowerOn, McpOnly: true, OnDatacenter: true, FreeName: true),
        new(PbsMuteRestart, 54, Messages.TokenArming_Gesture_PbsMuteRestart, McpOnly: true, OnDatacenter: true, FreeName: true),
        new(TaskStop, 99, Messages.TokenArming_Gesture_TaskStop, McpOnly: true, OnDatacenter: true, FreeName: true),
        new(HealthReplicate, 82, Messages.TokenArming_Gesture_HealthReplicate, McpOnly: true)
    ];

    /// <summary>Capability (Permissions page) of the API action that each action of these groups takes up; null for an unknown action.</summary>
    private static string? EcrSanteCapability(string gesture) => gesture switch
    {
        PbsMutePowerOn or PbsMuteRestart => Capabilities.PbsOperate,
        TaskStop => Capabilities.TasksStop,
        HealthReplicate => Capabilities.NodesMaintenance,
        _ => null
    };
}
