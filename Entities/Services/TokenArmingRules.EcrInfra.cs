using Entities.Constants;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     Arming actions of the MCP tools of the "Writes: infrastructure, VM and CT" groups: each carries the code of the
///     same on-screen action (docs/numeros.md, no new one), only holds for the tool that requested it (never recognized by the veto), and
///     names its object in the request: node, HA rule, job, ISO, pool, replication, fingerprint (on the datacenter), or the VM.
/// </summary>
public static partial class TokenArmingRules
{
    // ------------------------------------------------------------------ MCP tools: writes, infrastructure
    public const string NodeCertificate = "node-certificate";
    public const string Fingerprint = "fingerprint";
    public const string CloudModel = "cloud-model";
    public const string CloudTemplateFix = "cloud-template-fix";
    public const string HaRule = "ha-rule";
    public const string HaRuleDelete = "ha-rule-delete";
    public const string BackupJobEdit = "backup-job-edit";
    public const string BackupJobDelete = "backup-job-delete";
    public const string BackupJobRun = "backup-job-run";
    public const string ClusterOptions = "cluster-options";
    public const string IsoDownload = "iso-download";
    public const string IsoEject = "iso-eject";
    public const string IsoRename = "iso-rename";
    public const string IsoMove = "iso-move";
    public const string IsoDelete = "iso-delete";
    public const string Pool = "pool";
    public const string PoolDelete = "pool-delete";

    // ------------------------------------------------------------------ MCP tools: writes, VM infrastructure
    public const string ProxmoxAlertsOn = "proxmox-alerts-on";
    public const string ProxmoxAlertsOff = "proxmox-alerts-off";
    public const string ReadyTemplate = "ready-template";
    public const string ReadySnippets = "ready-snippets";
    public const string ReadyTemplateUndo = "ready-template-undo";
    public const string Replication = "replication";
    public const string ReplicationDelete = "replication-delete";
    public const string DefenderOn = "defender-on";
    public const string DefenderOff = "defender-off";
    public const string HaRemains = "ha-remains";

    /// <summary>Maximum length of a free object name (ISO volume, fingerprint, job list).</summary>
    public const int MaxObjectName = 200;

    /// <summary>Free object name of a request: 1 to 200 characters, without comma (separator of the name list) or control character.</summary>
    public static bool IsObjectName(string? name) =>
        name is { Length: > 0 and <= MaxObjectName } && name.Trim().Length == name.Length && !name.Contains(',', StringComparison.Ordinal)
        && !name.Any(char.IsControl);

    /// <summary>Free object name taken from a text: commas and repeated whitespace replaced by a space, cut at the maximum length.</summary>
    public static string ObjectName(string text)
    {
        var clean = string.Join(' ', (text ?? "").Replace(',', ' ').Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return clean.Length <= MaxObjectName ? clean : clean[..MaxObjectName].TrimEnd();
    }

    private static IEnumerable<TokenArmingGesture> EcrInfraGestures() =>
    [
        new(NodeCertificate, 86, Messages.TokenArming_Gesture_NodeCertificate, McpOnly: true, OnDatacenter: true, FreeName: true),
        new(Fingerprint, 56, Messages.TokenArming_Gesture_Fingerprint, McpOnly: true, OnDatacenter: true, FreeName: true),
        new(CloudModel, 71, Messages.TokenArming_Gesture_CloudModel, McpOnly: true, OnDatacenter: true, FreeName: true),
        new(CloudTemplateFix, 54, Messages.TokenArming_Gesture_CloudTemplateFix, McpOnly: true),
        new(HaRule, 26, Messages.TokenArming_Gesture_HaRule, McpOnly: true, OnDatacenter: true, FreeName: true),
        new(HaRuleDelete, 26, Messages.TokenArming_Gesture_HaRuleDelete, McpOnly: true, OnDatacenter: true, FreeName: true),
        new(BackupJobEdit, 33, Messages.TokenArming_Gesture_BackupJobEdit, McpOnly: true, OnDatacenter: true, FreeName: true),
        new(BackupJobDelete, 33, Messages.TokenArming_Gesture_BackupJobDelete, McpOnly: true, OnDatacenter: true, FreeName: true),
        new(BackupJobRun, 31, Messages.TokenArming_Gesture_BackupJobRun, McpOnly: true, OnDatacenter: true, FreeName: true),
        new(ClusterOptions, 51, Messages.TokenArming_Gesture_ClusterOptions, McpOnly: true, OnDatacenter: true, FreeName: true),
        new(IsoDownload, 67, Messages.TokenArming_Gesture_IsoDownload, McpOnly: true, OnDatacenter: true, FreeName: true),
        new(IsoEject, 64, Messages.TokenArming_Gesture_IsoEject, McpOnly: true, OnDatacenter: true, FreeName: true),
        new(IsoRename, 75, Messages.TokenArming_Gesture_IsoRename, McpOnly: true, OnDatacenter: true, FreeName: true),
        new(IsoMove, 22, Messages.TokenArming_Gesture_IsoMove, McpOnly: true, OnDatacenter: true, FreeName: true),
        new(IsoDelete, 66, Messages.TokenArming_Gesture_IsoDelete, McpOnly: true, OnDatacenter: true, FreeName: true),
        new(Pool, 75, Messages.TokenArming_Gesture_Pool, McpOnly: true, OnDatacenter: true, FreeName: true),
        new(PoolDelete, 73, Messages.TokenArming_Gesture_PoolDelete, McpOnly: true, OnDatacenter: true, FreeName: true),
        new(ProxmoxAlertsOn, 77, Messages.TokenArming_Gesture_ProxmoxAlertsOn, McpOnly: true, OnDatacenter: true, FreeName: true),
        new(ProxmoxAlertsOff, 78, Messages.TokenArming_Gesture_ProxmoxAlertsOff, McpOnly: true, OnDatacenter: true, FreeName: true),
        new(ReadyTemplate, 71, Messages.TokenArming_Gesture_ReadyTemplate, McpOnly: true, OnDatacenter: true, FreeName: true),
        new(ReadySnippets, 75, Messages.TokenArming_Gesture_ReadySnippets, McpOnly: true, OnDatacenter: true, FreeName: true),
        new(ReadyTemplateUndo, 73, Messages.TokenArming_Gesture_ReadyTemplateUndo, McpOnly: true),
        new(Replication, 87, Messages.TokenArming_Gesture_Replication, McpOnly: true, OnDatacenter: true, FreeName: true),
        new(ReplicationDelete, 89, Messages.TokenArming_Gesture_ReplicationDelete, McpOnly: true, OnDatacenter: true, FreeName: true),
        new(DefenderOn, 77, Messages.TokenArming_Gesture_DefenderOn, McpOnly: true),
        new(DefenderOff, 78, Messages.TokenArming_Gesture_DefenderOff, McpOnly: true),
        new(HaRemains, 25, Messages.TokenArming_Gesture_HaRemains, McpOnly: true, OnDatacenter: true, FreeName: true)
    ];

    /// <summary>Capability (Permissions page) of the API action that each action of these groups takes up; null for an unknown action.</summary>
    private static string? EcrInfraCapability(string gesture) => gesture switch
    {
        NodeCertificate or Fingerprint => Capabilities.Certificates,
        CloudModel or CloudTemplateFix or IsoDownload or IsoRename or IsoMove or IsoDelete or ReadyTemplate or ReadySnippets or ReadyTemplateUndo =>
            Capabilities.VmCreate,
        HaRule or HaRuleDelete or BackupJobEdit or BackupJobDelete or BackupJobRun or ClusterOptions or Pool or PoolDelete or ProxmoxAlertsOn
            or ProxmoxAlertsOff or Replication or ReplicationDelete => Capabilities.NodesMaintenance,
        IsoEject or DefenderOn or DefenderOff => Capabilities.VmConfig,
        HaRemains => Capabilities.VmHa,
        _ => null
    };
}
