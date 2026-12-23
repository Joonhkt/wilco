using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     HA service in error (pure core, tested). Proxmox no longer touches a service in "error" and refuses migrate / relocate
///     ("service 'vm:N' in error state, must be disabled and fixed first"); switching the state to disabled stops the VM. The chosen action:
///     remove the resource (the VM is not touched), wait for the manager to forget it, put it back with the same options.
/// </summary>
public static partial class HaRepairRules
{
    /// <summary>"Take the VM out of HA and migrate it" choice of the maintenance question.</summary>
    public const string LeaveAndMove = "ha-leave";

    /// <summary>Manager state (hastate of cluster/resources, crm_state of status/current) of a service in error.</summary>
    public static bool InError(string? haState) => string.Equals(haState, "error", StringComparison.Ordinal);

    /// <summary>The service ("vm:150012") refused because it is in error, read from a log line or a message; null otherwise.</summary>
    public static string? SidInError(string? text) =>
        text is not null && InErrorRegex().Match(text) is { Success: true } match ? match.Groups[1].Value : null;

    /// <summary>First service in error mentioned in a task log (line by line).</summary>
    public static string? SidInError(IEnumerable<string> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        return lines.Select(SidInError).FirstOrDefault(s => s is not null);
    }

    /// <summary>
    ///     VM of a failed step that calls for "Repair the HA service" (operation page): "in error state" line, or end of the hamigrate task
    ///     ("command 'ha-manager migrate vm:N …' failed: exit code 255", sometimes the only one kept). The API checks the state again before
    ///     acting.
    /// </summary>
    public static int? VmIdInStepFailure(string? text)
    {
        var sid = SidInError(text) ?? (text is not null && HaCommandRegex().Match(text) is { Success: true } command ? command.Groups[1].Value : null);
        return sid is not null && int.TryParse(sid.AsSpan(sid.IndexOf(':', StringComparison.Ordinal) + 1), NumberStyles.None, CultureInfo.InvariantCulture, out var id)
            ? id
            : null;
    }

    /// <summary>Migration refusal classified as an "HA question": service in error as said by Proxmox, or HA state of the VM in error.</summary>
    public static bool IsHaQuestion(string? refusal, string? haState) => InError(haState) || SidInError(refusal) is not null;

    /// <summary>Reason in French for a refusal due to an HA service in error.</summary>
    public static string Reason => Messages.Ha_Error_Reason;

    /// <summary>POST /cluster/ha/resources form that puts the resource back with exactly the options read (absent: not sent).</summary>
    public static IReadOnlyDictionary<string, string?> AddForm(HaResourceOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var form = new Dictionary<string, string?>(StringComparer.Ordinal) { ["sid"] = options.Sid, ["state"] = options.State ?? "started" };
        Put(form, "group", options.Group);
        Put(form, "max_restart", options.MaxRestart?.ToString(CultureInfo.InvariantCulture));
        Put(form, "max_relocate", options.MaxRelocate?.ToString(CultureInfo.InvariantCulture));
        Put(form, "comment", options.Comment);
        Put(form, "failback", options.Failback?.ToString(CultureInfo.InvariantCulture));
        return form;
    }

    /// <summary>Manual recovery command (the same putting back), given when putting it back fails: the VM is no longer under HA.</summary>
    public static string AddCommand(HaResourceOptions options)
    {
        var text = new StringBuilder("ha-manager add ").Append(options.Sid);
        foreach (var (key, value) in AddForm(options).Where(p => p.Key != "sid"))
            text.Append(" --").Append(key).Append(' ').Append(Quote(value!));
        return text.ToString();
    }

    /// <summary>Value safe for a shell: as is if it only has simple characters, otherwise in single quotes (' escaped as '\'').</summary>
    public static string Quote(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return value.Length > 0 && SafeWordRegex().IsMatch(value) ? value : "'" + value.Replace("'", "'\\''", StringComparison.Ordinal) + "'";
    }

    /// <summary>Requested state brought back to its short form (enabled = started; absent: started, the Proxmox default).</summary>
    public static string DesiredState(string? state) => state is null or "" or "enabled" ? "started" : state;

    /// <summary>
    ///     Refusal before any removal: a resource added with a state other than started stops a running VM (request_stop); state requested from
    ///     the manager (request_state of status/current) different from that of the resource: a change in progress, nothing is removed. Null:
    ///     putting it back is safe.
    /// </summary>
    public static string? PutBackRefusal(HaResourceOptions options, string? requestState, bool running, string name)
    {
        ArgumentNullException.ThrowIfNull(options);
        var desired = DesiredState(options.State);
        if (!string.IsNullOrEmpty(requestState) && DesiredState(requestState) != desired)
            return string.Format(CultureInfo.CurrentCulture, Messages.Ha_Repair_StateChanged, name, requestState, desired);
        return running && desired != "started" ? string.Format(CultureInfo.CurrentCulture, Messages.Ha_Repair_WouldStop, name, desired) : null;
    }

    /// <summary>PVE 9 and above: HA rules, purge=0 on removal; PVE 8: groups; unreadable version: null (nothing is removed, point 6).</summary>
    public static bool? UsesRules(int? pveMajor) => pveMajor is { } major ? major >= 9 : null;

    /// <summary>Service read again after being put back (crm_state): repaired only if it is read and no longer in error.</summary>
    public static bool Repaired(string? crmState) => !string.IsNullOrEmpty(crmState) && !InError(crmState);

    /// <summary>Warnings given before putting it back: the VM starts (stopped, state started), HA may move it (failback enabled).</summary>
    public static IReadOnlyList<string> Warnings(HaResourceOptions options, bool running)
    {
        ArgumentNullException.ThrowIfNull(options);
        var list = new List<string>();
        if (StartsVm(options, running))
            list.Add(Messages.Ha_Repair_StartsVm);
        if (options.Failback == 1)
            list.Add(Messages.Ha_Repair_Failback);
        return list;
    }

    /// <summary>
    ///     Parameters of the DELETE of the resource: PVE 9 (HA rules): purge=0, the resource stays in the rules that mention it (otherwise
    ///     Proxmox removes it from them); PVE 8 (groups): nothing, the group is an option of the resource, put back as is.
    /// </summary>
    public static IReadOnlyDictionary<string, string?>? RemoveQuery(bool usesRules) =>
        usesRules ? new Dictionary<string, string?>(StringComparer.Ordinal) { ["purge"] = "0" } : null;

    /// <summary>Putting it back starts the VM: stopped while the requested state is started (HA starts it, this is said beforehand).</summary>
    public static bool StartsVm(HaResourceOptions options, bool running)
    {
        ArgumentNullException.ThrowIfNull(options);
        return !running && DesiredState(options.State) == "started";
    }

    /// <summary>
    ///     The HA manager still knows the service (manager_status.service_status[sid]): putting it back waits until it has forgotten it,
    ///     otherwise it would keep its "error" state. Unreadable state: null.
    /// </summary>
    public static bool? StillKnown(JsonElement managerStatus, string sid) =>
        managerStatus.ValueKind == JsonValueKind.Object && managerStatus.TryGetProperty("manager_status", out var manager)
                                                        && manager.ValueKind == JsonValueKind.Object
            ? manager.TryGetProperty("service_status", out var services) && services.ValueKind == JsonValueKind.Object && services.TryGetProperty(sid, out _)
            : null;

    /// <summary>
    ///     Choices of the maintenance question for a refused VM (HA service in error), first "Take the VM out of HA and migrate it" and
    ///     "Shut it down", then the usual ones (ignore, stop).
    /// </summary>
    public static IReadOnlyList<JobManualChoiceDto> Choices(bool withUpdate)
    {
        var usual = MaintenanceStuckRules.Choices(null, withUpdate);
        return
        [
            new JobManualChoiceDto(LeaveAndMove, Messages.Maintenance_HaError_Leave, "bi-shield-x"),
            new JobManualChoiceDto(MaintenanceStuckRules.Shutdown, Messages.Maintenance_HaError_Shutdown, "bi-power", Danger: true),
            .. usual.Where(c => c.Id is MaintenanceStuckRules.Ignore or MaintenanceStuckRules.Stop)
        ];
    }

    private static void Put(Dictionary<string, string?> form, string key, string? value)
    {
        if (!string.IsNullOrEmpty(value))
            form[key] = value;
    }

    [GeneratedRegex(@"^[A-Za-z0-9_.,:=/@+-]+\z", RegexOptions.CultureInvariant)]
    private static partial Regex SafeWordRegex();

    [GeneratedRegex(@"service '((?:vm|ct):\d+)' in error state", RegexOptions.CultureInvariant)]
    private static partial Regex InErrorRegex();

    [GeneratedRegex(@"command 'ha-manager (?:migrate|relocate) ((?:vm|ct):\d+) [^']*' failed: exit code 255", RegexOptions.CultureInvariant)]
    private static partial Regex HaCommandRegex();
}
