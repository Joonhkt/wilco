using System.Text.Json;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     What an action asks to be signed with the passkey: the actions (object + function codes of docs/numeros.md), the
///     targeted objects ("qemu/104"), the number of operations. The scope is this action and nothing else; the connector checks it.
/// </summary>
public sealed record PasskeyPlan(IReadOnlyList<string> Gestures, IReadOnlyList<string> Targets, int Count)
{
    /// <summary>Power of a VM or a container (Start 11, Shut down 12, Restart 13, Force stop 14, Reset 15, Suspend 16, Resume 17).</summary>
    public static PasskeyPlan ForPower(PowerAction action, GuestType type, int vmId) => ForPower(action, [(type, vmId)]);

    /// <summary>Power of several guests (bulk action): one action, each guest targeted, as many operations as guests.</summary>
    public static PasskeyPlan ForPower(PowerAction action, IReadOnlyList<(GuestType Type, int VmId)> guests)
    {
        var audit = action switch
        {
            PowerAction.Start => AuditActions.Start,
            PowerAction.Shutdown => AuditActions.Shutdown,
            PowerAction.Stop => AuditActions.Stop,
            PowerAction.Reboot => AuditActions.Reboot,
            PowerAction.Reset => AuditActions.Reset,
            PowerAction.Suspend => AuditActions.Suspend,
            _ => AuditActions.Resume
        };
        var gestures = guests.Select(g => OperationCodes.ForAudit(audit, g.Type == GuestType.Lxc ? AuditEntityTypes.Container : AuditEntityTypes.VirtualMachine))
            .OfType<OperationCode>().Select(c => c.ToString()).Distinct(StringComparer.Ordinal).ToList();
        var targets = guests.Select(g => $"{(g.Type == GuestType.Lxc ? "lxc" : "qemu")}/{g.VmId}").Distinct(StringComparer.Ordinal).ToList();
        return new PasskeyPlan(gestures, targets, Math.Max(1, guests.Count));
    }

    /// <summary>
    ///     Free command in a VM or a container: the guest's action, the target <c>commande/&lt;empreinte&gt;</c> of this exact
    ///     command (<see cref="GuestCommandRules.Fingerprint" />) and the targeted guest (one VM per command), one operation; the connector
    ///     refuses any other command and any other VM.
    /// </summary>
    public static PasskeyPlan ForGuestCommand(GuestType type, int vmId, string command) =>
        new([.. OperationCodes.ForAudit(AuditActions.GuestCommand, type == GuestType.Lxc ? AuditEntityTypes.Container : AuditEntityTypes.VirtualMachine)
            is { } code ? [code.ToString()] : Array.Empty<string>()],
            [GuestCommandRules.FingerprintTargetPrefix + GuestCommandRules.Fingerprint(command), GuestTarget(type, vmId)], 1);

    /// <summary>
    ///     Installation of an application template (stepped "guest-run" job): the tool's action, the target <c>commande/&lt;empreinte&gt;</c>
    ///     of each exact command of the plan and the VM, one operation (the job); the connector refuses any other command and any other VM.
    /// </summary>
    public static PasskeyPlan ForAppInstall(int vmId, IEnumerable<string> commands) =>
        ForTool(ToolIds.AppInstall,
            [.. commands.Select(c => GuestCommandRules.FingerprintTargetPrefix + GuestCommandRules.Fingerprint(c)), GuestTarget(GuestType.Qemu, vmId)]);

    /// <summary>Object of a guest in a Proxmox path ("qemu/104", "lxc/201").</summary>
    public static string GuestTarget(GuestType type, int vmId) => $"{(type == GuestType.Lxc ? "lxc" : "qemu")}/{vmId}";

    /// <summary>Node in a Proxmox path ("nodes/pve1").</summary>
    public static string NodeTarget(string node) => $"nodes/{node}";

    /// <summary>Storage in a Proxmox path ("storage/local").</summary>
    public static string StorageTarget(string storage) => $"storage/{storage}";

    /// <summary>HA resource of a guest in a Proxmox path ("resources/vm:104").</summary>
    public static string HaTarget(GuestType type, int vmId) => $"resources/{(type == GuestType.Lxc ? "ct" : "vm")}:{vmId}";

    /// <summary>
    ///     Delete VMs or containers (critical action): the tool's code, each named guest and each storage whose file
    ///     backups go away with it; never the whole datacenter (the connector refuses a deletion without a target).
    ///     <paramref name="lockedOn" />: nodes of the guests still locked, whose key unlocks them first.
    /// </summary>
    public static PasskeyPlan ForGuestDelete(IEnumerable<(GuestType Type, int VmId)> guests, IEnumerable<string>? backupStorages = null, IEnumerable<string>? lockedOn = null) =>
        ForTool(ToolIds.GuestDelete,
            [.. guests.Select(g => GuestTarget(g.Type, g.VmId)), .. (backupStorages ?? []).Select(StorageTarget), .. (lockedOn ?? []).Select(NodeTarget)]);

    /// <summary>Note or protection of a backup: its storage, the only object in its path.</summary>
    public static PasskeyPlan ForBackupVolumeEdit(string storage) => ForAudit(AuditActions.BackupVolumeEdit, targets: [StorageTarget(storage)]);

    /// <summary>
    ///     Options of a container: a feature that only root can write goes first, by a command of the node, then the other options in a
    ///     second operation.
    /// </summary>
    public static PasskeyPlan ForContainerOptions(int vmId, string node, IReadOnlyDictionary<string, string> raw, UpdateContainerOptionsRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var plan = ForGuest(GuestType.Lxc, vmId, AuditActions.ContainerOptions);
        return ContainerOptionsRules.NeedsRoot(raw, request.Features)
            ? plan with { Targets = [.. plan.Targets, NodeTarget(node)], Count = Math.Clamp(ContainerOptionsRules.Changes(raw, request).Count, 1, 2) }
            : plan;
    }

    /// <summary>
    ///     Cloud-init: the save, then the restart. Free user-data adds commands of the node (file written or removed) and the "cicustom" line, each
    ///     an operation of its own; <paramref name="previous" />: storage of the file already there.
    /// </summary>
    public static PasskeyPlan ForCloudInit(int vmId, string node, CloudInitUpdateRequest request, string? previous)
    {
        ArgumentNullException.ThrowIfNull(request);
        var plan = ForGuest(GuestType.Qemu, vmId, AuditActions.CloudInit) with { Count = request.Reboot ? 2 : 1 };
        if (request.UserData is not { } userData)
            return plan;
        var moved = userData.Length > 0 && previous is not null && previous != request.UserDataStorage;
        return plan with { Targets = [.. plan.Targets, NodeTarget(node)], Count = plan.Count + (moved ? 3 : 2) };
    }

    /// <summary>
    ///     "Complete" a cloud template: the agent has its own number, the drive and the console that of the template. Both missing: written in one
    ///     call, which no number allows as a whole; the connector refuses it before anything is changed.
    /// </summary>
    public static PasskeyPlan ForCloudTemplateFix(CloudTemplateDto template)
    {
        ArgumentNullException.ThrowIfNull(template);
        OperationCode?[] codes =
        [
            template.CloudInitDrive && (template.Windows || template.SerialConsole) ? null : OperationCodes.ForTool(ToolIds.CloudModel),
            template.Agent ? null : OperationCodes.ForAudit(AuditActions.SetAgent, AuditEntityTypes.VirtualMachine)
        ];
        return ForCodes(codes.OfType<OperationCode>()) with { Targets = [GuestTarget(GuestType.Qemu, template.VmId)] };
    }

    /// <summary>Reclaim the RAM of VMs: each one, and its node, whose key empties the cache. Too many to be named: the whole datacenter.</summary>
    public static PasskeyPlan ForRamReclaim(IEnumerable<(int VmId, string Node)> vms)
    {
        var list = vms.ToList();
        var plan = ForTool(ToolIds.RamReclaim, [.. list.Select(v => GuestTarget(GuestType.Qemu, v.VmId)), .. list.Select(v => NodeTarget(v.Node))]);
        return plan.Targets.Count > MaxTargets ? plan with { Targets = [] } : plan;
    }

    /// <summary>Stop of a running task, on its node.</summary>
    public static PasskeyPlan ForTaskStop(TaskDto task)
    {
        ArgumentNullException.ThrowIfNull(task);
        return ForCode(OperationCodes.ForStopTask(task.Type, task.TargetId, task.EndpointKind), [NodeTarget(task.Node)]);
    }

    /// <summary>"Sync with another PBS", for one of the two servers: account, old token, token and its two rights on the source, remote and job on the other.</summary>
    public static PasskeyPlan ForPbsSyncPair(bool source) => ForAudit(AuditActions.PbsSyncPair, count: source ? 5 : 2, kind: EndpointKind.Pbs);

    /// <summary>PBS backups that leave with their VM, signed for the PBS: each one is an operation of its own there.</summary>
    public static PasskeyPlan ForPbsBackups(int count) => ForAudit(AuditActions.PbsSnapshotDelete, count: count, kind: EndpointKind.Pbs);

    /// <summary>Maintenance of a node, launched now or at its time.</summary>
    public static PasskeyPlan ForMaintenance() => ForCodes([OperationCodes.MaintenanceNow, OperationCodes.MaintenanceScheduled]);

    /// <summary>
    ///     Runs of a schedule (Scheduler) signed in advance: the scheduler job, the maintenances and the other jobs that its actions
    ///     (<paramref name="steps" />) launch; targets read again at the appointed time (none bounded here). The runs are only counted behind a connector outside
    ///     the stack.
    /// </summary>
    public static PasskeyPlan ForActionPlanRuns(IEnumerable<ActionStepKind> steps) =>
        new([.. new[] { OperationCodes.ForTool(ToolIds.ActionPlanner), OperationCodes.MaintenanceScheduled, OperationCodes.MaintenanceNow }
            .Concat(steps.SelectMany(JobsOf)).Select(c => c.ToString()).Distinct(StringComparer.Ordinal)], [], ScheduledRuns);

    /// <summary>Jobs of their own that an action of a schedule launches; the others write under the number of the scheduler.</summary>
    private static IEnumerable<OperationCode> JobsOf(ActionStepKind step) => step switch
    {
        ActionStepKind.PackagesUpdate => [new OperationCode(OperationObjects.Vm, 81), new OperationCode(OperationObjects.Lxc, 81)],
        ActionStepKind.MoveDisks => [OperationCodes.ForTool(ToolIds.DiskMove)],
        ActionStepKind.NodeCertificate or ActionStepKind.ClusterCertificates => [OperationCodes.ForTool(ToolIds.ClusterCertificates)],
        ActionStepKind.NodeFirmware => [OperationCodes.FirmwareUpdate],
        ActionStepKind.ClusterShutdown or ActionStepKind.ClusterStart => [OperationCodes.ForTool(ToolIds.ClusterPower)],
        ActionStepKind.ClusterRebalance => [OperationCodes.ForTool(ToolIds.Rebalance)],
        ActionStepKind.NodeSshScript or ActionStepKind.ClusterSshScript or ActionStepKind.PbsSshScript => [OperationCodes.ForTool(ToolIds.ClusterNodeScripts)],
        ActionStepKind.CephAlign => [OperationCodes.ForTool(ToolIds.CephAlign)],
        ActionStepKind.PbsUpdate => [OperationCodes.ForTool(ToolIds.PbsUpgrade)],
        ActionStepKind.PbsVerifyGroups => [OperationCodes.ForTool(ToolIds.PbsGroups)],
        _ when PlanTargetRules.DockerAction(step) is not null => [OperationCodes.ForTool(ToolIds.Docker)],
        _ => []
    };

    /// <summary>Maximum runs of a signed schedule (the duration of the scope bounds it too).</summary>
    public const int ScheduledRuns = 100;

    /// <summary>Maximum number of objects that a signature names.</summary>
    public const int MaxTargets = 100;

    /// <summary>Remove a node from the cluster (critical action): the tool's code, bounded to what the plan changes (<see cref="NodeRemovalRules.Targets" />).</summary>
    public static PasskeyPlan ForNodeRemove(NodeRemovalPlanDto plan) => ForTool(ToolIds.NodeRemove, plan.Targets);

    /// <summary>Conversion of a container: the original, and its node, where the converted copy is created.</summary>
    public static PasskeyPlan ForContainerConvert(int vmId, string node) =>
        ForTool(ToolIds.ContainerConvert, [GuestTarget(GuestType.Lxc, vmId), NodeTarget(node)]);

    /// <summary>System type of several VMs: each one named, a restart needs it. Too many to be named: the whole datacenter, whose restarts are refused.</summary>
    public static PasskeyPlan ForOsType(IReadOnlyCollection<int> vmIds) =>
        ForGuestsTool(ToolIds.OsType, vmIds.Count > MaxTargets ? [] : vmIds.Select(id => (GuestType.Qemu, id)));

    /// <summary>
    ///     Ready template: the VM turned into a template on the spot is named; one that the job creates is covered without it.
    ///     <paramref name="undo" />: the copy of a failed preparation, deleted.
    /// </summary>
    public static PasskeyPlan ForReadyTemplate(int? inPlace, int? undo = null) => undo is { } copy
        ? ForGuestDelete([(GuestType.Qemu, copy)])
        : ForTool(ToolIds.ReadyTemplate, inPlace is { } vmId ? [GuestTarget(GuestType.Qemu, vmId)] : null);

    /// <summary>
    ///     Actions whose write to Proxmox does not carry the guest in its path (vzdump, restore, HA, resource group, deletion
    ///     with its backups): their scope is not bounded to the guests, otherwise the connector would refuse the write.
    /// </summary>
    private static readonly HashSet<string> _PathlessAudits = new(StringComparer.Ordinal)
    {
        AuditActions.Backup, AuditActions.Restore, AuditActions.BackupFileRestore, AuditActions.BackupDelete, AuditActions.HaAdd,
        AuditActions.HaUpdate, AuditActions.HaRemove, AuditActions.GuestPool, AuditActions.Clone, AuditActions.VmCreate,
        AuditActions.GuestCommand, AuditActions.GuestPassword, AuditActions.GuestPackages, AuditActions.GuestDefenderOn, AuditActions.GuestDefenderOff,
        AuditActions.GuestUnlock, AuditActions.AiCommand
    };

    /// <summary>Jobs whose writes do not carry the guest in their path (same reason as <see cref="_PathlessAudits" />).</summary>
    private static readonly HashSet<string> _PathlessTools = new(StringComparer.Ordinal) { ToolIds.BulkHa, ToolIds.GuestRestore, ToolIds.Clone, ToolIds.NewVm, ToolIds.NewLxc };

    /// <summary>
    ///     One or several direct actions (each is an operation with its own no.: audit + object). Empty targets cover the whole
    ///     datacenter; the number is that of the operations (at least one per action).
    /// </summary>
    public static PasskeyPlan ForAudits(IEnumerable<string> audits, string? entityType = null, IEnumerable<string>? targets = null, int? count = null,
        EndpointKind kind = EndpointKind.Pve)
    {
        var list = audits.ToList();
        // "Unlock" is a command on the node: its number is the same for a VM and a container.
        var gestures = list.Select(a => OperationCodes.ForAudit(a, a == AuditActions.GuestUnlock ? null : entityType, kind)).OfType<OperationCode>().Select(c => c.ToString())
            .Distinct(StringComparer.Ordinal).ToList();
        var pathless = list.Any(_PathlessAudits.Contains);
        var objects = pathless ? [] : (targets ?? []).Distinct(StringComparer.Ordinal).ToList();
        return new PasskeyPlan(gestures, objects, Math.Max(count ?? list.Count, 1));
    }

    /// <summary>An action whose code is known in advance (stopping a task, action specific to a tool).</summary>
    public static PasskeyPlan ForCode(OperationCode code, IEnumerable<string>? targets = null, int count = 1) =>
        new([code.ToString()], [.. (targets ?? []).Distinct(StringComparer.Ordinal)], Math.Max(count, 1));

    /// <summary>Actions whose codes are known in advance, the window performs one (or <paramref name="count" />): maintenance, firmware.</summary>
    public static PasskeyPlan ForCodes(IEnumerable<OperationCode> codes, int count = 1) =>
        new([.. codes.Select(c => c.ToString()).Distinct(StringComparer.Ordinal)], [], Math.Max(count, 1));

    /// <summary>
    ///     Window of a node's IPMI: its card, its power, its firmwares; <paramref name="drain" />: VMs still run on the node, updating its firmwares empties it
    ///     first, which is a maintenance.
    /// </summary>
    public static PasskeyPlan ForNodeHardware(bool drain)
    {
        var plan = ForAudits([AuditActions.NodeManagementCard, AuditActions.NodeManagementCardTest, AuditActions.NodeFirmwareUpdate, AuditActions.NodePowerOn,
            AuditActions.NodePowerCycle, AuditActions.NodeIpmiCertificate], count: 3);
        return drain ? plan with { Gestures = [.. plan.Gestures, OperationCodes.MaintenanceNow.ToString()] } : plan;
    }

    /// <summary>
    ///     Script of the nodes: the job that updates it also removes the subscription banner, both are signed. The job has the number of the hosts on a
    ///     backup server too.
    /// </summary>
    public static PasskeyPlan ForNodeScripts() => ForAudits([AuditActions.NodeSshScript, AuditActions.SubscriptionNag], count: 1);

    /// <summary>One direct action on each of these nodes, all named; a PBS is signed for itself, it has no node.</summary>
    public static PasskeyPlan ForNodes(string audit, IReadOnlyCollection<string> nodes, EndpointKind kind) =>
        ForAudit(audit, targets: kind == EndpointKind.Pbs ? null : nodes.Select(NodeTarget), count: nodes.Count, kind: kind);

    /// <summary>Scheduled job of a PBS run now: a prune, a verification, a sync or a garbage collection.</summary>
    public static PasskeyPlan ForPbsJob(string type) => ForAudit(PbsConfigRules.Kind(type) switch
    {
        PbsJobKind.Prune => AuditActions.PbsPrune,
        PbsJobKind.Verify => AuditActions.PbsVerify,
        PbsJobKind.Sync => AuditActions.PbsSyncRun,
        _ => AuditActions.PbsGarbageCollect
    }, kind: EndpointKind.Pbs);

    /// <summary>Job on a lab environment (clean state, snapshot, deletion): each of its VMs is named.</summary>
    public static PasskeyPlan ForLabo(OperationCode code, LaboEnvironmentDto env) => ForCode(code, env.Vms.Select(v => GuestTarget(GuestType.Qemu, v.VmId)));

    /// <summary>Extension of a lab environment: the new date is written in the notes of each VM.</summary>
    public static PasskeyPlan ForLaboExtension(LaboEnvironmentDto env) =>
        ForLabo(OperationCodes.LaboGestures.Configure, env) with { Count = Math.Max(1, env.Vms.Count) };

    /// <summary>Power of a lab environment, sent to each of its VMs.</summary>
    public static PasskeyPlan ForLaboPower(LaboPowerAction action, LaboEnvironmentDto env) => ForPower(action switch
    {
        LaboPowerAction.Start => PowerAction.Start,
        LaboPowerAction.Shutdown => PowerAction.Shutdown,
        LaboPowerAction.Reboot => PowerAction.Reboot,
        _ => PowerAction.Stop
    }, [.. env.Vms.Select(v => (GuestType.Qemu, v.VmId))]);

    /// <summary>
    ///     Big button of a client: "Start all", "Shut down all"… is sent to each of its VMs, all named; null while they cannot be read, the
    ///     server refuses it too. A relaunch goes through Semaphore.
    /// </summary>
    public static PasskeyPlan? ForClientAction(ClientActionKind action, IReadOnlyCollection<ClientVmDto> vms) =>
        !ClientOperatorRules.IsSequence(action) ? ForAudit(AuditActions.ClientRun)
        : vms.Count == 0 ? null
        : ForAudit(AuditActions.ClientOperation, targets: vms.Select(v => GuestTarget(v.Type, v.VmId)), count: vms.Count);

    /// <summary>A direct action (see <see cref="ForAudits" />).</summary>
    public static PasskeyPlan ForAudit(string audit, string? entityType = null, IEnumerable<string>? targets = null, int count = 1, EndpointKind kind = EndpointKind.Pve) =>
        ForAudits([audit], entityType, targets, count, kind);

    /// <summary>
    ///     A job of a tool (<see cref="ToolIds" />): the job has a single no., which its steps reuse, hence a single action (the tool's code)
    ///     and a single operation, whatever the number of guests or nodes affected.
    /// </summary>
    public static PasskeyPlan ForTool(string tool, IEnumerable<string>? targets = null, EndpointKind kind = EndpointKind.Pve)
    {
        var objects = _PathlessTools.Contains(tool) ? [] : (targets ?? []).Distinct(StringComparer.Ordinal).ToList();
        return new PasskeyPlan([OperationCodes.ForTool(tool, kind).ToString()], objects, 1);
    }

    /// <summary>Direct actions on a guest (VM or container): one signed action per action, bounded to this guest.</summary>
    public static PasskeyPlan ForGuest(GuestType type, int vmId, params string[] audits) =>
        ForAudits(audits, type == GuestType.Lxc ? AuditEntityTypes.Container : AuditEntityTypes.VirtualMachine, [GuestTarget(type, vmId)]);

    /// <summary>File of a backup put back in its guest: one signature for the file it reads and for what it writes in this guest.</summary>
    public static PasskeyPlan ForBackupFileRestore(GuestType type, int vmId, string volume, string path) =>
        ForGuest(type, vmId, AuditActions.BackupFileRestore) with
        {
            Targets = [GuestTarget(type, vmId), BackupFileRules.SignedTarget(volume, BackupFileRules.Encode(path))]
        };

    /// <summary>
    ///     Restore over a guest: started at once it is a direct action, behind a stop or in the queue it becomes a job, whose no. is that of its
    ///     tool. A container has a different code for each: both are signed, for one operation.
    /// </summary>
    public static PasskeyPlan ForRestore(GuestType type, int vmId)
    {
        var direct = ForGuest(type, vmId, AuditActions.Restore);
        return direct with { Gestures = [.. direct.Gestures.Union(ForTool(ToolIds.GuestRestore).Gestures, StringComparer.Ordinal)] };
    }

    /// <summary>Only one of these direct actions on a guest (the window performs one depending on the choice): just one more action, one operation.</summary>
    public static PasskeyPlan ForGuestAny(GuestType type, int vmId, params string[] audits) =>
        ForAudits(audits, type == GuestType.Lxc ? AuditEntityTypes.Container : AuditEntityTypes.VirtualMachine, [GuestTarget(type, vmId)], 1);

    /// <summary>Job of a tool on several guests: one action (the tool's code), each guest targeted.</summary>
    public static PasskeyPlan ForGuestsTool(string tool, IEnumerable<(GuestType Type, int VmId)> guests) =>
        ForTool(tool, guests.Select(g => GuestTarget(g.Type, g.VmId)));

    /// <summary>
    ///     Move of guests: those that HA drives are named with their HA resource too, "Skip" sends them back through it. Too many to be named: the
    ///     guests alone.
    /// </summary>
    public PasskeyPlan WithHa(IEnumerable<GuestSummary> guests)
    {
        List<string> targets = [.. Targets.Union(guests.Where(HaEvacuationRules.Managed).Select(g => HaTarget(g.Type, g.VmId)), StringComparer.Ordinal)];
        return Targets.Count == 0 || targets.Count > MaxTargets ? this : this with { Targets = targets };
    }

    /// <summary>
    ///     Power of several guests: each guest targeted. As a job, one execution; sent directly, each guest is an execution of the same number.
    /// </summary>
    public static PasskeyPlan ForBulkPower(IReadOnlyCollection<(GuestType Type, int VmId)> guests, bool asJob) =>
        ForGuestsTool(ToolIds.BulkPower, guests) with { Count = asJob ? 1 : Math.Max(1, guests.Count) };

    /// <summary>
    ///     Two actions in the same window: the signed actions add up, so do the operations; if one covers the whole datacenter, the
    ///     sum does too (a bounded scope would not cover the other one).
    /// </summary>
    public PasskeyPlan And(PasskeyPlan other) =>
        new([.. Gestures.Union(other.Gestures, StringComparer.Ordinal)],
            Targets.Count == 0 || other.Targets.Count == 0 ? [] : [.. Targets.Union(other.Targets, StringComparer.Ordinal)],
            Count + other.Count);

    /// <summary>Challenge request for the API (arming of a datacenter).</summary>
    /// <summary>
    ///     Scope of an API token (display; the API takes it from its rights): action families, whole datacenter, number not counted (0).
    /// </summary>
    public static PasskeyPlan ForToken(string? scope) => new(ApiTokenGestures.Families(scope), [], 0);

    /// <summary>More objects or operations than one signature can carry: the window says it instead of asking for it.</summary>
    public bool TooLarge => Math.Max(Targets.Count, Count) > MaxTargets;

    public PasskeyScopeRequest ToRequest() => new() { Gestures = Gestures, Targets = Targets, Count = Count };

    /// <summary>Actions in plain words ("Restart VM"), in code order; an unknown code stays in digits.</summary>
    public IReadOnlyList<string> GestureLabels() => [.. Gestures.Select(Label)];

    private static string Label(string code)
    {
        // Family of an API token (object only): its name ("Virtual machine").
        if (ApiTokenGestures.IsFamily(code) && OperationCatalog.ObjectLabel(int.Parse(code, System.Globalization.CultureInfo.InvariantCulture)) is { } famille)
            return char.ToUpperInvariant(famille[0]) + famille[1..];
        if (code.Length != 4 || !int.TryParse(code[..2], out var obj) || !int.TryParse(code[2..], out var function))
            return code;
        var gesture = OperationCatalog.FunctionLabel(new OperationCode(obj, function)) ?? (function / 10 == 5 ? Messages.PasskeyPlan_Configure : null);
        if (gesture is null)
            return code;
        var text = OperationCatalog.ObjectLabel(obj) is { } name ? $"{gesture} ({name})" : gesture;
        return char.ToUpperInvariant(text[0]) + text[1..];
    }
}

/// <summary>Outcome of a call to the browser (passkeyHelper.create / get): JSON response, cancellation by the person, or browser error.</summary>
public sealed record PasskeyOutcome(bool Ok, string? Response, bool Cancelled, string? Error)
{
    /// <summary>The browser refused because of the origin (SecurityError): the page is not opened through the passkey address.</summary>
    public bool ReportsOrigin => string.Equals(Error, "SecurityError", StringComparison.Ordinal);

    /// <summary>
    ///     True if the open page (<paramref name="openedUri" />) does not have the origin (scheme, name, port) of the address set for passkeys;
    ///     false if either is unreadable or if no address is set.
    /// </summary>
    public static bool OriginDiffers(string? openedUri, string? configuredOrigin) =>
        Uri.TryCreate(openedUri, UriKind.Absolute, out var opened) && Uri.TryCreate(configuredOrigin, UriKind.Absolute, out var configured)
        && !(string.Equals(opened.Scheme, configured.Scheme, StringComparison.OrdinalIgnoreCase)
             && string.Equals(opened.Host, configured.Host, StringComparison.OrdinalIgnoreCase) && opened.Port == configured.Port);

    /// <summary>Reads the JSON returned by passkey.js; unreadable text is an error, never a success.</summary>
    public static PasskeyOutcome Parse(string? json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json ?? "");
            var root = doc.RootElement;
            // Not an object ("[]", "1"): an error, never an exception.
            if (root.ValueKind != JsonValueKind.Object)
                return new PasskeyOutcome(false, null, false, "Error");
            var ok = root.TryGetProperty("ok", out var o) && o.ValueKind == JsonValueKind.True;
            var response = root.TryGetProperty("response", out var r) && r.ValueKind == JsonValueKind.String ? r.GetString() : null;
            var cancelled = root.TryGetProperty("cancelled", out var c) && c.ValueKind == JsonValueKind.True;
            var error = root.TryGetProperty("error", out var e) && e.ValueKind == JsonValueKind.String ? e.GetString() : null;
            return ok && !string.IsNullOrEmpty(response) ? new PasskeyOutcome(true, response, false, null) : new PasskeyOutcome(false, null, cancelled, error ?? "Error");
        }
        catch (JsonException)
        {
            return new PasskeyOutcome(false, null, false, "Error");
        }
    }
}
