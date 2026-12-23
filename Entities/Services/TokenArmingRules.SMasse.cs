using Entities.Constants;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     Arming actions of the MCP tools of the "Sensitive: bulk actions, Tools, job steps" groups, each under the
///     code of the same on-screen action (docs/numeros.md, no new one) and valid for the tool that requested it only. Bulk CPU, RAM
///     taken back, tool applied: each VM of the batch named in the request; updates read again: the node; step of a job: the named job;
///     schedule created or changed (arming requested by the screen): its name.
/// </summary>
public static partial class TokenArmingRules
{
    // ------------------------------------------------------------------ MCP tools: bulk VMs
    public const string CpuBulk = "cpu-bulk";
    public const string RamReclaim = "ram-reclaim";
    public const string ToolApply = "tool-apply";
    public const string UpdatesRefresh = "updates-refresh";

    // ------------------------------------------------------------------ MCP tools: jobs and actions
    public const string JobManual = "job-manual";
    public const string JobPass = "job-pass";
    public const string JobContinue = "job-continue";
    public const string JobRetryPhase = "job-retry-phase";
    public const string JobRetryStep = "job-retry-step";
    public const string PlannerCreate = "planner-create";
    public const string PlannerUpdate = "planner-update";

    private static IEnumerable<TokenArmingGesture> SMasseGestures() =>
    [
        new(CpuBulk, 85, Messages.TokenArming_Gesture_CpuBulk, McpOnly: true),
        new(RamReclaim, 86, Messages.TokenArming_Gesture_RamReclaim, McpOnly: true),
        new(ToolApply, 97, Messages.TokenArming_Gesture_ToolApply, McpOnly: true, Named: true, FreeName: true),
        new(UpdatesRefresh, 82, Messages.TokenArming_Gesture_UpdatesRefresh, McpOnly: true, OnDatacenter: true, FreeName: true),
        new(JobManual, 97, Messages.TokenArming_Gesture_JobManual, McpOnly: true, OnDatacenter: true, FreeName: true),
        new(JobPass, 97, Messages.TokenArming_Gesture_JobPass, McpOnly: true, OnDatacenter: true, FreeName: true),
        new(JobContinue, 97, Messages.TokenArming_Gesture_JobContinue, McpOnly: true, OnDatacenter: true, FreeName: true),
        new(JobRetryPhase, 97, Messages.TokenArming_Gesture_JobRetryPhase, McpOnly: true, OnDatacenter: true, FreeName: true),
        new(JobRetryStep, 97, Messages.TokenArming_Gesture_JobRetryStep, McpOnly: true, OnDatacenter: true, FreeName: true),
        new(PlannerCreate, 81, Messages.TokenArming_Gesture_PlannerCreate, McpOnly: true, OnDatacenter: true, FreeName: true),
        new(PlannerUpdate, 82, Messages.TokenArming_Gesture_PlannerUpdate, McpOnly: true, OnDatacenter: true, FreeName: true)
    ];

    /// <summary>Capability (Permissions page) of the API action that each action of these groups takes up; null for an unknown action.</summary>
    private static string? SMasseCapability(string gesture) => gesture switch
    {
        CpuBulk or RamReclaim or ToolApply => Capabilities.Tools,
        UpdatesRefresh => Capabilities.NodesUpdate,
        JobManual or JobPass or PlannerCreate or PlannerUpdate => Capabilities.NodesMaintenance,
        JobContinue or JobRetryPhase => Capabilities.Datacenters,
        JobRetryStep => Capabilities.TasksStop,
        _ => null
    };
}
