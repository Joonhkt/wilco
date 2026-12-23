using System.Globalization;
using System.Text.RegularExpressions;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>Rules of the Docker pages: labels, actions allowed by state, ports, search. Pure core, tested.</summary>
public static partial class DockerRules
{
    /// <summary>Exit code of ssh itself (host answering badly), never that of the command.</summary>
    public const int SshFailureExit = 255;

    /// <summary>
    ///     Docker command that did not succeed because of the link (host unreachable, host key changed, output too large: no code received, -1;
    ///     or ssh failed, 255), to be told apart from a mere non-zero code returned by the command itself.
    /// </summary>
    public static bool IsTransportFailure(int exit, string? error) => error is not null && exit is SshFailureExit or < 0;

    /// <summary>
    ///     Start, stop, restart (and their forced variants): "Lifecycle" feature; update and delete:
    ///     "Configuration".
    /// </summary>
    public static bool IsPower(DockerAction action) =>
        action is DockerAction.Start or DockerAction.Stop or DockerAction.Restart or DockerAction.Kill or DockerAction.ForceRestart;

    /// <summary>
    ///     After a successful "Stop" or "Force stop": the target (stack or container) still counts a "running" container in the reading.
    ///     Docker returns before "docker ps" shows the stop (1 to 2 s): the end-of-action reading waits for this to be false.
    /// </summary>
    public static bool StillRunning(IEnumerable<DockerContainerDto> containers, DockerTargetKind kind, string name, DockerAction action)
    {
        ArgumentNullException.ThrowIfNull(containers);
        return action is DockerAction.Stop or DockerAction.Kill
               && containers.Any(c => (kind == DockerTargetKind.Stack ? c.Stack == name : c.Name == name) && c.State == "running");
    }

    public static string ActionLabel(DockerAction action) => action switch
    {
        DockerAction.Start => Messages.Docker_Action_Start,
        DockerAction.Stop => Messages.Docker_Action_Stop,
        DockerAction.Restart => Messages.Docker_Action_Restart,
        DockerAction.Update => Messages.Docker_Action_Update,
        DockerAction.Kill => Messages.Docker_Action_Kill,
        DockerAction.ForceRestart => Messages.Docker_Action_ForceRestart,
        _ => Messages.Docker_Action_Remove
    };

    /// <summary>
    ///     Icon of the action: those of the VM inventory buttons (Start, Shut down, Restart, Force stop, Reset),
    ///     then those of Docker.
    /// </summary>
    public static string ActionIcon(DockerAction action) => action switch
    {
        DockerAction.Start => CommandIcons.Start,
        DockerAction.Stop => PowerIcon,
        DockerAction.Restart => CommandIcons.Reboot,
        DockerAction.Update => UpdateIcon,
        DockerAction.Kill => KillIcon,
        DockerAction.ForceRestart => ForceRestartIcon,
        _ => CommandIcons.Delete
    };

    /// <summary>Force stop: like "Force stop" of a VM (Shut down menu).</summary>
    public const string KillIcon = "bi-stop-fill";

    /// <summary>Force restart: like "Reset" of a VM (Restart menu).</summary>
    public const string ForceRestartIcon = "bi-lightning-fill";

    /// <summary>Terminal of a container.</summary>
    public const string TerminalIcon = "bi-terminal";

    /// <summary>Stop: the power button, like "Shut down" in the inventory and the VM page.</summary>
    public const string PowerIcon = "bi-power";

    public const string UpdateIcon = "bi-cloud-download";

    /// <summary>Tooltip of "Update", the same everywhere (row, menu, bulk bar, stack).</summary>
    public static string UpdateTitle => Messages.Docker_UpdateTitle;

    /// <summary>Logs of a container or a stack.</summary>
    public const string LogsIcon = "bi-file-text";

    /// <summary>Container and stack, before their name.</summary>
    public const string ContainerIcon = "bi-box-seam";

    public const string StackIcon = "bi-layers";

    /// <summary>Page of a Docker host ("/docker/{datacenter}/{vmid}").</summary>
    public static string HostUrl(string datacenterId, int vmId) =>
        $"/docker/{Uri.EscapeDataString(datacenterId)}/{vmId.ToString(CultureInfo.InvariantCulture)}";

    /// <summary>Tabs of the page of a stack ("?tab="): summary (default), compose.yaml, .env, logs, terminal.</summary>
    public const string TabEnv = "env";

    /// <summary>compose.yaml tab (the default tab, without "?tab=", is the summary).</summary>
    public const string TabCompose = "compose";

    public const string TabLogs = "logs";

    /// <summary>Tab of the full list of the stack containers (page modeled on the VM page).</summary>
    public const string TabContainers = "containers";

    public const string TabTerminal = "terminal";

    /// <summary>Page of a stack ("/docker/{datacenter}/{vmid}/{pile}"), on a tab ("?tab=terminal") or not.</summary>
    public static string StackUrl(string datacenterId, int vmId, string stack, string? tab = null) =>
        $"{HostUrl(datacenterId, vmId)}/{Uri.EscapeDataString(stack)}" + (tab is { Length: > 0 } ? $"?tab={Uri.EscapeDataString(tab)}" : "");

    /// <summary>Job title of a bulk action on containers of a host ("Stop 5 containers · docker-demo1").</summary>
    public static string BulkJobTitle(DockerAction action, int count, string vmName) =>
        string.Format(CultureInfo.CurrentCulture, Messages.Docker_Job_Bulk, ActionLabel(action), count, vmName);

    /// <summary>Job title of an action ("Restart the web stack · docker-demo1").</summary>
    public static string JobTitle(DockerTargetKind kind, string name, DockerAction action, string vmName)
    {
        // One template per action: the verb is part of the template, so it is translated with it when the saved title is read back in the other language.
        var stack = kind == DockerTargetKind.Stack;
        var format = action switch
        {
            DockerAction.Start => stack ? Messages.Docker_Job_Stack_Start : Messages.Docker_Job_Container_Start,
            DockerAction.Stop => stack ? Messages.Docker_Job_Stack_Stop : Messages.Docker_Job_Container_Stop,
            DockerAction.Restart => stack ? Messages.Docker_Job_Stack_Restart : Messages.Docker_Job_Container_Restart,
            DockerAction.Update => stack ? Messages.Docker_Job_Stack_Update : Messages.Docker_Job_Container_Update,
            DockerAction.Kill => stack ? Messages.Docker_Job_Stack_Kill : Messages.Docker_Job_Container_Kill,
            DockerAction.ForceRestart => stack ? Messages.Docker_Job_Stack_ForceRestart : Messages.Docker_Job_Container_ForceRestart,
            _ => stack ? Messages.Docker_Job_Stack_Remove : Messages.Docker_Job_Container_Remove
        };
        return string.Format(CultureInfo.CurrentCulture, format, name, vmName);
    }

    /// <summary>Title of the confirmation of an action ("Restart web?").</summary>
    public static string ConfirmTitle(string name, DockerAction action) => string.Format(CultureInfo.CurrentCulture, Messages.Docker_Confirm_Title, ActionLabel(action), name);

    /// <summary>
    ///     What the action does, in one sentence, for its confirmation; empty for start, stop or restart (the target card already says what
    ///     and where).
    /// </summary>
    public static string ConfirmMessage(DockerTargetKind kind, string name, DockerAction action, bool emptyStack = false)
    {
        var what = string.Format(CultureInfo.CurrentCulture, kind == DockerTargetKind.Stack ? Messages.Docker_TheStack : Messages.Docker_TheContainer, name);
        return action switch
        {
            DockerAction.Update => string.Format(CultureInfo.CurrentCulture, Messages.Docker_Confirm_Update, what),
            DockerAction.Remove when emptyStack && kind == DockerTargetKind.Stack => string.Format(CultureInfo.CurrentCulture, Messages.Docker_Confirm_RemoveEmptyStack, name),
            DockerAction.Remove => string.Format(CultureInfo.CurrentCulture,
                kind == DockerTargetKind.Stack ? Messages.Docker_Confirm_RemoveStack : Messages.Docker_Confirm_RemoveContainer, what),
            DockerAction.Kill => Messages.Docker_Confirm_Kill,
            DockerAction.ForceRestart => Messages.Docker_Confirm_ForceRestart,
            _ => ""
        };
    }

    /// <summary>Action offered on a stack in its state (button greyed otherwise).</summary>
    public static bool IsAllowed(DockerStackDto stack, DockerAction action) => action switch
    {
        // All paused: docker start refuses a paused container; stop, kill or restart take it.
        DockerAction.Start => stack.Runnable && stack.State is not (DockerStackState.Running or DockerStackState.Paused),
        DockerAction.Stop or DockerAction.Restart or DockerAction.Kill or DockerAction.ForceRestart =>
            stack.Total > 0 && stack.State is DockerStackState.Running or DockerStackState.Partial or DockerStackState.Paused or DockerStackState.Failed,
        DockerAction.Update => stack.Runnable,
        // Stack without container: "Delete" removes its folder (compose.yaml and .env); otherwise docker compose down, files kept.
        DockerAction.Remove => stack.Total > 0 || stack.Directory.Length > 0,
        _ => false
    };

    /// <summary>
    ///     Action offered on a container in its state; update: only a service of a stack with a known folder. Paused: docker
    ///     start refuses it ("cannot start a paused container"), docker stop, kill and restart take it.
    /// </summary>
    public static bool IsAllowed(DockerContainerDto container, DockerAction action, DockerStackDto? stack) => action switch
    {
        DockerAction.Start => !container.IsRunning && container.State != "paused",
        DockerAction.Stop or DockerAction.Restart or DockerAction.Kill or DockerAction.ForceRestart =>
            container.IsRunning || container.State is "restarting" or "paused",
        DockerAction.Update => stack is { Runnable: true } && container.Service is { Length: > 0 },
        DockerAction.Remove => true,
        _ => false
    };

    /// <summary>Reason for refusing an action on a stack, null if it is allowed.</summary>
    public static string? Refusal(DockerStackDto stack, DockerAction action) => IsAllowed(stack, action)
        ? null
        : string.Format(CultureInfo.CurrentCulture, action is DockerAction.Start or DockerAction.Update && !stack.Runnable
            ? Messages.Docker_StackNoDirectory
            : Messages.Docker_ActionImpossible, ActionLabel(action), stack.Name);

    /// <summary>Reason for refusing an action on a container, null if it is allowed.</summary>
    public static string? Refusal(DockerContainerDto container, DockerAction action, DockerStackDto? stack) => IsAllowed(container, action, stack)
        ? null
        : action == DockerAction.Update
            ? Messages.Docker_UpdateStandalone
            : string.Format(CultureInfo.CurrentCulture, Messages.Docker_ActionImpossible, ActionLabel(action), container.Name);

    public static string StateLabel(DockerStackState state) => state switch
    {
        DockerStackState.Running => Messages.Docker_Stack_Running,
        DockerStackState.Partial => Messages.Docker_Stack_Partial,
        DockerStackState.Stopped => Messages.Docker_Stack_Stopped,
        DockerStackState.Paused => Messages.Docker_Stack_Paused,
        DockerStackState.Failed => Messages.Docker_Stack_Failed,
        _ => Messages.Docker_Stack_Empty
    };

    /// <summary>Shade of a stack badge: green when running, orange when partly or paused, red when failed, grey otherwise.</summary>
    public static string StackTone(DockerStackState state) => state switch
    {
        DockerStackState.Running => "running",
        DockerStackState.Partial or DockerStackState.Paused => "warning",
        DockerStackState.Failed => "error",
        _ => "stopped"
    };

    /// <summary>
    ///     Failed container: "unhealthy" health (shown as "failed"), restart loop or dead. It gives its state to its stack, even
    ///     if the others are running (the worst state wins).
    /// </summary>
    public static bool IsFailed(DockerContainerDto container)
    {
        ArgumentNullException.ThrowIfNull(container);
        return container.State is "restarting" or "dead" || container.Status.Contains("(unhealthy)", StringComparison.Ordinal);
    }

    /// <summary>State of a container in French ("en marche", "arrêté"…).</summary>
    public static string StateLabel(string state) => state switch
    {
        "running" => Messages.Docker_Container_Running,
        "paused" => Messages.Docker_Container_Paused,
        "restarting" => Messages.Docker_Container_Restarting,
        "created" => Messages.Docker_Container_Created,
        "dead" => Messages.Docker_Container_Dead,
        _ => Messages.Docker_Container_Exited
    };

    /// <summary>
    ///     docker ps status in French and short: "Up 6 hours (healthy)" becomes "depuis 6 h · sain", "Exited (0) 42 minutes ago"
    ///     "arrêté il y a 42 min" (the code only if non-zero); an unknown status stays as is.
    /// </summary>
    public static string StatusLabel(string? status)
    {
        var text = (status ?? "").Trim();
        var health = "";
        if (StatusSuffix().Match(text) is { Success: true } suffix)
        {
            health = suffix.Groups[1].Value switch
            {
                "healthy" => " · " + Messages.Docker_Status_Healthy,
                "unhealthy" => " · " + Messages.Docker_Status_Unhealthy,
                "health: starting" => " · " + Messages.Docker_Status_HealthStarting,
                "Paused" => " · " + Messages.Docker_Status_Paused,
                _ => ""
            };
            text = text[..suffix.Index].Trim();
        }

        if (text.StartsWith("Up ", StringComparison.Ordinal))
            return string.Format(CultureInfo.CurrentCulture, Messages.Docker_Status_Up, Duration(text[3..])) + health;
        if (StatusExited().Match(text) is { Success: true } exited)
            return exited.Groups[1].Value == "0"
                ? string.Format(CultureInfo.CurrentCulture, Messages.Docker_Status_ExitedOk, Duration(exited.Groups[2].Value))
                : string.Format(CultureInfo.CurrentCulture, Messages.Docker_Status_Exited, Duration(exited.Groups[2].Value), exited.Groups[1].Value);
        if (StatusRestarting().Match(text) is { Success: true } restarting)
            return string.Format(CultureInfo.CurrentCulture, Messages.Docker_Status_Restarting, restarting.Groups[1].Value);
        return text == "Created" ? Messages.Docker_Status_Created : text + health;
    }

    /// <summary>Docker duration (units.HumanDuration: "Less than a second", "About an hour", "6 hours", "12 days"…) abbreviated.</summary>
    private static string Duration(string text) => text.Trim() switch
    {
        "Less than a second" or "1 second" => Messages.Docker_Duration_Instant,
        "About a minute" => Messages.Docker_Duration_AboutMinute,
        "About an hour" => Messages.Docker_Duration_AboutHour,
        var other when other.Split(' ') is [var count, var unit] && int.TryParse(count, NumberStyles.None, CultureInfo.InvariantCulture, out var n) =>
            unit.TrimEnd('s') switch
            {
                "second" => string.Format(CultureInfo.CurrentCulture, Messages.Docker_Unit_Seconds, n),
                "minute" => string.Format(CultureInfo.CurrentCulture, Messages.Docker_Unit_Minutes, n),
                "hour" => string.Format(CultureInfo.CurrentCulture, Messages.Docker_Unit_Hours, n),
                "day" => string.Format(CultureInfo.CurrentCulture, Messages.Docker_Unit_Days, n),
                "week" => string.Format(CultureInfo.CurrentCulture, Messages.Docker_Unit_Weeks, n),
                "month" => string.Format(CultureInfo.CurrentCulture, Messages.Docker_Unit_Months, n),
                "year" => string.Format(CultureInfo.CurrentCulture, Messages.Docker_Unit_Years, n),
                _ => other
            },
        var other => other
    };

    [GeneratedRegex(@"\(([^()]*)\)$")]
    private static partial Regex StatusSuffix();

    [GeneratedRegex(@"^Exited \((-?\d+)\) (.+) ago$")]
    private static partial Regex StatusExited();

    [GeneratedRegex(@"^Restarting \((-?\d+)\)")]
    private static partial Regex StatusRestarting();

    /// <summary>Shade of a state: "running", "stopped", "warning".</summary>
    public static string Tone(string state) => state switch
    {
        "running" => "running",
        "restarting" or "paused" or "dead" => "warning",
        _ => "stopped"
    };

    /// <summary>"8080→80" (published on the VM) or "6379" (internal), "/udp" added for UDP.</summary>
    public static string PortLabel(DockerPortDto port)
    {
        var text = port.HostPort is { } host
            ? $"{host.ToString(CultureInfo.InvariantCulture)}→{port.ContainerPort.ToString(CultureInfo.InvariantCulture)}"
            : port.ContainerPort.ToString(CultureInfo.InvariantCulture);
        return port.Protocol == "tcp" ? text : $"{text}/{port.Protocol}";
    }

    /// <summary>Inventory search: name, image, stack, service, port, host (VM or datacenter), case-insensitive; empty: everything.</summary>
    public static bool Matches(DockerContainerDto container, string host, string? search)
    {
        if (string.IsNullOrWhiteSpace(search))
            return true;
        var words = search.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return words.All(word =>
            Contains(container.Name, word) || Contains(container.Image, word) || Contains(container.Stack, word) || Contains(container.Service, word)
            || Contains(host, word) || container.Ports.Any(p => PortLabel(p).Contains(word, StringComparison.Ordinal)));
    }

    private static bool Contains(string? text, string word) => text?.Contains(word, StringComparison.OrdinalIgnoreCase) == true;
}
