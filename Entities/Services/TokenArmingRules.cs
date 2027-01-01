using System.Globalization;
using System.Text.RegularExpressions;
using Entities.Constants;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     Action that a token can request: its API identifier, its capability (docs/numeros.md) and its label. <paramref name="McpOnly" />:
///     requested by a tool of the MCP server only (its approval holds for this tool, not for a write recognized by the veto);
///     <paramref name="OnDatacenter" />: on the datacenter (VM to create or receive, node whose cards are pinned, designated by its name),
///     not on an existing VM; <paramref name="Named" />: targets a named element of the VM (Docker container), named in the request and the approval.
///     <paramref name="FreeName" />: action on the datacenter whose object is not a VM name (HA rule, ISO, job, fingerprint): free name
///     without comma (<see cref="TokenArmingRules.IsObjectName" />), not the rule of a VM name. <paramref name="WithContent" />: the request
///     carries the exact content to run (free command) and its approval covers this content alone, once.
/// </summary>
public sealed record TokenArmingGesture(string Id, int Function, string Label, bool McpOnly = false, bool OnDatacenter = false, bool Named = false,
    bool FreeName = false, bool WithContent = false);

/// <summary>Write to Proxmox recognized as an action on a VM (arming veto).</summary>
public sealed record TokenArmingWrite(string Gesture, int VmId, string? TargetNode);

/// <summary>
///     Arming requested by an API token, validated through a link: pure core, tested. Admitted actions, state of a
///     request (waiting, approval, refusal, deadline), scope of an approval (these actions, these VMs, this target node) and sentence
///     that describes it. The arming
///     veto reads each write to Proxmox with <see cref="Match" />: any unrecognized write stays refused.
/// </summary>
public static partial class TokenArmingRules
{
    public const string Start = "start";
    public const string Shutdown = "shutdown";
    public const string Reboot = "reboot";
    public const string Stop = "stop";
    public const string Reset = "reset";
    public const string Suspend = "suspend";
    public const string Resume = "resume";
    public const string Migrate = "migrate";
    public const string MoveDisk = "move-disk";
    public const string Backup = "backup";
    public const string Snapshot = "snapshot";
    public const string Rollback = "rollback";
    public const string SnapshotDelete = "snapshot-delete";

    // Actions of the MCP infrastructure tools: never recognized by Match, they only hold for the tool that requested them.
    public const string Relocate = "relocate";
    public const string RelocateIn = "relocate-in";
    public const string Restore = "restore";
    public const string BackupJob = "backup-job";
    public const string Config = "config";

    /// <summary>Update the packages of a VM (MCP tool update_guest_packages, 81).</summary>
    public const string Packages = "packages";

    /// <summary>Run a command in a VM or a container (MCP tools run_guest_command and run_docker_command, 92): this exact command, once.</summary>
    public const string Command = "command";

    /// <summary>Restart a Docker container of a VM (MCP tool restart_container, 13): never counts for a reboot of the VM.</summary>
    public const string DockerRestart = "docker-restart";

    /// <summary>Pin the names of a node's cards then reboot it (MCP tool pin_network_cards, 2359): the node and the pinning named.</summary>
    public const string NicPin = "nic-pin";

    /// <summary>Action of a Health item (MCP tool fix_health_point, 2380): the item, its target and the action named.</summary>
    public const string HealthFix = "health-fix";

    /// <summary>Enable ACME on a node (MCP tool enable_acme, 2355): the node named.</summary>
    public const string Acme = "acme";
    public const string AddDisk = "add-disk";

    /// <summary>Add a network card (MCP tool add_guest_network, 70).</summary>
    public const string AddNetwork = "add-network";

    public const string Create = "create";
    public const string Clone = "clone";
    public const string Delete = "delete";

    /// <summary>Maximum number of VMs in a request (validation bound, like a field length).</summary>
    public const int MaxObjects = 100;

    /// <summary>Actions that a token can request, in the order of docs/numeros.md (power, move, backup, snapshot).</summary>
    public static IReadOnlyList<TokenArmingGesture> Gestures => _Gestures.Value;

    private static readonly PerLanguage<IReadOnlyList<TokenArmingGesture>> _Gestures = new(() =>
    [
        new(Start, 11, Messages.TokenArming_Gesture_Start),
        new(Shutdown, 12, Messages.TokenArming_Gesture_Shutdown),
        new(Reboot, 13, Messages.TokenArming_Gesture_Reboot),
        new(DockerRestart, 13, Messages.TokenArming_Gesture_DockerRestart, McpOnly: true, Named: true),
        new(Stop, 14, Messages.TokenArming_Gesture_Stop),
        new(Reset, 15, Messages.TokenArming_Gesture_Reset),
        new(Suspend, 16, Messages.TokenArming_Gesture_Suspend),
        new(Resume, 17, Messages.TokenArming_Gesture_Resume),
        new(Relocate, 20, Messages.TokenArming_Gesture_Relocate, McpOnly: true),
        new(RelocateIn, 20, Messages.TokenArming_Gesture_RelocateIn, McpOnly: true, OnDatacenter: true),
        new(Migrate, 21, Messages.TokenArming_Gesture_Migrate),
        new(MoveDisk, 22, Messages.TokenArming_Gesture_MoveDisk),
        new(Backup, 31, Messages.TokenArming_Gesture_Backup),
        new(Restore, 32, Messages.TokenArming_Gesture_Restore, McpOnly: true),
        new(BackupJob, 33, Messages.TokenArming_Gesture_BackupJob, McpOnly: true),
        new(Snapshot, 41, Messages.TokenArming_Gesture_Snapshot),
        new(Rollback, 42, Messages.TokenArming_Gesture_Rollback),
        new(SnapshotDelete, 43, Messages.TokenArming_Gesture_SnapshotDelete),
        new(Config, 51, Messages.TokenArming_Gesture_Config, McpOnly: true),
        new(AddDisk, 63, Messages.TokenArming_Gesture_AddDisk, McpOnly: true),
        new(AddNetwork, 70, Messages.TokenArming_Gesture_AddNetwork, McpOnly: true),
        new(Create, 71, Messages.TokenArming_Gesture_Create, McpOnly: true, OnDatacenter: true),
        new(Clone, 72, Messages.TokenArming_Gesture_Clone, McpOnly: true),
        new(Delete, 73, Messages.TokenArming_Gesture_Delete, McpOnly: true),
        new(NicPin, 59, Messages.TokenArming_Gesture_NicPin, McpOnly: true, OnDatacenter: true),
        new(Acme, 55, Messages.TokenArming_Gesture_Acme, McpOnly: true, OnDatacenter: true),
        new(HealthFix, 80, Messages.TokenArming_Gesture_HealthFix, McpOnly: true, OnDatacenter: true),
        new(Packages, 81, Messages.TokenArming_Gesture_Packages, McpOnly: true),
        new(Command, 92, Messages.TokenArming_Gesture_Command, McpOnly: true, WithContent: true),
        .. EcrInfraGestures(),
        // MCP tools: write actions on a VM, each under its on-screen number.
        .. EcrVmGestures(),
        // MCP tools: silent PBS, stopped task, Health replication.
        .. EcrSanteGestures(),
        // MCP tools: storage and Ceph, each under its on-screen number.
        .. SStockageGestures(),
        // MCP tools: writes on a PBS, restores and backups of a VM.
        .. SPbsGestures(),
        // MCP tools: firewall of the datacenter, nodes, groups and VNets, under the on-screen number.
        .. SParefeuGestures(),
        // MCP tools: bulk CPU, RAM and tools, updates read again, job steps.
        .. SMasseGestures(),
        // MCP tools: corosync, node network, aligned names and SDN, each under its on-screen number.
        .. SReseauGestures(),
        // MCP tools: node maintenance, cluster power, management cards, under the on-screen number.
        .. SMaintenanceGestures(),
        // MCP tools: nodes (addition, removal, settings, SSH key) and VM secrets (cloud-init, commands), under the on-screen number.
        .. SNoeudsGestures(),
        // MCP tools: Docker hosts and stacks (on the host VM), datacenter taken out of production.
        .. SDockerGestures(),
        // MCP tools: actions of a client and of the registry, under the on-screen number (object 51).
        .. SClientsGestures(),
        // Last MCP tools: version upgrade of a node, immediate run of a schedule.
        .. TrousGestures(),
        // Sites of a reverse proxy, under the on-screen number (4451 to 4453).
        .. ProxySiteGestures(),
        // Application templates, under the on-screen number (1788).
        .. AppGestures(),
        // MCP tools that only write in the application, on a production: connection, keys, jobs, schedules, notifications.
        .. WilcoGestures(),
    ]);

    public static TokenArmingGesture? FindGesture(string? id) => Gestures.FirstOrDefault(g => string.Equals(g.Id, id, StringComparison.Ordinal));

    /// <summary>Capability (Permissions page) that the API checks for this action; null for an unknown action.</summary>
    public static string? Capability(string gesture) => gesture switch
    {
        Start or Shutdown or Reboot or Stop or Reset or Suspend or Resume or DockerRestart => Capabilities.VmPower,
        Migrate or Relocate or RelocateIn => Capabilities.VmMigrate,
        MoveDisk => Capabilities.VmDisks,
        Backup or Restore => Capabilities.VmBackups,
        BackupJob or NicPin or HealthFix => Capabilities.NodesMaintenance,
        Acme => Capabilities.Certificates,
        Snapshot or Rollback => Capabilities.VmSnapshots,
        SnapshotDelete => Capabilities.VmSnapshotsDelete,
        Config or AddDisk or AddNetwork or Packages => Capabilities.VmConfig,
        Command => Capabilities.VmCommand,
        Create or Clone or Delete => Capabilities.VmCreate,
        _ => EcrInfraCapability(gesture) ?? EcrVmCapability(gesture) ?? EcrSanteCapability(gesture) ?? SStockageCapability(gesture) ?? SPbsCapability(gesture) ?? SParefeuCapability(gesture) ?? SMasseCapability(gesture) ?? SReseauCapability(gesture) ?? SNoeudsCapability(gesture) ?? SDockerCapability(gesture) ?? SMaintenanceCapability(gesture) ?? SClientsCapability(gesture)
             ?? SMaintenanceCapability(gesture) ?? TrousCapability(gesture) ?? ProxySiteCapability(gesture) ?? AppCapability(gesture) ?? WilcoCapability(gesture)
    };

    /// <summary>
    ///     Does this action let whoever does it run what they want as root, in a VM or on a node (free command, script, Docker files, application,
    ///     cloud-init data, password, file put back)? Never under a mandate: a person approves each one, with its content.
    /// </summary>
    public static bool OpensRoot(string gesture) =>
        Capability(gesture) == Capabilities.VmCommand
        || gesture is GuestCloudInit or GuestDockerKey or UserPassword or FileRestore or HostRestore or AppInstall or HelperScript or ClusterScripts or NodeScriptUpdate
            or ReadyTemplate or ReadySnippets or CloudModel or DockerStackCopy or DockerRevert;

    /// <summary>
    ///     Does the approval of a request (its actions, its VMs, its names, its target node) cover this action of an MCP tool? Action on a VM: the
    ///     VM is part of the request; action on the datacenter (create, receive): the VM name is part of it; migration with an imposed target
    ///     node: that node. Action on a named element of the VM (Docker container, apply_tool tool): its name too, looked up after the
    ///     VM names (a VM named like the element does not cover it). Approval without this name: does not cover. Free command: in the same
    ///     Docker container, or in the VM itself for both (its content is compared by the caller).
    /// </summary>
    public static bool CoversTool(IReadOnlyCollection<string> gestures, IReadOnlyCollection<int> vmIds, IReadOnlyCollection<string> names, string? targetNode,
        string gesture, int? vmId, string? name, string? target) =>
        gestures.Contains(gesture, StringComparer.Ordinal)
        && (FindGesture(gesture) is { OnDatacenter: true }
            ? name is { Length: > 0 } && names.Contains(name, StringComparer.Ordinal)
            : vmId is { } id && vmIds.Contains(id)
              && FindGesture(gesture) switch
              {
                  { Named: true } => name is { Length: > 0 } && names.Skip(vmIds.Count).Contains(name, StringComparer.Ordinal),
                  { WithContent: true } => string.Equals(names.Skip(vmIds.Count).FirstOrDefault(), name, StringComparison.Ordinal),
                  _ => true
              })
        && (gesture != Migrate || string.IsNullOrEmpty(targetNode) || string.Equals(target, targetNode, StringComparison.Ordinal));

    /// <summary>
    ///     State at this instant: a waiting request lapses at its deadline, an approval at its end; recorded refusal and expiry no longer
    ///     change.
    /// </summary>
    public static TokenArmingState State(TokenArmingState stored, DateTimeOffset expiresAt, DateTimeOffset? grantedUntil, DateTimeOffset now) => stored switch
    {
        TokenArmingState.Pending when now >= expiresAt => TokenArmingState.Expired,
        TokenArmingState.Granted when grantedUntil is not { } until || now >= until => TokenArmingState.Expired,
        _ => stored
    };

    /// <summary>
    ///     Granted duration: the requested one, brought between 1 minute and the maximum duration of Settings; the latter if nothing is
    ///     requested.
    /// </summary>
    public static int GrantMinutes(int? requested, long maxMinutes)
    {
        var max = (int)Math.Clamp(maxMinutes, 1, int.MaxValue);
        return requested is { } minutes ? Math.Clamp(minutes, 1, max) : max;
    }

    /// <summary>
    ///     Action and VM of a write to Proxmox, if it is an action that a token can request; null otherwise (the write remains subject to
    ///     arming). Parameters in the URL or "." / ".." segment: never recognized.
    /// </summary>
    public static TokenArmingWrite? Match(HttpMethod method, string path, IEnumerable<KeyValuePair<string, string?>>? form)
    {
        ArgumentNullException.ThrowIfNull(method);
        var bare = (path ?? "").Trim('/');
        if (bare.Contains('?', StringComparison.Ordinal) || bare.Split('/').Any(s => s.Length > 0 && s.All(c => c == '.')))
            return null;

        var fields = (form ?? []).Where(kv => kv.Value is not null).ToList();
        if (method == HttpMethod.Post && BackupPath().IsMatch(bare))
        {
            // A single VM, never "all", "pool" or "exclude": a backup of several VMs is not an action on one VM.
            var ids = fields.Where(kv => kv.Key == "vmid").ToList();
            return ids.Count == 1 && fields.All(kv => kv.Key is not ("all" or "pool" or "exclude")) && ParseVmId(ids[0].Value) is { } backupId
                ? new TokenArmingWrite(Backup, backupId, null)
                : null;
        }

        if (GuestPath().Match(bare) is not { Success: true } guest || ParseVmId(guest.Groups["vmid"].Value) is not { } vmId)
            return null;

        var rest = guest.Groups["rest"].Value;
        string? gesture = null;
        string? target = null;
        if (method == HttpMethod.Post)
        {
            if (StatusRest().Match(rest) is { Success: true } status)
            {
                gesture = status.Groups["action"].Value;
                // "shutdown" with forceStop: a hard stop at the end of the delay, covered only by a stop approval.
                if (gesture == Shutdown && fields.Any(kv => kv.Key == "forceStop" && kv.Value?.Trim() != "0"))
                    gesture = Stop;
            }
            else if (rest == "migrate")
                (gesture, target) = (Migrate, fields.LastOrDefault(kv => kv.Key == "target").Value);
            else if (rest is "move_disk" or "move_volume")
                gesture = MoveDisk;
            else if (rest == "snapshot")
                gesture = Snapshot;
            else if (RollbackRest().IsMatch(rest))
                gesture = Rollback;
        }
        else if (method == HttpMethod.Delete && SnapshotRest().IsMatch(rest))
            gesture = SnapshotDelete;

        return gesture is null ? null : new TokenArmingWrite(gesture, vmId, target);
    }

    /// <summary>
    ///     Does the approval cover this write: one of its actions, one of its VMs and, for a migration with an imposed target node, that node?
    /// </summary>
    public static bool Covers(IReadOnlyCollection<string> gestures, IReadOnlyCollection<int> vmIds, string? targetNode, TokenArmingWrite? write) =>
        write is not null
        && gestures.Contains(write.Gesture, StringComparer.Ordinal)
        && vmIds.Contains(write.VmId)
        && (write.Gesture != Migrate || string.IsNullOrEmpty(targetNode) || string.Equals(write.TargetNode, targetNode, StringComparison.Ordinal));

    /// <summary>What the agent wants to do, in one sentence: "Migrate app-a1, db-a1 to pve-a3".</summary>
    public static string Describe(IReadOnlyList<string> gestures, IReadOnlyList<string> objects, string? targetNode)
    {
        var verbs = string.Join(", ", gestures.Select(g => FindGesture(g)?.Label ?? g));
        var text = $"{verbs} {string.Join(", ", objects)}";
        if (!string.IsNullOrEmpty(targetNode) && gestures.Contains(Migrate, StringComparer.Ordinal))
            text += string.Format(CultureInfo.CurrentCulture, Messages.TokenArming_Describe_Target, targetNode);
        return text.Length == 0 ? text : char.ToUpper(text[0], CultureInfo.CurrentCulture) + text[1..];
    }

    /// <summary>
    ///     Sentence of a recorded request: its VMs (names), then the named element of an action on a VM in parentheses ("Restart a
    ///     Docker container of web1 (nginx)"); action on the datacenter: its names.
    /// </summary>
    public static string Describe(IReadOnlyList<string> gestures, IReadOnlyList<int> vmIds, IReadOnlyList<string> names, string? targetNode)
    {
        ArgumentNullException.ThrowIfNull(vmIds);
        ArgumentNullException.ThrowIfNull(names);
        if (vmIds.Count == 0 || names.Count <= vmIds.Count)
            return Describe(gestures, names, targetNode);
        return $"{Describe(gestures, [.. names.Take(vmIds.Count)], targetNode)} ({string.Join(", ", names.Skip(vmIds.Count))})";
    }

    /// <summary>
    ///     Sentence of a request that carries a command or a tool call: what it does, the whole content (<see cref="GuestCommandRules.Readable" />)
    ///     and its fingerprint; without the content (<paramref name="full" /> false) in a message sent to a shared channel, it may hold a secret.
    /// </summary>
    public static string DescribeContent(string sentence, string content, bool full, bool command = true) => full
        ? string.Format(CultureInfo.CurrentCulture, command ? Messages.TokenArming_Describe_Content : Messages.TokenArming_Describe_Call, sentence,
            GuestCommandRules.Readable(content), GuestCommandRules.Fingerprint(content))
        : string.Format(CultureInfo.CurrentCulture, Messages.TokenArming_Describe_Fingerprint, sentence, GuestCommandRules.Fingerprint(content));

    /// <summary>
    ///     Wanted pinning, as one request name: "pve1 : enp1s0 → nic0 / enp2s0 → nic1" (never a comma: the name list is
    ///     separated by it; fixed separator, the recorded request does not depend on the language).
    /// </summary>
    public static string NicPinName(string node, IEnumerable<(string From, string To)> cards) =>
        $"{node} : {string.Join(" / ", cards.Select(c => $"{c.From} → {c.To}"))}";

    /// <summary>Well-formed pinning name (<see cref="NicPinName" />): node, then at least one "old → new" card.</summary>
    public static bool IsNicPinName(string? name) => name is { Length: > 0 and <= 512 } && NicPinPattern().IsMatch(name);

    /// <summary>
    ///     Action of a Health item, as one request name: "Paris : pve1 → Free the system disk" (block, target, action; never a comma:
    ///     the name list is separated by it; 256 characters at most). <paramref name="seen" />: fingerprint to pin, at the end of the name between brackets
    ///     and never cut: the granted request names the fingerprint seen, another one is not covered. Too long: only the target is shortened,
    ///     marked "…".
    /// </summary>
    public static string HealthFixName(string section, string target, string gesture, string? seen = null)
    {
        static string Clean(string text) => string.Join(' ', text.Replace(',', ' ').Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        var head = $"{Clean(section)} : ";
        var gestureTail = $" → {Clean(gesture)}" + (string.IsNullOrWhiteSpace(seen) ? "" : $" [{Clean(seen)}]");
        var cleanTarget = Clean(target);
        var room = 256 - head.Length - gestureTail.Length;
        // Only the target is shortened: arrow, action and fingerprint stay whole; never a space before the mark (the recorded name is trimmed).
        return head + (cleanTarget.Length <= room ? cleanTarget : cleanTarget[..Math.Max(0, room - 1)].TrimEnd() + "…") + gestureTail;
    }

    /// <summary>Well-formed Health action name (<see cref="HealthFixName" />): without comma or control character, with its arrow.</summary>
    public static bool IsHealthFixName(string? name) =>
        name is { Length: > 0 and <= 256 } && name.Contains(" → ", StringComparison.Ordinal) && !name.Contains(',', StringComparison.Ordinal) && !name.Any(char.IsControl);

    /// <summary>Name of a Docker container (like docker ps).</summary>
    public static bool IsDockerName(string? name) => name is { Length: > 0 and <= 128 } && DockerNamePattern().IsMatch(name);

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9-]{0,62} : [A-Za-z0-9._-]{1,15} → [A-Za-z0-9._-]{1,15}( / [A-Za-z0-9._-]{1,15} → [A-Za-z0-9._-]{1,15})*\z")]
    private static partial Regex NicPinPattern();

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9_.-]*\\z")]
    private static partial Regex DockerNamePattern();

    /// <summary>List recorded in one column ("start,migrate", "101,102").</summary>
    public static string Join<T>(IEnumerable<T> values) => string.Join(',', values.Select(v => Convert.ToString(v, CultureInfo.InvariantCulture)));

    public static IReadOnlyList<string> SplitText(string? value) =>
        TextRules.CommaList(value);

    public static IReadOnlyList<int> SplitIds(string? value) => [.. SplitText(value).Select(ParseVmId).OfType<int>()];

    private static int? ParseVmId(string? text) =>
        long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id is >= NewVmRules.MinVmId and <= NewVmRules.MaxVmId ? (int)id : null;

    [GeneratedRegex(@"^nodes/[A-Za-z0-9.-]+/(qemu|lxc)/(?<vmid>[0-9]+)/(?<rest>.+)\z")]
    private static partial Regex GuestPath();

    [GeneratedRegex(@"^nodes/[A-Za-z0-9.-]+/vzdump\z")]
    private static partial Regex BackupPath();

    [GeneratedRegex(@"^status/(?<action>start|shutdown|reboot|stop|reset|suspend|resume)\z")]
    private static partial Regex StatusRest();

    [GeneratedRegex(@"^snapshot/[^/]+/rollback\z")]
    private static partial Regex RollbackRest();

    [GeneratedRegex(@"^snapshot/[^/]+\z")]
    private static partial Regex SnapshotRest();
}
