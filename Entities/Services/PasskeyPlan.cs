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

    /// <summary>
    ///     Delete VMs or containers (critical action): the tool's code, each named guest and each storage whose file
    ///     backups go away with it; never the whole datacenter (the connector refuses a deletion without a target).
    /// </summary>
    public static PasskeyPlan ForGuestDelete(IEnumerable<(GuestType Type, int VmId)> guests, IEnumerable<string>? backupStorages = null) =>
        ForTool(ToolIds.GuestDelete, [.. guests.Select(g => GuestTarget(g.Type, g.VmId)), .. (backupStorages ?? []).Select(StorageTarget)]);

    /// <summary>
    ///     Runs of a schedule (Scheduler) signed in advance: the scheduler job and the maintenances it launches; targets
    ///     read again at the appointed time (none bounded here), as many runs as the scope allows over its duration (setting).
    /// </summary>
    public static PasskeyPlan ForActionPlanRuns() =>
        new([.. new[] { OperationCodes.ForTool(ToolIds.ActionPlanner), OperationCodes.MaintenanceScheduled, OperationCodes.MaintenanceNow }
            .Select(c => c.ToString()).Distinct(StringComparer.Ordinal)], [], ScheduledRuns);

    /// <summary>Maximum runs of a signed schedule (the duration of the scope bounds it too).</summary>
    public const int ScheduledRuns = 100;

    /// <summary>Remove a node from the cluster (critical action): the tool's code, bounded to this node.</summary>
    public static PasskeyPlan ForNodeRemove(string node) => ForTool(ToolIds.NodeRemove, [NodeTarget(node)]);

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
        var gestures = list.Select(a => OperationCodes.ForAudit(a, entityType, kind)).OfType<OperationCode>().Select(c => c.ToString())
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

    /// <summary>Only one of these direct actions on a guest (the window performs one depending on the choice): just one more action, one operation.</summary>
    public static PasskeyPlan ForGuestAny(GuestType type, int vmId, params string[] audits) =>
        ForAudits(audits, type == GuestType.Lxc ? AuditEntityTypes.Container : AuditEntityTypes.VirtualMachine, [GuestTarget(type, vmId)], 1);

    /// <summary>Job of a tool on several guests: one action (the tool's code), each guest targeted.</summary>
    public static PasskeyPlan ForGuestsTool(string tool, IEnumerable<(GuestType Type, int VmId)> guests) =>
        ForTool(tool, guests.Select(g => GuestTarget(g.Type, g.VmId)));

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
