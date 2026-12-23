using System.Globalization;
using System.Text.RegularExpressions;
using Entities.Constants;
using Entities.Models;

namespace Entities.Services;

/// <summary>
///     Pure core of "Apply the suggested solution": the instructions that list for the model the actions known to wilco that are possible on
///     the object (solution line format: AiFixRules) and the "Explain" requests for a
///     log (Proxmox task, Docker container, client run). The model only suggests: the action then goes through the
///     usual confirmation, arming and audit.
/// </summary>
public static partial class AiSolutionRules
{
    /// <summary>Most log lines sent (the last ones, where the error is).</summary>
    public const int MaxLogLines = 40;

    /// <summary>Word for each action in the instructions and in the model's answer (no accents: it copies the word as is).</summary>
    public static IReadOnlyDictionary<AiSolutionAction, string> Keys { get; } = new Dictionary<AiSolutionAction, string>
    {
        [AiSolutionAction.Start] = "demarrer",
        [AiSolutionAction.Shutdown] = "eteindre",
        [AiSolutionAction.Stop] = "forcer-arret",
        [AiSolutionAction.Reboot] = "redemarrer",
        [AiSolutionAction.Unlock] = "debloquer"
    };

    /// <summary>Actions offered for a VM or an LXC container: power, and unlocking a leftover lock.</summary>
    public static IReadOnlyList<AiSolutionAction> GuestActions { get; } =
        [AiSolutionAction.Start, AiSolutionAction.Shutdown, AiSolutionAction.Stop, AiSolutionAction.Reboot, AiSolutionAction.Unlock];

    /// <summary>
    ///     Function needed on the VM to apply the action, the same one the API requires: "Configure" to unlock (qm or pct unlock),
    ///     "Power" for the others.
    /// </summary>
    public static string Capability(AiSolutionAction action) => action == AiSolutionAction.Unlock ? Capabilities.VmConfig : Capabilities.VmPower;

    /// <summary>Tolerated gap between a creation task and the creation date written by Proxmox (technical margin, not a setting).</summary>
    private static readonly TimeSpan _CreationSlack = TimeSpan.FromMinutes(5);

    /// <summary>
    ///     Does the action make sense on the VM as it is? Not for a task older than its creation (number reused by another VM), nor
    ///     for an action its state refuses (Force stop on a stopped VM, Unlock on a VM without a lock): the button is then hidden.
    /// </summary>
    public static bool Applies(AiSolutionAction action, GuestDetailDto guest, DateTimeOffset? taskStartedAt)
    {
        ArgumentNullException.ThrowIfNull(guest);
        if (taskStartedAt is { } started && guest.CreatedAt is { } created && started < created - _CreationSlack)
            return false;
        return action switch
        {
            AiSolutionAction.Unlock => !string.IsNullOrEmpty(guest.Summary.Lock),
            AiSolutionAction.Start => guest.AllowedActions.Contains(PowerAction.Start),
            AiSolutionAction.Shutdown => guest.AllowedActions.Contains(PowerAction.Shutdown),
            AiSolutionAction.Stop => guest.AllowedActions.Contains(PowerAction.Stop),
            AiSolutionAction.Reboot => guest.AllowedActions.Contains(PowerAction.Reboot),
            _ => false
        };
    }

    /// <summary>
    ///     Request for the log of a Proxmox task: the cause read in the log then its last lines, the task type, "Task";
    ///     datacenter, node and target to redact. A task of a VM or container offers the <see cref="GuestActions" /> actions.
    /// </summary>
    public static AiExplainRequest ForTask(TaskDto task, IReadOnlyList<string> lines)
    {
        ArgumentNullException.ThrowIfNull(task);
        ArgumentNullException.ThrowIfNull(lines);
        var head = TaskDisplay.Cause(lines) ?? task.ExitStatus;
        var text = Lines(string.IsNullOrWhiteSpace(head) ? [] : [head], lines);
        return new AiExplainRequest
        {
            Text = text.Length > 0 ? text : task.ExitStatus ?? task.Type, Check = Cut(task.Type, AiExplainRules.MaxLabel), Kind = "Tâche",
            Context = Cut($"écran Tâches de l'application ; tâche Proxmox de type exact « {task.Type} »", AiExplainRules.MaxLabel),
            Names = AiExplainRules.NamesOf([task.DatacenterName, task.Node, task.TargetName, task.TargetId]),
            Actions = GuestVmId(task) is not null ? GuestActions : [], Subject = Cut(TaskDisplay.Title(task), AiExplainRules.MaxSubject),
            // Full log: never sent to the application's AI, included in the text to copy after the last attempt.
            FullLog = FullLog(lines)
        };
    }

    /// <summary>Request for another log (Docker container, client run): its last lines; <paramref name="names" /> redacted.</summary>
    public static AiExplainRequest? ForLog(IEnumerable<string> lines, string check, string kind, IEnumerable<string?> names)
    {
        ArgumentNullException.ThrowIfNull(lines);
        var text = Lines([], [.. lines]);
        return text.Length == 0
            ? null
            : new AiExplainRequest
            {
                Text = text, Check = Cut(check, AiExplainRules.MaxLabel), Kind = Cut(kind, AiExplainRules.MaxLabel), Names = AiExplainRules.NamesOf(names),
                FullLog = FullLog([.. lines])
            };
    }

    /// <summary>
    ///     Request for a stopped VM of a client (banner on its page): the alert, "client-vm-stopped", "Client VM"; VM name
    ///     and client code redacted; the <see cref="GuestActions" /> actions offered.
    /// </summary>
    public static AiExplainRequest ForClientVm(string label, string? vmName, string clientCode) => new()
    {
        Text = Cut(label, AiExplainRules.MaxText), Check = "client-vm-stopped", Kind = "VM d'un client", Names = AiExplainRules.NamesOf([vmName, clientCode]),
        Actions = GuestActions, Subject = Cut(label, AiExplainRules.MaxSubject)
    };

    /// <summary>
    ///     VM of a Health alert: the only VM among its items (link "/datacenters/{dc}/vms/{number}", datacenter by its address name or
    ///     its identifier); null if there are none or several.
    /// </summary>
    public static (string DatacenterId, int VmId, string Name)? GuestOf(HealthFindingDto finding)
    {
        ArgumentNullException.ThrowIfNull(finding);
        var guests = finding.Items.Select(i => (Item: i, Match: GuestLink().Match(i.Link ?? ""))).Where(x => x.Match.Success).ToList();
        if (guests.Count != 1 || !int.TryParse(guests[0].Match.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var vmId))
            return null;
        return (Uri.UnescapeDataString(guests[0].Match.Groups[1].Value), vmId, guests[0].Item.Label);
    }

    /// <summary>
    ///     Node of a Health item: the one in its link, otherwise the only node among its items (link "/datacenters/{dc}/nodes/{node}"); null
    ///     if there are none or several.
    /// </summary>
    public static string? NodeOf(HealthFindingDto finding)
    {
        ArgumentNullException.ThrowIfNull(finding);
        var nodes = new[] { finding.Link }.Concat(finding.Items.Select(i => i.Link)).Select(l => NodeLink().Match(l ?? "")).Where(m => m.Success)
            .Select(m => Uri.UnescapeDataString(m.Groups[1].Value)).Distinct(StringComparer.Ordinal).Take(2).ToList();
        return nodes.Count == 1 ? nodes[0] : null;
    }

    /// <summary>Number of the VM or container of a Proxmox task (qm*, vz*, pct*, vzdump); null for a node or PBS task.</summary>
    public static int? GuestVmId(TaskDto task)
    {
        ArgumentNullException.ThrowIfNull(task);
        if (task.EndpointKind != EndpointKind.Pve)
            return null;
        var type = task.Type ?? "";
        var guestTask = type.StartsWith("qm", StringComparison.Ordinal) || type.StartsWith("vz", StringComparison.Ordinal)
                                                                         || type.StartsWith("pct", StringComparison.Ordinal);
        return guestTask && int.TryParse(task.TargetId, NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id > 0 ? id : null;
    }

    /// <summary>Header lines then the last non-empty lines of the log, without repeating the header, cut to the allowed size.</summary>
    private static string Lines(IReadOnlyList<string> head, IReadOnlyList<string> lines)
    {
        var tail = lines.Where(l => !string.IsNullOrWhiteSpace(l)).TakeLast(MaxLogLines).Where(l => !head.Contains(l)).ToList();
        var text = string.Join('\n', head.Concat(tail)).Trim();
        return text.Length <= AiExplainRules.MaxText ? text : text[^AiExplainRules.MaxText..];
    }

    /// <summary>Whole log for the text to copy, its last characters at most (<see cref="AiExplainRules.MaxFullLogSent" />).</summary>
    private static string? FullLog(IReadOnlyList<string> lines)
    {
        var text = string.Join('\n', lines).Trim();
        return text.Length == 0 ? null : text.Length <= AiExplainRules.MaxFullLogSent ? text : text[^AiExplainRules.MaxFullLogSent..];
    }

    private static string Cut(string? value, int max) => string.IsNullOrEmpty(value) ? "" : value.Length <= max ? value : value[..max];

    [GeneratedRegex(@"^/datacenters/[^/?#]+/nodes/([^/?#]+)(?:[/?#]|$)", RegexOptions.CultureInvariant)]
    private static partial Regex NodeLink();

    [GeneratedRegex(@"^/datacenters/([^/?#]+)/vms/(\d+)(?:[/?#]|$)", RegexOptions.CultureInvariant)]
    private static partial Regex GuestLink();
}
