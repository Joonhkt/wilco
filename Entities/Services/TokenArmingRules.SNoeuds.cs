using Entities.Constants;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     Arming actions of the MCP tools of the "Sensitive: nodes" and "Sensitive: VM secrets" groups: each carries the
///     code of the same on-screen action (docs/numeros.md, no new one) and only holds for the tool that requested it (never recognized by the veto).
///     Nodes: the object named in the request (mapping, new node, node and setting, node and governor, job, PBS); VM: the VM.
/// </summary>
public static partial class TokenArmingRules
{
    // ------------------------------------------------------------------ MCP tools: nodes
    public const string MappingCreate = "mapping-create";
    public const string NodeJoinAdd = "node-join";
    public const string NodeJoinResume = "node-join-resume";
    public const string NodePrepareFix = "node-prepare-fix";
    public const string NodeRemoval = "node-removal";
    public const string NodeSettingFix = "node-setting-fix";
    public const string NodeScriptUpdate = "node-ssh-script";
    public const string PbsSshScripts = "pbs-ssh-scripts";
    public const string NodeGovernorSet = "node-governor";
    public const string NodeNag = "node-nag";
    public const string PbsNag = "pbs-nag";

    // ------------------------------------------------------------------ MCP tools: VM secrets
    public const string GuestCloudInit = "guest-cloud-init";
    public const string GuestCloudInitRegen = "guest-cloud-init-regen";
    public const string GuestDockerKey = "guest-docker-key";
    public const string GuestErrors = "guest-errors";
    public const string GuestAiCommand = "guest-ai-command";

    private static IEnumerable<TokenArmingGesture> SNoeudsGestures() =>
    [
        SNoeud(MappingCreate, 61, Messages.TokenArming_Gesture_MappingCreate),
        SNoeud(NodeJoinAdd, 71, Messages.TokenArming_Gesture_NodeJoinAdd),
        SNoeud(NodeJoinResume, 71, Messages.TokenArming_Gesture_NodeJoinResume),
        SNoeud(NodePrepareFix, 52, Messages.TokenArming_Gesture_NodePrepareFix),
        SNoeud(NodeRemoval, 73, Messages.TokenArming_Gesture_NodeRemoval),
        SNoeud(NodeSettingFix, 52, Messages.TokenArming_Gesture_NodeSettingFix),
        SNoeud(NodeScriptUpdate, 83, Messages.TokenArming_Gesture_NodeScriptUpdate),
        SNoeud(PbsSshScripts, 83, Messages.TokenArming_Gesture_PbsSshScripts),
        SNoeud(NodeGovernorSet, 84, Messages.TokenArming_Gesture_NodeGovernorSet),
        SNoeud(NodeNag, 85, Messages.TokenArming_Gesture_NodeNag),
        SNoeud(PbsNag, 85, Messages.TokenArming_Gesture_PbsNag),
        new(GuestCloudInit, 54, Messages.TokenArming_Gesture_GuestCloudInit, McpOnly: true),
        new(GuestCloudInitRegen, 54, Messages.TokenArming_Gesture_GuestCloudInitRegen, McpOnly: true),
        new(GuestDockerKey, 54, Messages.TokenArming_Gesture_GuestDockerKey, McpOnly: true),
        new(GuestErrors, 92, Messages.TokenArming_Gesture_GuestErrors, McpOnly: true),
        new(GuestAiCommand, 90, Messages.TokenArming_Gesture_GuestAiCommand, McpOnly: true)
    ];

    /// <summary>
    ///     Action on a node, a PBS or an object of the datacenter: the request names the object (and the wanted value), free name
    ///     without comma.
    /// </summary>
    private static TokenArmingGesture SNoeud(string id, int function, string label) => new(id, function, label, McpOnly: true, OnDatacenter: true, FreeName: true);

    /// <summary>Capability (Permissions page) of the API action that each action of these groups takes up; null for an unknown action.</summary>
    private static string? SNoeudsCapability(string gesture) => gesture switch
    {
        MappingCreate or NodeJoinAdd or NodeJoinResume or NodePrepareFix or NodeRemoval or NodeSettingFix or NodeGovernorSet or NodeNag => Capabilities.NodesMaintenance,
        NodeScriptUpdate => Capabilities.IntegrationsManage,
        PbsSshScripts or PbsNag => Capabilities.PbsOperate,
        // Docker key through the agent: action of the connection of a Docker host, fixed command, never the free-form command.
        GuestCloudInit or GuestCloudInitRegen or GuestDockerKey => Capabilities.VmConfig,
        GuestErrors or GuestAiCommand => Capabilities.VmCommand,
        _ => null
    };
}
