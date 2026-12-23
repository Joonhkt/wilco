using Entities.Constants;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     Arming actions of the MCP tools of the "Sensitive actions: storage and Ceph" groups: each carries the code of the same
///     on-screen action (docs/numeros.md, no new one), only holds for the tool that requested it (never recognized by the veto) and names its
///     object in the request: the storage, the pool (with the wanted value), the OSD, the service, the node, the disk, the flags or the deviation.
/// </summary>
public static partial class TokenArmingRules
{
    // ------------------------------------------------------------------ outils MCP : stockage
    public const string StorageAdd = "storage-add";
    public const string StorageEdit = "storage-edit";
    public const string StorageRemove = "storage-remove";
    public const string StoragePurge = "storage-purge";

    // ------------------------------------------------------------------ outils MCP : Ceph
    public const string CephPg = "ceph-pg";
    public const string CephAutoscale = "ceph-autoscale";
    public const string CephFlags = "ceph-flags";
    public const string CephPoolEdit = "ceph-pool-edit";
    public const string CephSetup = "ceph-setup";
    public const string CephOsdRestart = "ceph-osd-restart";
    public const string CephOsdStop = "ceph-osd-stop";
    public const string CephOsdStart = "ceph-osd-start";
    public const string CephUnblock = "ceph-unblock";
    public const string CephAlerts = "ceph-alerts";
    public const string CephRepair = "ceph-repair";
    public const string CephSites = "ceph-sites";
    public const string CephOsdAdd = "ceph-osd-add";
    public const string CephAlign = "ceph-align";
    public const string CephNodeRestart = "ceph-node-restart";
    public const string CephOsdRecreate = "ceph-osd-recreate";
    public const string CephOsdRemove = "ceph-osd-remove";
    public const string CephOrphanWipe = "ceph-orphan-wipe";
    public const string CephScrub = "ceph-scrub";
    public const string CephPgRepair = "ceph-pg-repair";
    public const string CephQuota = "ceph-quota";
    public const string CephPoolCreate = "ceph-pool-create";
    public const string CephFsCreate = "ceph-fs-create";

    // ------------------------------------------------------------------ CRUSH Rules tab
    public const string CephCrushRuleCreate = "ceph-crush-rule-create";
    public const string CephCrushRuleDelete = "ceph-crush-rule-delete";

    private static IEnumerable<TokenArmingGesture> SStockageGestures() =>
    [
        new(StorageAdd, 71, Messages.TokenArming_Gesture_StorageAdd, McpOnly: true, OnDatacenter: true, FreeName: true),
        new(StorageEdit, 75, Messages.TokenArming_Gesture_StorageEdit, McpOnly: true, OnDatacenter: true, FreeName: true),
        new(StorageRemove, 73, Messages.TokenArming_Gesture_StorageRemove, McpOnly: true, OnDatacenter: true, FreeName: true),
        new(StoragePurge, 35, Messages.TokenArming_Gesture_StoragePurge, McpOnly: true, OnDatacenter: true, FreeName: true),
        new(CephPg, 52, Messages.TokenArming_Gesture_CephPg, McpOnly: true, OnDatacenter: true, FreeName: true),
        new(CephAutoscale, 54, Messages.TokenArming_Gesture_CephAutoscale, McpOnly: true, OnDatacenter: true, FreeName: true),
        new(CephFlags, 51, Messages.TokenArming_Gesture_CephFlags, McpOnly: true, OnDatacenter: true, FreeName: true),
        new(CephPoolEdit, 75, Messages.TokenArming_Gesture_CephPoolEdit, McpOnly: true, OnDatacenter: true, FreeName: true),
        new(CephSetup, 71, Messages.TokenArming_Gesture_CephSetup, McpOnly: true, OnDatacenter: true, FreeName: true),
        new(CephOsdRestart, 61, Messages.TokenArming_Gesture_CephOsdRestart, McpOnly: true, OnDatacenter: true, FreeName: true),
        new(CephOsdStop, 61, Messages.TokenArming_Gesture_CephOsdStop, McpOnly: true, OnDatacenter: true, FreeName: true),
        new(CephOsdStart, 61, Messages.TokenArming_Gesture_CephOsdStart, McpOnly: true, OnDatacenter: true, FreeName: true),
        new(CephUnblock, 61, Messages.TokenArming_Gesture_CephUnblock, McpOnly: true, OnDatacenter: true, FreeName: true),
        new(CephAlerts, 91, Messages.TokenArming_Gesture_CephAlerts, McpOnly: true, OnDatacenter: true, FreeName: true),
        new(CephRepair, 71, Messages.TokenArming_Gesture_CephRepair, McpOnly: true, OnDatacenter: true, FreeName: true),
        new(CephSites, 53, Messages.TokenArming_Gesture_CephSites, McpOnly: true, OnDatacenter: true, FreeName: true),
        new(CephOsdAdd, 61, Messages.TokenArming_Gesture_CephOsdAdd, McpOnly: true, OnDatacenter: true, FreeName: true),
        new(CephAlign, 81, Messages.TokenArming_Gesture_CephAlign, McpOnly: true, OnDatacenter: true, FreeName: true),
        new(CephNodeRestart, 13, Messages.TokenArming_Gesture_CephNodeRestart, McpOnly: true, OnDatacenter: true, FreeName: true),
        new(CephOsdRecreate, 61, Messages.TokenArming_Gesture_CephOsdRecreate, McpOnly: true, OnDatacenter: true, FreeName: true),
        new(CephOsdRemove, 61, Messages.TokenArming_Gesture_CephOsdRemove, McpOnly: true, OnDatacenter: true, FreeName: true),
        new(CephOrphanWipe, 61, Messages.TokenArming_Gesture_CephOrphanWipe, McpOnly: true, OnDatacenter: true, FreeName: true),
        new(CephScrub, 55, Messages.TokenArming_Gesture_CephScrub, McpOnly: true, OnDatacenter: true, FreeName: true),
        new(CephPgRepair, 56, Messages.TokenArming_Gesture_CephPgRepair, McpOnly: true, OnDatacenter: true, FreeName: true),
        new(CephQuota, 54, Messages.TokenArming_Gesture_CephQuota, McpOnly: true, OnDatacenter: true, FreeName: true),
        new(CephPoolCreate, 57, Messages.TokenArming_Gesture_CephPoolCreate, McpOnly: true, OnDatacenter: true, FreeName: true),
        new(CephFsCreate, 59, Messages.TokenArming_Gesture_CephFsCreate, McpOnly: true, OnDatacenter: true, FreeName: true),
        new(CephCrushRuleCreate, 76, Messages.TokenArming_Gesture_CephCrushRuleCreate, McpOnly: true, OnDatacenter: true, FreeName: true),
        new(CephCrushRuleDelete, 78, Messages.TokenArming_Gesture_CephCrushRuleDelete, McpOnly: true, OnDatacenter: true, FreeName: true)
    ];

    /// <summary>
    ///     Capability (Permissions page) of the API action that each action of these groups takes up: "Node maintenance" on the whole
    ///     datacenter, like each action taken up; null for an unknown action.
    /// </summary>
    private static string? SStockageCapability(string gesture) => _SStockageIds.Contains(gesture) ? Capabilities.NodesMaintenance : null;

    private static readonly HashSet<string> _SStockageIds = new(StringComparer.Ordinal)
    {
        StorageAdd, StorageEdit, StorageRemove, StoragePurge, CephPg, CephAutoscale, CephFlags, CephPoolEdit, CephSetup, CephOsdRestart, CephOsdStop,
        CephOsdStart, CephUnblock, CephAlerts, CephRepair, CephSites, CephOsdAdd, CephAlign, CephNodeRestart, CephOsdRecreate, CephOsdRemove, CephOrphanWipe, CephScrub,
        CephPgRepair, CephQuota, CephPoolCreate, CephFsCreate, CephCrushRuleCreate, CephCrushRuleDelete
    };
}
