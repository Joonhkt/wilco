using System.Globalization;
using System.Text.RegularExpressions;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>Status of an audit log entry, as displayed by the list (icon in the first column).</summary>
public enum AuditEntryStatus
{
    /// <summary>Action accepted, Proxmox task still running.</summary>
    Running,
    Ok,

    /// <summary>Proxmox task finished with warnings ("WARNINGS: n").</summary>
    Warning,

    /// <summary>Proxmox task stopped on request ("interrupted by signal"), or job stopped on request or cut by a restart: neither successful nor failed.</summary>
    Interrupted,
    Error,

    /// <summary>End of a job where a person skipped everything: nothing failed, nothing was done.</summary>
    Passed
}

/// <summary>Tint of an entry's action: green (creation, start), orange (clean shutdown, migration), red (deletion, refusal), blue.</summary>
public enum AuditTone
{
    Info,
    Success,
    Warning,
    Danger
}

/// <summary>Log row: the entry shown and those it groups (itself included, most recent first).</summary>
public sealed record AuditRow(AuditEntryDto Entry, IReadOnlyList<AuditEntryDto> Grouped)
{
    /// <summary>Not null: row that groups the entries written by a single read of the Logs page (<see cref="AuditLogsRead" />).</summary>
    public AuditLogsReadSummary? LogsRead { get; init; }
}

/// <summary>
///     Pure core of the audit log display (dense list): status, icon and tint of the action, icon and label of the entity type,
///     duration, shortened correlation ID, "loaded / total" counter and Proxmox task of the entry (task log).
/// </summary>

public static class AuditDisplay
{
    /// <summary>Characters of a correlation ID kept in the list (the detail and the tooltip give it in full).</summary>
    public const int ShortCorrelationLength = 8;

    private static CultureInfo _Culture => CultureInfo.CurrentCulture;

    /// <summary>In progress (task started, not finished yet), OK, warnings or error (action refused, failed, or failed task).</summary>
    public static AuditEntryStatus Status(AuditEntryDto entry)
    {
        if (IsJobEnd(entry))
            return JobEndStatus(entry);
        if (!entry.Success)
            return TaskExitRules.IsInterrupted(entry.TaskStatus) ? AuditEntryStatus.Interrupted : AuditEntryStatus.Error;
        if (string.Equals(entry.TaskStatus, "Running", StringComparison.Ordinal))
            return AuditEntryStatus.Running;
        // End of a step or of a subtask that a person skipped: written as successful, its detail says it.
        if (entry is { Action: AuditActions.RunTool, EntityType: AuditEntityTypes.Job }
            && entry.DetailParts?.Contains($"\"{nameof(Messages.AuditText_JobState_Passed)}\"", StringComparison.Ordinal) == true)
            return AuditEntryStatus.Passed;
        return TaskExitRules.Of(entry.TaskStatus) switch
        {
            TaskExit.Interrupted => AuditEntryStatus.Interrupted,
            TaskExit.Warnings => AuditEntryStatus.Warning,
            _ => AuditEntryStatus.Ok
        };
    }

    /// <summary>
    ///     Status of the end of a job, the same as in Tasks and in the planner: read from its text ("interrompu par le redémarrage…", "échecs
    ///     partiels"), whichever version wrote it. "Success" alone only says that no step failed and that nothing cut the job.
    /// </summary>
    private static AuditEntryStatus JobEndStatus(AuditEntryDto entry)
    {
        bool Ended(string how) => entry.Details!.Contains(JobEndMark + how, StringComparison.Ordinal);
        return Ended("interrompu ") ? AuditEntryStatus.Interrupted
            : Ended("avec avertissements") || Ended("échecs partiels") ? AuditEntryStatus.Warning
            : Ended("passée") ? AuditEntryStatus.Passed
            : entry.Success ? AuditEntryStatus.Ok : AuditEntryStatus.Error;
    }

    /// <summary>Bootstrap icon of an entry's status.</summary>
    public static string StatusIcon(AuditEntryStatus status) => status switch
    {
        AuditEntryStatus.Running => "bi-arrow-repeat",
        AuditEntryStatus.Warning => "bi-exclamation-triangle-fill",
        AuditEntryStatus.Interrupted => "bi-stop-circle-fill",
        AuditEntryStatus.Error => "bi-x-circle-fill",
        AuditEntryStatus.Passed => "bi-skip-forward-fill",
        _ => "bi-check-circle-fill"
    };

    /// <summary>Status in plain words: "In progress", "OK", "Warnings", "Interrupted", "Error", "Skipped".</summary>
    public static string StatusLabel(AuditEntryStatus status) => status switch
    {
        AuditEntryStatus.Running => Localization.Text.T("En cours"),
        AuditEntryStatus.Warning => Localization.Text.T("Avertissements"),
        AuditEntryStatus.Interrupted => Localization.Text.T("Interrompue"),
        AuditEntryStatus.Error => Localization.Text.T("Erreur"),
        AuditEntryStatus.Passed => Localization.Text.T("Passée"),
        _ => "OK"
    };

    /// <summary>Status tooltip: the outcome of the Proxmox task when there is one ("OK", "WARNINGS: 2", error message).</summary>
    public static string StatusTitle(AuditEntryDto entry, AuditEntryStatus status) =>
        entry.TaskStatus is { } issue && issue != "Running" ? Localization.Text.T("{0} : {1}", StatusLabel(status), InWords(entry, issue)) : StatusLabel(status);

    /// <summary>"received interrupt" of a clean shutdown: cut before the VM was off (delay over, or forced stop); any other text as Proxmox wrote it.</summary>
    private static string InWords(AuditEntryDto entry, string issue) =>
        entry.Action == AuditActions.Shutdown && issue.Contains("received interrupt", StringComparison.OrdinalIgnoreCase) ? Messages.Audit_ShutdownCut : issue;

    /// <summary>
    ///     Error message of a failed entry: the outcome of its Proxmox task ("VM is locked (backup)") when that is what failed;
    ///     null otherwise (the entry details then say why).
    /// </summary>
    public static string? TaskError(AuditEntryDto entry) =>
        Status(entry) == AuditEntryStatus.Error && !string.IsNullOrWhiteSpace(entry.TaskStatus) && entry.TaskStatus is not ("OK" or "Running")
            ? InWords(entry, entry.TaskStatus)
            : null;

    /// <summary>Bootstrap icon of the action: the command's one when the action is a command (<see cref="CommandIcons" />), otherwise an icon of its family.</summary>
    public static string ActionIcon(string action) => action switch
    {
        AuditActions.Start => CommandIcons.Start,
        AuditActions.Shutdown => CommandIcons.Shutdown,
        AuditActions.Stop => CommandIcons.Stop,
        AuditActions.Reboot or AuditActions.NodeReboot => CommandIcons.Reboot,
        AuditActions.NodeShutdown => CommandIcons.Shutdown,
        AuditActions.Reset => CommandIcons.Reset,
        AuditActions.Suspend => CommandIcons.Suspend,
        AuditActions.Resume => CommandIcons.Resume,
        AuditActions.Migrate => CommandIcons.Migrate,
        AuditActions.Relocate => CommandIcons.Relocate,
        AuditActions.MoveDisk => CommandIcons.MoveDisk,
        AuditActions.Console or AuditActions.LaboRdpBrowser => CommandIcons.Console,
        AuditActions.SnapshotCreate => CommandIcons.Snapshot,
        AuditActions.SnapshotRollback => CommandIcons.Rollback,
        AuditActions.SnapshotDelete or AuditActions.Delete or AuditActions.UserDelete or AuditActions.GroupDelete or AuditActions.RoleDelete
            or AuditActions.PbsGroupDelete or AuditActions.PbsSnapshotDelete => CommandIcons.Delete,
        AuditActions.Destroy or AuditActions.ClientDestroy => CommandIcons.Destroy,
        AuditActions.Backup => CommandIcons.Backup,
        AuditActions.Restore or AuditActions.BackupFileRestore => "bi-arrow-counterclockwise",
        AuditActions.BackupFileDownload => "bi-download",
        AuditActions.HaAdd or AuditActions.HaUpdate => CommandIcons.HaApply,
        AuditActions.HaRemove => CommandIcons.HaRemove,
        AuditActions.StopTask or AuditActions.ClientRunStop => CommandIcons.Interrupt,
        AuditActions.Arm or AuditActions.TokenArmingGrant => CommandIcons.Arm,
        AuditActions.TokenArmingRequest or AuditActions.RightRevokeRequest => "bi-envelope-paper",
        AuditActions.RightRevokeConfirm => "bi-person-dash",
        AuditActions.RightRevokeRefuse => "bi-x-circle",
        AuditActions.RightRevokeExpire => "bi-hourglass-bottom",
        AuditActions.AdminGranted => "bi-shield-plus",
        AuditActions.AccessRequest => "bi-person-plus",
        AuditActions.AccessRequestAccept => "bi-person-check",
        AuditActions.AccessRequestRefuse => "bi-person-x",
        AuditActions.AccessRequestExpire => "bi-hourglass-bottom",
        AuditActions.LinkedGroupRefresh => "bi-arrow-clockwise",
        AuditActions.TokenArmingRefuse => "bi-x-circle",
        AuditActions.TokenArmingExpire => "bi-hourglass-bottom",
        AuditActions.Disarm => "bi-lock",
        AuditActions.GuestUnlock => "bi-unlock",
        AuditActions.GuestPackages => CommandIcons.UpdatePackages,
        AuditActions.GuestDefenderOn or AuditActions.GuestDefenderOff => "bi-shield-check",
        AuditActions.AccessDenied or AuditActions.ParameterRefused => "bi-slash-circle",
        AuditActions.TestConnection => CommandIcons.TestConnection,
        AuditActions.DatacenterTokenBootstrap => "bi-key",
        AuditActions.IntegrationTest => CommandIcons.TestIntegration,
        AuditActions.GatusConfigWrite => "bi-file-earmark-code",
        AuditActions.ProbeMigrate => "bi-arrow-left-right",
        AuditActions.PbsGarbageCollect => CommandIcons.GarbageCollect,
        AuditActions.PbsVerify => CommandIcons.Verify,
        AuditActions.AptRefresh => CommandIcons.RefreshUpdates,
        AuditActions.NodeUpgrade => "bi-box-arrow-up",
        AuditActions.CephFlag => "bi-flag",
        AuditActions.CephPg or AuditActions.CephSetup or AuditActions.CephPool => "bi-diagram-3",
        AuditActions.CephScrub or AuditActions.CephRepair => "bi-bandaid",
        AuditActions.CephOsd => "bi-device-ssd",
        AuditActions.CephAlign => "bi-arrow-up-circle",
        AuditActions.CephDaemonsRestart => "bi-arrow-repeat",
        AuditActions.CephPoolCreate => "bi-database-add",
        AuditActions.CephPoolEdit => "bi-pencil",
        AuditActions.CephCrushRuleCreate or AuditActions.CephCrushRuleEdit or AuditActions.CephCrushRuleDelete => "bi-diagram-3",
        AuditActions.CephCleanup => "bi-trash3",
        AuditActions.CephPoolDestroy or AuditActions.CephFsDestroy => "bi-trash",
        AuditActions.CephMdsCreate => "bi-hdd-network",
        AuditActions.CephFsCreate => "bi-folder-plus",
        AuditActions.CephCrash or AuditActions.CephEvents => "bi-bandaid",
        AuditActions.Cdrom => "bi-disc",
        AuditActions.CloudInit => "bi-cloud",
        AuditActions.GuestNotes => "bi-sticky",
        AuditActions.GuestProtection => "bi-lock",
        AuditActions.BackupVolumeEdit => "bi-shield-lock",
        AuditActions.GuestTags => "bi-tags",
        AuditActions.GuestPool => "bi-collection",
        AuditActions.GuestNicLink or AuditActions.AddNetwork or AuditActions.NetworkEdit or AuditActions.NetworkRemove => "bi-ethernet",
        AuditActions.ContainerOptions => "bi-sliders",
        AuditActions.MountPointAdd => "bi-hdd-network",
        AuditActions.ContainerConvert => "bi-arrow-left-right",
        AuditActions.GuestIoLimit => "bi-speedometer2",
        AuditActions.GuestPassword => "bi-key",
        AuditActions.CloudInitKey => "bi-key",
        AuditActions.PersonalSshKey => "bi-key",
        AuditActions.IsoUpload => "bi-cloud-arrow-up",
        AuditActions.CloudImageDownload or AuditActions.TemplateDownload => "bi-cloud-arrow-down",
        AuditActions.HelperScript => "bi-box-seam",
        AuditActions.TemplateConvert => "bi-layers",
        AuditActions.IsoDelete => "bi-trash",
        AuditActions.IsoRename => "bi-pencil",
        AuditActions.IsoMove => "bi-arrow-right-square",
        AuditActions.IsoCopy => "bi-copy",
        AuditActions.NodeHaMaintenance => "bi-cone-striped",
        AuditActions.HaPolicy => "bi-shield-shaded",
        AuditActions.HaRule => "bi-sliders",
        AuditActions.BackupJob => "bi-calendar-check",
        AuditActions.BackupJobRun => "bi-play-circle",
        AuditActions.ClusterOptions => "bi-gear",
        AuditActions.NodeSshKey => "bi-key",
        AuditActions.NodeSshScript or AuditActions.NodeSshScriptAuto => "bi-file-earmark-code",
        AuditActions.NodeGovernor => "bi-speedometer2",
        AuditActions.SubscriptionNag => "bi-eye-slash",
        AuditActions.Firewall => "bi-bricks",
        AuditActions.FirewallProfileCreate or AuditActions.FirewallProfileUpdate or AuditActions.FirewallProfileDelete or AuditActions.FirewallProfileApply or AuditActions.FirewallProfileRemove => "bi-shield-lock",
        AuditActions.NodeCertificate or AuditActions.NodeAcme or AuditActions.DatacenterFingerprintAccept or AuditActions.WilcoCertificateImport or AuditActions.WilcoCertificateRegenerate => "bi-shield-lock",
        AuditActions.NodeRemove => "bi-node-minus",
        AuditActions.Sdn => "bi-diagram-3",
        AuditActions.NodeAdd => "bi-node-plus",
        AuditActions.NodeSetup => "bi-wrench-adjustable",
        AuditActions.NodeNetwork => "bi-ethernet",
        AuditActions.NetworkAlign => "bi-ethernet",
        AuditActions.NicPinning => "bi-ethernet",
        AuditActions.NodeIperf => "bi-speedometer2",
        AuditActions.RootTwoFactor => "bi-shield-lock",
        AuditActions.CorosyncLink => "bi-diagram-3",
        AuditActions.CorosyncLinkEdit => "bi-pencil",
        AuditActions.NodeNetworkEdit => "bi-ethernet",
        AuditActions.NodeNetworkApply => "bi-arrow-repeat",
        AuditActions.HardwareMapping => "bi-gpu-card",
        AuditActions.GuestDeviceAdd => "bi-usb-plug",
        AuditActions.CorosyncLinkRemove => "bi-trash",
        AuditActions.HaDisarm => "bi-shield-slash",
        AuditActions.HaArm => "bi-shield-check",
        AuditActions.CorosyncRestart => "bi-arrow-repeat",
        AuditActions.QDeviceSetup => "bi-hdd-network",
        AuditActions.QDeviceRestart => "bi-arrow-repeat",
        AuditActions.NodeMtu => "bi-ethernet",
        AuditActions.NodeDiskClean => "bi-trash",
        AuditActions.ZfsDiskReplace => "bi-device-hdd",
        AuditActions.NodeSmartTest => "bi-clipboard-pulse",
        AuditActions.NodeZfsArc => "bi-memory",
        AuditActions.ZfsScrub => "bi-search",
        AuditActions.ZfsClear => "bi-eraser",
        AuditActions.StorageBackupDelete => "bi-trash",
        AuditActions.LvmThinMeta => "bi-arrows-angle-expand",
        AuditActions.ProxmoxUserDisable => "bi-person-x",
        AuditActions.ProxmoxIdentityCreate => "bi-person-plus",
        AuditActions.ProxmoxIdentityUpdate => "bi-person-gear",
        AuditActions.ProxmoxIdentityDelete => "bi-person-dash",
        AuditActions.ProxmoxIdentityRefuse => "bi-person-x",
        AuditActions.ProxmoxIdentityShared => "bi-key",
        AuditActions.ProxmoxIdentityStop => "bi-person-lock",
        AuditActions.ProxmoxIdentityPurge => "bi-person-x",
        AuditActions.ProxmoxIdentityToken => "bi-key",
        AuditActions.ProxmoxIdentityRun => "bi-arrow-repeat",
        AuditActions.ClientPortalAccount => "bi-person-badge",
        AuditActions.ClientPortalAccountRemove => "bi-person-dash",
        AuditActions.ClientPortalGroup => "bi-people",
        AuditActions.ProxmoxRealmTfa => "bi-shield-lock",
        AuditActions.StorageAdd => "bi-hdd-network",
        AuditActions.StorageEdit => "bi-pencil",
        AuditActions.StorageEnable => "bi-toggle-on",
        AuditActions.StorageDisable => "bi-toggle-off",
        AuditActions.StorageRemove => "bi-x-circle",
        AuditActions.StoragePurge => "bi-scissors",
        AuditActions.StorageDirCreate => "bi-folder-plus",
        AuditActions.RunTool or AuditActions.JobCancel or AuditActions.ClientRun or AuditActions.ClientOperation => "bi-tools",
        AuditActions.ActionScheduleRun => "bi-calendar-check",
        AuditActions.ClientRunEnd => "bi-flag-fill",
        AuditActions.ClientDeploy => CommandIcons.Deploy,
        AuditActions.ClientDeployRetry => CommandIcons.Relaunch,
        AuditActions.ClientDeployAbandon => CommandIcons.Abandon,
        AuditActions.ClientDelete => CommandIcons.Delete,
        AuditActions.Clone => "bi-copy",
        AuditActions.VmCreate => CommandIcons.CreateVm,
        AuditActions.LaboExtension => CommandIcons.Extend,
        AuditActions.ViewAsStart or AuditActions.ViewAsStop => "bi-eye",
        AuditActions.LocalLogin => "bi-box-arrow-in-right",
        AuditActions.SignInMethod => "bi-door-open",
        AuditActions.SignInTest => CommandIcons.TestIntegration,
        AuditActions.AccountPreview => "bi-person-check",
        AuditActions.PasswordSet or AuditActions.PasswordReset or AuditActions.PasswordChange or AuditActions.LaboCredentials or AuditActions.ApiTokenCreate
            or AuditActions.ApiTokenRevoke or AuditActions.ApiTokenScope or AuditActions.ApiTokenMandateGive or AuditActions.ApiTokenMandateWithdraw
            or AuditActions.ApiTokenMandateUse or AuditActions.ApiTokenMandateFall => "bi-key",
        AuditActions.RightGrant or AuditActions.RightRevoke or AuditActions.RoleCreate or AuditActions.RoleUpdate => "bi-person-lock",
        AuditActions.ObjectGroupCreate or AuditActions.ObjectGroupUpdate or AuditActions.ObjectGroupDelete or AuditActions.ObjectGroupPoolChange => "bi-collection",
        AuditActions.UserCreate or AuditActions.UserUpdate or AuditActions.AccountUpdate => "bi-person",
        AuditActions.GroupCreate or AuditActions.GroupUpdate or AuditActions.GroupMembers => "bi-people",
        AuditActions.SettingUpdate or AuditActions.PublicAddressChange or AuditActions.LaboSettings or AuditActions.IntegrationSettings or AuditActions.LaboConfigure => "bi-sliders",
        AuditActions.DashboardDefault => "bi-grid-1x2",
        AuditActions.WallEdit => "bi-tv",
        AuditActions.TrashRestore => "bi-arrow-counterclockwise",
        AuditActions.TrashErase or AuditActions.TrashEmpty or AuditActions.TrashPurge => "bi-trash",
        AuditActions.WallLinkCreate => "bi-qr-code",
        AuditActions.WallLinkRevoke => "bi-x-octagon",
        AuditActions.Create or AuditActions.ClientCreate or AuditActions.ClientCatalogCreate or AuditActions.LaboEnvironment => "bi-plus-circle",
        AuditActions.ClientImport or AuditActions.ClientTakeOver => "bi-box-arrow-in-down",
        AuditActions.ClientSemaphoreSync => "bi-arrow-left-right",
        AuditActions.ClientNetworkDeploy => "bi-diagram-3",
        AuditActions.ClientNetworkPlanRefused => "bi-x-octagon",
        AuditActions.AppPackageAdd => "bi-box-seam",
        AuditActions.AppPackageVerify => "bi-shield-check",
        AuditActions.ClientAppInstall => "bi-box-arrow-in-down-right",
        AuditActions.ClientProbesCreate => "bi-activity",
        AuditActions.ClientCheck => "bi-clipboard2-check",
        AuditActions.ClientDeactivate => "bi-pause-circle",
        AuditActions.ClientActivate => "bi-play-circle",
        AuditActions.HealthIgnore => "bi-bell-slash",
        AuditActions.HealthReactivate => "bi-bell",
        AuditActions.HealthAutoFix => "bi-magic",
        AuditActions.VulnerabilityMute => "bi-volume-mute",
        AuditActions.VulnerabilityUnmute => "bi-volume-up",
        AuditActions.ServicesDetect => "bi-search",
        AuditActions.VulnerabilityScan => "bi-shield-exclamation",
        AuditActions.ReportMailSend => "bi-envelope",
        AuditActions.DockerHost => "bi-box-seam",
        AuditActions.DockerAction => "bi-boxes",
        AuditActions.DockerFiles => "bi-file-earmark-code",
        AuditActions.DockerTerminal => "bi-terminal",
        AuditActions.AiCommand => "bi-play",
        AuditActions.GuestCommand => "bi-terminal",
        AuditActions.AppTemplateCreate or AuditActions.AppTemplateUpdate or AuditActions.AppTemplateDelete => "bi-box-seam",
        AuditActions.AppInstall => "bi-box-arrow-down",
        AuditActions.GuestRestartService => "bi-arrow-clockwise",
        AuditActions.NodeShell => "bi-terminal",
        AuditActions.NodeHostBackup => "bi-cloud-arrow-up",
        AuditActions.NodeHostBackupWaived => "bi-cloud-slash",
        AuditActions.NodeHostRestore => "bi-cloud-arrow-down",
        AuditActions.NodeManagementCard => "bi-motherboard",
        AuditActions.NodePowerOn => CommandIcons.Start,
        AuditActions.NodePowerCycle => "bi-arrow-repeat",
        AuditActions.NodeServiceRestart => "bi-arrow-repeat",
        AuditActions.NodeFirmwareUpdate => "bi-cpu",
        AuditActions.NodeMajorUpgrade or AuditActions.GuestDistUpgrade => "bi-box-arrow-in-up",
        AuditActions.NodeScreen => "bi-display",
        AuditActions.NodeManagementCardTest => "bi-motherboard",
        AuditActions.NodeIpmiCertificate => "bi-shield-lock",
        AuditActions.LoadCpuTarget => "bi-cpu",
        AuditActions.LoadReference => "bi-bookmark",
        AuditActions.NotificationSilence => "bi-bell-slash",
        AuditActions.ProxmoxAlertsOn => "bi-envelope-check",
        AuditActions.ProxmoxAlertsOff => "bi-envelope-dash",
        AuditActions.NotificationSilenceEnd => "bi-bell",
        _ => Modules.ModuleCatalog.AuditAction(action)?.Icon ?? "bi-pencil"
    };

    /// <summary>Proxmox protection removed ("protection=0"): a single operation code (39) is used for both setting and removing it.</summary>
    public static bool IsProtectionRemoval(string action, string? details) =>
        action == AuditActions.GuestProtection && details?.Contains("protection=0", StringComparison.Ordinal) == true;

    /// <summary>
    ///     "Launch" line of an operation page: "Lab firewall", then for a firewall action the object touched ("alias t2 = 10.0.0.1
    ///     ajouté", "règle 3 supprimée : …") taken from the audit detail, so that what changed is known without opening the log.
    /// </summary>
    public static string LaunchLine(string action, string? entityName, string? details)
    {
        // "Configuration checked": the name of the entry would say it twice.
        if (IsConfigurationCheck(action, details))
            return Messages.Audit_Action_ConfigurationCheck;
        var line = $"{ActionLabel(action)} {entityName}".Trim();
        return action == AuditActions.Firewall && !string.IsNullOrWhiteSpace(details) ? $"{line} : {details.Trim()}" : line;
    }

    /// <summary>Import only checked (nothing written): same action as the import, only its detail tells them apart.</summary>
    private static bool IsConfigurationCheck(string action, string? details) =>
        action == AuditActions.ConfigurationImport && details is not null
        && Localization.LanguageScope.InAnyLanguage(() => details.StartsWith(Messages.AuditText_Configuration_Check.TrimEnd(), StringComparison.Ordinal));

    /// <summary>Label of the action of an entry: a configuration that was only checked was not imported.</summary>
    public static string ActionLabel(AuditEntryDto entry) =>
        IsConfigurationCheck(entry.Action, entry.Details) ? Messages.Audit_Action_ConfigurationCheck : ActionLabel(entry.Action);

    /// <summary>Short French label of the action ("Démarrage", "Alerte ignorée"); the technical code if it is unknown.</summary>
    public static string ActionLabel(string action) =>
        Messages.ResourceManager.GetString("Audit_Action_" + action, CultureInfo.CurrentCulture) is { Length: > 0 } label ? label
        : Modules.ModuleCatalog.AuditAction(action) is { } declared ? Text.T(declared.Label) : action;

    /// <summary>
    ///     Codes of the actions whose displayed label ("Password", "Verification") contains <paramref name="search" />, ignoring
    ///     case and accents: the log search finds what the list shows.
    /// </summary>
    public static IReadOnlyList<string> ActionsLabelled(string? search)
    {
        if (string.IsNullOrWhiteSpace(search))
            return [];
        var compare = CultureInfo.CurrentCulture.CompareInfo;
        return [.. AuditModules.Actions.Values.SelectMany(a => a).Distinct(StringComparer.Ordinal)
            .Where(action => compare.IndexOf(ActionLabel(action), search.Trim(), CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) >= 0)];
    }

    /// <summary>
    ///     Name of an entry's object in the reader's language: a setting is logged under its French label (catalog), translated on
    ///     display (otherwise "Durée de l'armement…" would stay in French in "Latest changes" in English); any other name (VM, account) stays as is.
    /// </summary>
    public static string? EntityName(AuditEntryDto entry) =>
        entry.EntityType == AuditEntityTypes.Setting && entry.EntityName is { } label ? Localization.Text.T(label)
            : entry.EntityName is null && SecurityRouteName(entry) is { } route ? route
            : entry.EntityType == AuditEntityTypes.Job ? InReaderLanguage(entry.EntityName)
            : LaboJobTitle(entry.EntityName);

    /// <summary>
    ///     Job title (text from Messages) logged in the language of whoever started it, found from its template and its values, and rendered in
    ///     the reader's language ("Déplacer les disques vers X" on the numbered page in English); the stored text as a fallback.
    /// </summary>
    private static string? InReaderLanguage(string? name) =>
        LaboJobTitle(name) is var labo && !string.Equals(labo, name, StringComparison.Ordinal)
            ? labo
            : Localization.ResourceTexts.Pick(name, Localization.ResourceTexts.InEachLanguage(name));

    /// <summary>Route that checks a local password, target of an "Access denied" (401): shown as "Sign-in refused (local account)".</summary>
    private const string LocalVerifyRoute = "POST /api/auth/local/verify";

    private static string? SecurityRouteName(AuditEntryDto entry) =>
        entry is { EntityType: AuditEntityTypes.Security, Action: AuditActions.AccessDenied }
        && string.Equals(entry.EntityId, LocalVerifyRoute, StringComparison.OrdinalIgnoreCase)
            ? Messages.Audit_Target_LocalLoginRefused
            : null;

    /// <summary>
    ///     Checkbox filter set by the log address ("?action=", "?dc="): the link sets its value; a following link that no longer carries it
    ///     removes the one from the previous link (otherwise "?action=LocalLogin" then "?user=admin" would keep only sign-ins), unless
    ///     the user changed the filter in the meantime.
    /// </summary>
    public static IReadOnlySet<string> LinkFilter(IReadOnlySet<string> current, string? previousLink, string? link)
    {
        ArgumentNullException.ThrowIfNull(current);
        if (!string.IsNullOrEmpty(link))
            return new HashSet<string>([link], StringComparer.Ordinal);
        return !string.IsNullOrEmpty(previousLink) && current.SetEquals([previousLink]) ? new HashSet<string>(StringComparer.Ordinal) : current;
    }

    /// <summary>
    ///     Identifier shown next to an entity name (wide screen), null when it adds nothing: no name, identifier equal to the name
    ///     (account "admin (admin)") or internal identifier of 32 hexadecimal digits (datacenter, job), alone or after "user:" / "group:".
    ///     The row detail keeps it.
    /// </summary>
    public static string? EntityIdShown(AuditEntryDto entry) =>
        entry.EntityName is null || string.Equals(entry.EntityId, entry.EntityName, StringComparison.OrdinalIgnoreCase) || Guid.TryParseExact(entry.EntityId, "N", out _)
            || (entry.EntityId.Split(':', 2) is [("user" or "group"), var guid] && Guid.TryParseExact(guid, "N", out _))
            ? null
            : entry.EntityId;

    /// <summary>Lab job titles written in French in the log ("Créer X"), rendered in the reader's language.</summary>
    private static readonly Lazy<IReadOnlyList<(Regex Pattern, string Key)>> _LaboJobTitles = new(() =>
        [.. new[]
        {
            nameof(Messages.Labo_Job_Create), nameof(Messages.Labo_Job_Reset), nameof(Messages.Labo_Job_Promote), nameof(Messages.Labo_Job_Snapshot),
            nameof(Messages.Labo_Job_Restore), nameof(Messages.Labo_Job_DeleteSnapshot), nameof(Messages.Labo_Job_Delete), nameof(Messages.Labo_Job_NightlyReset)
        }.Select(key => (new Regex("^" + Regex.Replace(Regex.Escape(Messages.ResourceManager.GetString(key, Languages.FrenchCulture) ?? key), @"\\\{(\d)\}", "(?<a$1>.+?)") + "$",
            RegexOptions.CultureInvariant | RegexOptions.Singleline, TimeSpan.FromMilliseconds(100)), key))]);

    /// <summary>
    ///     "Créer X" (title of a Lab job, one form for all tasks) looked up in the Lab texts and rewritten
    ///     in the current language (the log keeps the job title in French); any other name as is.
    /// </summary>
    public static string? LaboJobTitle(string? name)
    {
        if (string.IsNullOrEmpty(name) || name.IndexOf(' ', StringComparison.Ordinal) < 0)
            return name;
        foreach (var (pattern, key) in _LaboJobTitles.Value)
        {
            var match = pattern.Match(name);
            if (!match.Success)
                continue;
            var values = Enumerable.Range(0, 2).Select(i => (object)(match.Groups[$"a{i}"] is { Success: true } g ? g.Value : "")).ToArray();
            return string.Format(CultureInfo.CurrentCulture, Messages.ResourceManager.GetString(key, CultureInfo.CurrentUICulture) ?? key, values);
        }

        return name;
    }

    /// <summary>
    ///     Label of an entry: "Tool finished" for the end of a job (not a second "Tool started"), "Blocked role given" for a right
    ///     given or removed, otherwise that of its action.
    /// </summary>
    public static string EntryLabel(AuditEntryDto entry) =>
        IsJobEnd(entry) ? Messages.Audit_JobEnded
        : IsJobGesture(entry) ? Messages.Audit_JobGesture
        : RoleOf(entry) is { } role ? string.Format(_Culture, entry.Action == AuditActions.RightGrant ? Messages.Audit_Action_RightGrantRole : Messages.Audit_Action_RightRevokeRole, role)
        : FailedLabel(entry) ?? ActionLabel(entry);

    /// <summary>
    ///     Label of a refused or failed entry when the action has a separate one ("Creation token refused" instead of "set": the success
    ///     label would say the opposite); null if the entry succeeded or if the action has none.
    /// </summary>
    public static string? FailedLabel(AuditEntryDto entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return entry.Success ? null : Messages.ResourceManager.GetString("AuditFailed_Action_" + entry.Action, CultureInfo.CurrentCulture) is { Length: > 0 } label ? label : null;
    }

    /// <summary>
    ///     Name of the role of a right given or removed, read from the detail ("Bloqué sur tout", in an old entry "Bloqué (Bloque) sur All");
    ///     null for another action or a detail without a role.
    /// </summary>
    public static string? RoleOf(AuditEntryDto entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (entry.Action is not (AuditActions.RightGrant or AuditActions.RightRevoke) || entry.Details is not { Length: > 0 } details
            || details.IndexOf(" sur ", StringComparison.Ordinal) is not (> 0 and var at))
            return null;
        var role = details[..at].Trim();
        // Technical identifier in parentheses at the end (custom role, old entries): removed.
        if (role.EndsWith(')') && role.LastIndexOf(" (", StringComparison.Ordinal) is > 0 and var open)
            role = role[..open].TrimEnd();
        return role.Length > 0 ? role : null;
    }

    /// <summary>
    ///     Detail of a right given or removed, written to the log: "Bloqué sur tout", "Lecture infra sur Paris DC1", "Astreinte (astreinte-nuit)
    ///     sur le pool web"; the identifier of a custom role follows its name (the name can change, the identifier cannot).
    /// </summary>
    public static string RightDetails(string? roleName, string profile, bool builtIn, ScopeType scope, string? scopeLabel)
    {
        var role = roleName is null ? profile : builtIn ? roleName : $"{roleName} ({profile})";
        var where = scope switch
        {
            ScopeType.All => "tout",
            ScopeType.Labo => "le labo",
            ScopeType.Pool => $"le pool {scopeLabel}",
            ScopeType.Vm => $"la VM {scopeLabel}",
            ScopeType.Client => $"le client {scopeLabel}",
            ScopeType.Group => $"le groupe d'objets {scopeLabel}",
            _ => scopeLabel ?? ""
        };
        return $"{role} sur {where}";
    }

    private const string JobEndMark = " : fin du job, ";

    /// <summary>End entry of a job ("outil : fin du job, OK (…)", written by the job engine).</summary>
    public static bool IsJobEnd(AuditEntryDto entry) =>
        entry is { Action: AuditActions.RunTool, EntityType: AuditEntityTypes.Job, Details: { } details }
        && details.Contains(" : fin du job", StringComparison.Ordinal);

    /// <summary>State of a job read from its end entry (<see cref="IsJobEnd" />), for the badge of a job that is no longer kept.</summary>
    public static JobState JobEndState(AuditEntryDto end) => Status(end) switch
    {
        AuditEntryStatus.Error => JobState.Error,
        AuditEntryStatus.Warning => JobState.Warning,
        AuditEntryStatus.Interrupted => end.Details!.Contains(JobEndMark + "interrompu à la demande", StringComparison.Ordinal) ? JobState.Cancelled : JobState.Interrupted,
        _ => JobState.Ok
    };

    /// <summary>Launch entry of a job ("Tool started", OK status as long as the job runs): not the outcome of the operation, not an action.</summary>
    public static bool IsJobStart(AuditEntryDto entry) =>
        entry is { Action: AuditActions.RunTool, EntityType: AuditEntityTypes.Job } && !IsJobEnd(entry) && !IsJobGesture(entry);

    /// <summary>
    ///     Action performed on a running job (Skip, Continue anyway, answer to a manual action, retry…): its detail is an
    ///     <c>AuditText_Job_*</c> text, never that of the launch or the end.
    /// </summary>
    public static bool IsJobGesture(AuditEntryDto entry) =>
        entry is { Action: AuditActions.RunTool, EntityType: AuditEntityTypes.Job } && !IsJobEnd(entry)
        && entry.DetailParts?.Contains("\"AuditText_Job_", StringComparison.Ordinal) == true;

    /// <summary>The Proxmox task of this entry was stopped by "Skip" (an action of the operation carries its UPID): the step is skipped, not failed.</summary>
    public static bool PassedTask(IEnumerable<AuditEntryDto> entries, AuditEntryDto task) => PassGestureOf(entries, task) is not null;

    /// <summary>"Skip" action that stopped the task of this entry, or null: its time dates the interruption.</summary>
    public static AuditEntryDto? PassGestureOf(IEnumerable<AuditEntryDto> entries, AuditEntryDto task) =>
        string.IsNullOrEmpty(task.Upid)
            ? null
            : entries.FirstOrDefault(g => IsJobGesture(g) && g.DetailParts!.Contains("AuditText_Job_Pass", StringComparison.Ordinal)
                                          && g.DetailParts.Contains(task.Upid, StringComparison.Ordinal));

    /// <summary>Tint of the action (that of the former badges: creation and start in green, deletion and forced stop in red…).</summary>
    public static AuditTone ActionTone(string action) => action switch
    {
        AuditActions.Create or AuditActions.SnapshotCreate or AuditActions.Backup or AuditActions.HaAdd or AuditActions.Start or AuditActions.Resume
            or AuditActions.ClientCreate or AuditActions.ClientActivate or AuditActions.ClientDeploy or AuditActions.UserCreate
            or AuditActions.VmCreate or AuditActions.CephPoolCreate or AuditActions.CephMdsCreate or AuditActions.CephFsCreate
            or AuditActions.CephCrushRuleCreate => AuditTone.Success,
        AuditActions.Delete or AuditActions.SnapshotDelete or AuditActions.HaRemove or AuditActions.Stop or AuditActions.Reset or AuditActions.AccessDenied
            or AuditActions.StopTask or AuditActions.Destroy or AuditActions.ClientDestroy or AuditActions.UserDelete or AuditActions.GroupDelete
            or AuditActions.RoleDelete or AuditActions.Restore or AuditActions.IsoDelete or AuditActions.PbsGroupDelete
            or AuditActions.PbsSnapshotDelete => AuditTone.Danger,
        AuditActions.SnapshotRollback or AuditActions.Arm or AuditActions.TokenArmingGrant or AuditActions.Shutdown or AuditActions.Reboot or AuditActions.Migrate
            or AuditActions.Relocate
            or AuditActions.NodeReboot or AuditActions.NodeShutdown or AuditActions.NodeUpgrade or AuditActions.CephFlag or AuditActions.CephPg or AuditActions.CephPool or AuditActions.CephScrub or AuditActions.CephRepair or AuditActions.CephSetup or AuditActions.CephOsd or AuditActions.CephAlign or AuditActions.CephDaemonsRestart or AuditActions.CephCrash or AuditActions.CephEvents
            or AuditActions.NodeHaMaintenance or AuditActions.Sdn or AuditActions.NetworkAlign or AuditActions.NicPinning
            or AuditActions.HaPolicy or AuditActions.HaRule or AuditActions.BackupJob or AuditActions.ClusterOptions => AuditTone.Warning,
        _ => AuditTone.Info
    };

    /// <summary>Label of an entry's origin: screen, API/MCP key, MCP or system.</summary>
    public static string OriginLabel(string? origin) => origin switch
    {
        AuditOrigins.Token => Entities.Localization.Text.T("Clé API/MCP"),
        AuditOrigins.Mcp => Entities.Localization.Text.T("MCP"),
        AuditOrigins.System => Entities.Localization.Text.T("Système"),
        _ => Entities.Localization.Text.T("Écran")
    };

    /// <summary>Icon of an entry's origin.</summary>
    public static string OriginIcon(string? origin) => origin switch
    {
        AuditOrigins.Token => "bi-key",
        AuditOrigins.Mcp => "bi-robot",
        AuditOrigins.System => "bi-gear",
        _ => "bi-window"
    };

    /// <summary>Bootstrap icon of the entity type (Type column: the icon alone, the label as a tooltip).</summary>
    public static string EntityIcon(string entityType) => entityType switch
    {
        AuditEntityTypes.VirtualMachine => "bi-hdd-stack",
        AuditEntityTypes.Container => "bi-box",
        AuditEntityTypes.Datacenter => "bi-buildings",
        AuditEntityTypes.Task => "bi-list-task",
        AuditEntityTypes.Security => "bi-shield-lock",
        AuditEntityTypes.PbsServer => "bi-archive",
        AuditEntityTypes.Node => "bi-hdd-rack",
        AuditEntityTypes.Job => "bi-diagram-3",
        AuditEntityTypes.User => "bi-person",
        AuditEntityTypes.Group => "bi-people",
        AuditEntityTypes.LaboEnvironment => "bi-eyedropper",
        AuditEntityTypes.Setting => "bi-toggles",
        AuditEntityTypes.Integration => "bi-plug",
        AuditEntityTypes.Probe => "bi-heart-pulse",
        AuditEntityTypes.Dashboard => "bi-grid-1x2",
        AuditEntityTypes.Role => "bi-person-lock",
        AuditEntityTypes.Client => "bi-person-vcard",
        AuditEntityTypes.ClientCatalog => "bi-journal-code",
        AuditEntityTypes.Network => "bi-diagram-2",
        AuditEntityTypes.HealthAlert => "bi-heart-pulse",
        AuditEntityTypes.VulnerabilityMute => "bi-volume-mute",
        AuditEntityTypes.LogAlert => "bi-journal-text",
        AuditEntityTypes.Partner => "bi-people",
        AuditEntityTypes.ObjectGroup => "bi-collection",
        AuditEntityTypes.AppTemplate => "bi-box-seam",
        _ => "bi-question-circle"
    };

    /// <summary>French label of the entity type (tooltip of the Type column, choices of the Type filter); the technical name if it is unknown.</summary>
    public static string EntityLabel(string entityType) => entityType switch
    {
        AuditEntityTypes.VirtualMachine => Messages.Audit_EntityType_VirtualMachine,
        AuditEntityTypes.Container => Messages.Audit_EntityType_Container,
        AuditEntityTypes.Datacenter => Messages.Audit_EntityType_Datacenter,
        AuditEntityTypes.Task => Messages.Audit_EntityType_Task,
        AuditEntityTypes.Security => Messages.Audit_EntityType_Security,
        AuditEntityTypes.PbsServer => Messages.Audit_EntityType_PbsServer,
        AuditEntityTypes.Node => Messages.Audit_EntityType_Node,
        AuditEntityTypes.Job => Messages.Audit_EntityType_Job,
        AuditEntityTypes.User => Messages.Audit_EntityType_User,
        AuditEntityTypes.Group => Messages.Audit_EntityType_Group,
        AuditEntityTypes.LaboEnvironment => Messages.Audit_EntityType_LaboEnvironment,
        AuditEntityTypes.Setting => Messages.Audit_EntityType_Setting,
        AuditEntityTypes.Integration => Messages.Audit_EntityType_Integration,
        AuditEntityTypes.Probe => Messages.Audit_EntityType_Probe,
        AuditEntityTypes.Dashboard => Messages.Audit_EntityType_Dashboard,
        AuditEntityTypes.Role => Messages.Audit_EntityType_Role,
        AuditEntityTypes.Client => Messages.Audit_EntityType_Client,
        AuditEntityTypes.ClientCatalog => Messages.Audit_EntityType_ClientCatalog,
        AuditEntityTypes.Network => Messages.Audit_EntityType_Network,
        AuditEntityTypes.HealthAlert => Messages.Audit_EntityType_HealthAlert,
        AuditEntityTypes.VulnerabilityMute => Messages.Audit_EntityType_VulnerabilityMute,
        AuditEntityTypes.LogAlert => Messages.Audit_EntityType_LogAlert,
        AuditEntityTypes.Partner => Messages.Audit_EntityType_Partner,
        AuditEntityTypes.ObjectGroup => Messages.Audit_EntityType_ObjectGroup,
        AuditEntityTypes.AppTemplate => Messages.Audit_EntityType_AppTemplate,
        _ => entityType
    };

    /// <summary>
    ///     Duration of the action: "—" when its task is still running or it was not measured, "350 ms" below one second, then "48 s",
    ///     "2 min", "1h05".
    /// </summary>
    public static string Duration(long milliseconds, bool running = false)
    {
        if (running || milliseconds <= 0)
            return "—";
        if (milliseconds < 1000)
            return string.Create(CultureInfo.InvariantCulture, $"{milliseconds} ms");
        var start = DateTimeOffset.UnixEpoch;
        return JobRules.Elapsed(start, start.AddMilliseconds(milliseconds), start);
    }

    /// <summary>Exact duration in the detail: "65,012 ms".</summary>
    public static string ExactDuration(long milliseconds) => string.Create(_Culture, $"{milliseconds:N0} ms");

    /// <summary>
    ///     Log rows: the "Tool started" entries of the same job under the same correlation (launch, subtasks, end) grouped into
    ///     one row, in place of the most recent one (the end, with its duration); all remain in <see cref="AuditRow.Grouped" /> (detail).
    /// </summary>
    public static IReadOnlyList<AuditRow> Rows(IReadOnlyList<AuditEntryDto> entries, bool groupLogsReads = false)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var groups = entries.Where(IsJobLine).GroupBy(e => (e.EntityId, e.CorrelationId)).ToDictionary(g => g.Key, g => g.ToList());
        var reads = groupLogsReads ? entries.Where(e => AuditLogsRead.IsRead(e.CorrelationId)).GroupBy(e => (e.CorrelationId, e.UserId)).ToDictionary(g => g.Key, g => g.ToList()) : [];
        var rows = new List<AuditRow>();
        foreach (var entry in entries)
        {
            if (groupLogsReads && AuditLogsRead.IsRead(entry.CorrelationId))
            {
                // One read of the Logs page: one row, in place of the most recent entry; old ones without an identifier stay on their own.
                if (reads[(entry.CorrelationId, entry.UserId)] is var read && ReferenceEquals(read[0], entry))
                    rows.Add(new AuditRow(entry, read) { LogsRead = AuditLogsRead.Summarize(read) });
            }
            else if (!IsJobLine(entry))
                rows.Add(new AuditRow(entry, [entry]));
            else if (groups[(entry.EntityId, entry.CorrelationId)] is var group && ReferenceEquals(group[0], entry))
                rows.Add(new AuditRow(entry, group));
        }

        return rows;
    }

    private static bool IsJobLine(AuditEntryDto entry) =>
        entry is { Action: AuditActions.RunTool, EntityType: AuditEntityTypes.Job, CorrelationId: not null };

    /// <summary>Start of a correlation ID ("7f3a2b91" for a GUID), the whole string if it is short.</summary>
    public static string ShortCorrelation(string correlation) =>
        correlation.Length <= ShortCorrelationLength ? correlation : correlation[..ShortCorrelationLength];

    /// <summary>
    ///     Counter in the list footer: "100 / 482" (loaded entries / entries that pass the filters), "100 / 10,000+" beyond the
    ///     count limit, only the loaded entries when the total is unknown.
    /// </summary>
    public static string Counter(int loaded, long? total, bool capped)
    {
        var shown = loaded.ToString("N0", _Culture);
        if (total is not { } count)
            return shown;
        return string.Create(_Culture, $"{shown} / {count:N0}{(capped ? "+" : "")}");
    }

    /// <summary>
    ///     Counter in displayed rows (<paramref name="rows" />), the grouped entries of a job counted once: "3 / 3" for 4 entries
    ///     of which 2 belong to the same job, the total reduced accordingly.
    /// </summary>
    public static string Counter(int loaded, int rows, long? total, bool capped) =>
        Counter(rows, total is { } count ? Math.Max(rows, count - Math.Max(0, loaded - rows)) : null, capped);

    /// <summary>
    ///     Time the Proxmox task of the entry ended, or the time of the entry without one. Its duration runs from the start written in the UPID, not
    ///     from the entry: a failure may be written once the task is over (last try of a migration), its end is then before the entry.
    /// </summary>
    public static DateTimeOffset EndOf(AuditEntryDto entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (TaskOf(entry) is null)
            return entry.Timestamp;
        var parts = entry.Upid!.Split(':');
        var end = long.TryParse(parts[parts.Length >= 10 ? 5 : 4], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var start) && start is > 0 and <= uint.MaxValue
            ? DateTimeOffset.FromUnixTimeSeconds(start).AddMilliseconds(entry.DurationMs)
            : entry.Timestamp.AddMilliseconds(entry.DurationMs);
        // Outcome known: the duration is that of the task, its end is exact. Otherwise it is that of the call, over when the entry was written.
        var known = entry.DurationMs > 0 && entry.TaskStatus is { Length: > 0 } status && status != "Running";
        return known || end > entry.Timestamp ? end : entry.Timestamp;
    }

    /// <summary>
    ///     Time the action of the entry was launched: its own, or the start of its task when it was written once that task was over
    ///     (<see cref="EndOf" />).
    /// </summary>
    public static DateTimeOffset LaunchOf(AuditEntryDto entry) => EndOf(entry) is var end && end < entry.Timestamp ? end.AddMilliseconds(-entry.DurationMs) : entry.Timestamp;

    /// <summary>
    ///     Proxmox (or PBS) task of the entry, to open its log: node, type and target read from the UPID
    ///     ("UPID:{node}:{pid}:{pstart}:{start}:{type}:{id}:{user}:", one more field for PBS); null without a readable UPID or a
    ///     datacenter.
    /// </summary>
    public static TaskDto? TaskOf(AuditEntryDto entry)
    {
        if (string.IsNullOrWhiteSpace(entry.Upid) || string.IsNullOrWhiteSpace(entry.DatacenterId) || !entry.Upid.StartsWith("UPID:", StringComparison.Ordinal))
            return null;
        var parts = entry.Upid.Split(':');
        if (parts.Length < 8 || string.IsNullOrEmpty(parts[1]))
            return null;

        var pbs = parts.Length >= 10 || entry.EntityType == AuditEntityTypes.PbsServer;
        var offset = parts.Length >= 10 ? 1 : 0;
        var status = Status(entry);
        return new TaskDto
        {
            Upid = entry.Upid,
            DatacenterId = entry.DatacenterId,
            DatacenterName = entry.DatacenterName ?? entry.DatacenterId,
            Node = parts[1],
            EndpointKind = pbs ? EndpointKind.Pbs : EndpointKind.Pve,
            Type = parts[5 + offset],
            TargetId = string.IsNullOrEmpty(parts[6 + offset]) ? null : parts[6 + offset],
            ProxmoxUser = parts[7 + offset],
            RequestedBy = entry.UserEmail,
            // Title in French ("Redémarrage — web-01"), never the technical code of the action; the operation number follows the task.
            Description = entry.EntityName is null ? ActionLabel(entry.Action) : string.Format(CultureInfo.CurrentCulture, Messages.Task_Power, ActionLabel(entry.Action), entry.EntityName),
            OperationNumber = entry.OperationNumber,
            StartedAt = entry.Timestamp,
            State = status switch
            {
                AuditEntryStatus.Running => TaskState.Running,
                AuditEntryStatus.Warning or AuditEntryStatus.Interrupted => TaskState.Warning,
                AuditEntryStatus.Error => TaskState.Error,
                _ => TaskState.Ok
            },
            ExitStatus = status == AuditEntryStatus.Running ? null : entry.TaskStatus
        };
    }
}
