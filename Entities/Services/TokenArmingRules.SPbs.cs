using Entities.Constants;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     Arming actions of the MCP tools of the "Sensitive: PBS, restores" groups: each carries the code of the same on-screen
///     action (docs/numeros.md, no new one) and only holds for the tool that requested it (never recognized by the veto). PBS server: the
///     request targets the PBS, with the object named (server, datastore, groups, job, remote); restore to a new VM: its name; file or
///     backup of a VM: the VM.
/// </summary>
public static partial class TokenArmingRules
{
    // ------------------------------------------------------------------ outils MCP : PBS
    public const string PbsEdit = "pbs-edit";
    public const string PbsReboot = "pbs-reboot";
    public const string PbsShutdown = "pbs-shutdown";
    public const string PbsUpgrade = "pbs-upgrade";
    public const string PbsGc = "pbs-gc";
    public const string PbsVerify = "pbs-verify";
    public const string PbsPrune = "pbs-prune";
    public const string PbsSyncRun = "pbs-sync-run";
    public const string PbsGroupDelete = "pbs-group-delete";
    public const string PbsSnapshotDelete = "pbs-snapshot-delete";
    public const string PbsProtect = "pbs-protect";
    public const string PbsNotes = "pbs-notes";
    public const string PbsOwner = "pbs-owner";
    public const string PbsJob = "pbs-job";
    public const string PbsJobDelete = "pbs-job-delete";
    public const string PbsRemote = "pbs-remote";
    public const string PbsRemoteDelete = "pbs-remote-delete";
    public const string PbsSyncPair = "pbs-sync-pair";
    public const string PbsDatastore = "pbs-datastore";
    public const string PbsNamespace = "pbs-namespace";

    // ------------------------------------------------------------------ outils MCP : restauration
    public const string FileRestore = "file-restore";
    public const string RestoreToNewVm = "restore-new";
    public const string RestoreTest = "restore-test";
    public const string BackupVolumeEdit = "backup-volume-edit";
    public const string BackupVolumeDelete = "backup-volume-delete";

    private static IEnumerable<TokenArmingGesture> SPbsGestures() =>
    [
        Pbs(PbsEdit, 75, Messages.TokenArming_Gesture_PbsEdit),
        Pbs(PbsReboot, 13, Messages.TokenArming_Gesture_PbsReboot),
        Pbs(PbsShutdown, 12, Messages.TokenArming_Gesture_PbsShutdown),
        Pbs(PbsUpgrade, 81, Messages.TokenArming_Gesture_PbsUpgrade),
        Pbs(PbsGc, 36, Messages.TokenArming_Gesture_PbsGc),
        Pbs(PbsVerify, 34, Messages.TokenArming_Gesture_PbsVerify),
        Pbs(PbsPrune, 35, Messages.TokenArming_Gesture_PbsPrune),
        Pbs(PbsSyncRun, 89, Messages.TokenArming_Gesture_PbsSyncRun),
        Pbs(PbsGroupDelete, 38, Messages.TokenArming_Gesture_PbsGroupDelete),
        Pbs(PbsSnapshotDelete, 37, Messages.TokenArming_Gesture_PbsSnapshotDelete),
        Pbs(PbsProtect, 39, Messages.TokenArming_Gesture_PbsProtect),
        Pbs(PbsNotes, 51, Messages.TokenArming_Gesture_PbsNotes),
        Pbs(PbsOwner, 52, Messages.TokenArming_Gesture_PbsOwner),
        Pbs(PbsJob, 33, Messages.TokenArming_Gesture_PbsJob),
        Pbs(PbsJobDelete, 33, Messages.TokenArming_Gesture_PbsJobDelete),
        Pbs(PbsRemote, 56, Messages.TokenArming_Gesture_PbsRemote),
        Pbs(PbsRemoteDelete, 56, Messages.TokenArming_Gesture_PbsRemoteDelete),
        Pbs(PbsSyncPair, 59, Messages.TokenArming_Gesture_PbsSyncPair),
        Pbs(PbsDatastore, 58, Messages.TokenArming_Gesture_PbsDatastore),
        Pbs(PbsNamespace, 57, Messages.TokenArming_Gesture_PbsNamespace),
        new(FileRestore, 32, Messages.TokenArming_Gesture_FileRestore, McpOnly: true),
        new(RestoreToNewVm, 32, Messages.TokenArming_Gesture_RestoreNew, McpOnly: true, OnDatacenter: true),
        new(RestoreTest, 32, Messages.TokenArming_Gesture_RestoreTest, McpOnly: true, OnDatacenter: true, FreeName: true),
        new(BackupVolumeEdit, 39, Messages.TokenArming_Gesture_BackupVolumeEdit, McpOnly: true),
        new(BackupVolumeDelete, 37, Messages.TokenArming_Gesture_BackupVolumeDelete, McpOnly: true)
    ];

    /// <summary>Action on a PBS server: the request targets the server, with the object (datastore, groups, job, remote) freely named.</summary>
    private static TokenArmingGesture Pbs(string id, int function, string label) => new(id, function, label, McpOnly: true, OnDatacenter: true, FreeName: true);

    /// <summary>Capability (Permissions page) of the API action that each action of these groups takes up; null for an unknown action.</summary>
    private static string? SPbsCapability(string gesture) => gesture switch
    {
        PbsEdit or PbsRemote or PbsRemoteDelete or PbsSyncPair or PbsDatastore => Capabilities.Datacenters,
        PbsReboot or PbsShutdown or PbsUpgrade or PbsGc or PbsVerify or PbsPrune or PbsSyncRun or PbsGroupDelete or PbsSnapshotDelete or PbsProtect
            or PbsNotes or PbsOwner or PbsJob or PbsJobDelete or PbsNamespace => Capabilities.PbsOperate,
        FileRestore or BackupVolumeEdit or BackupVolumeDelete => Capabilities.VmBackups,
        RestoreToNewVm or RestoreTest => Capabilities.VmCreate,
        _ => null
    };
}
