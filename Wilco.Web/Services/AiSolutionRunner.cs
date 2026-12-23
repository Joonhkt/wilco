using System.Globalization;
using Entities.Constants;
using Entities.Interfaces;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;

namespace Wilco.Services;

/// <summary>
///     VM or container that "Apply the proposed solution" would act on (that of the explained task, log or alert);
///     <paramref name="AfterFailedShutdown" />: the explained task is a "Shut down" that got no response (the confirmation says so);
///     <paramref name="TaskStartedAt" />: start of the explained task (a task older than the creation of the VM does not concern it).
/// </summary>
public sealed record AiSolutionTarget(string DatacenterId, string DatacenterName, int VmId, string Name, string? Node, bool AfterFailedShutdown = false,
    DateTimeOffset? TaskStartedAt = null);

/// <summary>
///     "Apply the proposed solution": the action known to wilco that the AI proposed goes through the usual door
///     (<see cref="GuestActionRunner.RunAsync(ConfirmDialogRequest, Func{Task{ApiResponse{OperationResult}}}, string)" />): a single confirmation that recalls the targeted datacenter and offers to arm it, then
///     the API, which rechecks rights and state and audits success as well as failure. The machine is read again first: its type (VM or
///     container, even for a vzdump), its name, its node, and the person's rights on it (button hidden without them).
/// </summary>
internal sealed class AiSolutionRunner(IProxmoxApiClient api, GuestActionRunner runner, AccessState access, RouteResolver routes, AiTerminalHandoff terminals)
{
    /// <summary>Label of the action, the same as its button (Start, Shut down, Force stop, Restart, Unlock).</summary>
    public static string Label(AiSolutionAction action) => action switch
    {
        AiSolutionAction.Start => ActionWords.Of(PowerAction.Start),
        AiSolutionAction.Shutdown => ActionWords.Of(PowerAction.Shutdown),
        AiSolutionAction.Stop => ActionWords.Of(PowerAction.Stop),
        AiSolutionAction.Reboot => ActionWords.Of(PowerAction.Reboot),
        _ => Messages.Ui_AiSolution_Unlock
    };

    /// <summary>Button text: "Solution: Force stop".</summary>
    public static string ButtonText(AiSolutionAction action) => string.Format(CultureInfo.CurrentCulture, Messages.Ui_AiSolution_Button, Label(action));

    /// <summary>Button icon, that of the action (CommandIcons); the open padlock for Unlock.</summary>
    public static string ButtonIcon(AiSolutionAction action) => action switch
    {
        AiSolutionAction.Start => CommandIcons.Start,
        AiSolutionAction.Shutdown => CommandIcons.Shutdown,
        AiSolutionAction.Stop => CommandIcons.Stop,
        AiSolutionAction.Reboot => CommandIcons.Reboot,
        _ => "bi-unlock"
    };

    /// <summary>Button color, that of the action (ActionTones): red for Force stop, green for Start, blue for Restart.</summary>
    public static string ButtonCss(AiSolutionAction action) => ActionTones.Css(action switch
    {
        AiSolutionAction.Start => ActionTones.Of(PowerAction.Start),
        AiSolutionAction.Shutdown => ActionTones.Of(PowerAction.Shutdown),
        AiSolutionAction.Stop => ActionTones.Of(PowerAction.Stop),
        AiSolutionAction.Reboot => ActionTones.Of(PowerAction.Reboot),
        _ => ActionTone.Neutral
    });

    /// <summary>VM or container of a Proxmox task (qm*, vz*, pct*, vzdump); null for a node or PBS task.</summary>
    public static AiSolutionTarget? ForTask(TaskDto? task) =>
        task is null || AiSolutionRules.GuestVmId(task) is not { } vmId
            ? null
            : new AiSolutionTarget(task.DatacenterId, task.DatacenterName, vmId, task.TargetName ?? vmId.ToString(CultureInfo.InvariantCulture), task.Node,
                GuestPowerRules.IsShutdownTask(task.Type) && task.State is TaskState.Error, task.StartedAt);

    /// <summary>VM of an alert (Health, client page) that carries its no.; null otherwise.</summary>
    public static AiSolutionTarget? ForGuest(string? datacenterId, string? datacenterName, int? vmId, string? name) =>
        datacenterId is { Length: > 0 } dc && vmId is > 0
            ? new AiSolutionTarget(dc, datacenterName ?? dc, vmId.Value, name ?? vmId.Value.ToString(CultureInfo.InvariantCulture), null)
            : null;

    /// <summary>
    ///     The machine read again if the person can apply the action to it (power, or "Configure" to unlock, like the API) and if it has a
    ///     point (VM created before the task, state that accepts it); null otherwise: the button stays hidden.
    /// </summary>
    public async Task<GuestDetailDto?> CanApplyAsync(AiSolutionTarget target, AiSolutionAction action)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (access.IsViewingAs)
            return null;
        try
        {
            target = await ResolvedAsync(target);
            var guest = (await api.GetGuestAsync(target.DatacenterId, target.VmId)).Data;
            return guest is not null && guest.Allows(AiSolutionRules.Capability(action)) && AiSolutionRules.Applies(action, guest, target.TaskStartedAt) ? guest : null;
        }
        catch (HttpRequestException)
        {
            return null;
        }
    }

    /// <summary>
    ///     Actions the person can run now on the machine (right, state), read only once: only those are sent to the AI;
    ///     none in "view as" or if the machine cannot be read.
    /// </summary>
    public async Task<IReadOnlyList<AiSolutionAction>> AllowedAsync(AiSolutionTarget target, IReadOnlyList<AiSolutionAction> actions)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(actions);
        if (access.IsViewingAs || actions.Count == 0)
            return [];
        try
        {
            target = await ResolvedAsync(target);
            var guest = (await api.GetGuestAsync(target.DatacenterId, target.VmId)).Data;
            return guest is null
                ? []
                : [.. actions.Distinct().Where(a => guest.Allows(AiSolutionRules.Capability(a)) && AiSolutionRules.Applies(a, guest, target.TaskStartedAt))];
        }
        catch (HttpRequestException)
        {
            return [];
        }
    }

    /// <summary>Target kept with the conversation (reopened as a page); without the time of the task or the unanswered "Shut down".</summary>
    public static AiTargetRef Ref(AiSolutionTarget target) => new(target.DatacenterId, target.DatacenterName, target.VmId, target.Name, target.Node);

    public static AiSolutionTarget From(AiTargetRef target) => new(target.DatacenterId, target.DatacenterName, target.VmId, target.Name, target.Node);

    /// <summary>Address of a proposed screen: Health, Proxmox tasks, VM page, datacenter (the last two with a target).</summary>
    public static string? Href(AiScreen screen, AiSolutionTarget? target) => screen switch
    {
        AiScreen.Health => "/health",
        AiScreen.Tasks => "/tasks?tab=proxmox",
        AiScreen.Guest when target is not null => $"/datacenters/{Uri.EscapeDataString(target.DatacenterId)}/vms/{target.VmId}",
        AiScreen.Datacenter when target is not null => $"/datacenters/{Uri.EscapeDataString(target.DatacenterId)}",
        _ => null
    };

    /// <summary>Target of a Health alert: its link names the datacenter ("/datacenters/labo/vms/104"), the API wants the identifier.</summary>
    private async Task<AiSolutionTarget> ResolvedAsync(AiSolutionTarget target) =>
        target with { DatacenterId = await routes.DatacenterIdAsync(target.DatacenterId) };

    /// <summary>Runs the action after the confirmation; null if it was cancelled or refused.</summary>
    public async Task<OperationResult?> ApplyAsync(AiSolutionTarget target, AiSolutionAction action)
    {
        ArgumentNullException.ThrowIfNull(target);
        target = await ResolvedAsync(target);
        var guest = (await api.GetGuestAsync(target.DatacenterId, target.VmId)).Data?.Summary;
        var name = guest?.Name ?? target.Name;
        var kind = guest?.Type == GuestType.Lxc ? "CT" : "VM";
        var protection = (await api.GetDatacenterAsync(target.DatacenterId)).Data?.Protection ?? DatacenterProtection.Production;
        var scope = string.Format(CultureInfo.CurrentCulture, Messages.Ui_AiSolution_Scope, kind, target.VmId, name);
        if ((guest?.Node ?? target.Node) is { Length: > 0 } node)
            scope = string.Format(CultureInfo.CurrentCulture, Messages.Ui_AiSolution_ScopeOn, scope, node);
        var where = new OperationTarget(new DatacenterRef(target.DatacenterId, target.DatacenterName, protection), scope, Passkey: PasskeyPlan.ForAudits([AuditActions.GuestUnlock, AuditActions.Start, AuditActions.Shutdown, AuditActions.Reboot, AuditActions.Stop], guest?.Type == GuestType.Lxc ? AuditEntityTypes.Container : AuditEntityTypes.VirtualMachine, count: 1));
        var label = Label(action);
        var title = string.Format(CultureInfo.CurrentCulture, Messages.Ui_Power_Title, label, name);
        if (action == AiSolutionAction.Unlock)
            return await runner.RunAsync(
                new ConfirmDialogRequest(title, string.Format(CultureInfo.CurrentCulture, Messages.Ui_AiSolution_UnlockMessage, name), label,
                    Target: where, Icon: CommandIcons.Arm),
                () => api.UnlockGuestAsync(target.DatacenterId, target.VmId), $"{label} — {name}");

        var power = action switch
        {
            AiSolutionAction.Start => PowerAction.Start,
            AiSolutionAction.Shutdown => PowerAction.Shutdown,
            AiSolutionAction.Stop => PowerAction.Stop,
            _ => PowerAction.Reboot
        };
        var message = power switch
        {
            PowerAction.Shutdown => Messages.Ui_Power_ShutdownInfo,
            // After an unanswered "Shut down", "Prefer Shut down" makes no sense: the confirmation says why we force.
            PowerAction.Stop => target.AfterFailedShutdown ? Messages.Ui_Power_StopAfterShutdown : Messages.Ui_Power_StopWarning,
            _ => string.Format(CultureInfo.CurrentCulture, Messages.Ui_Power_Confirm, label, name)
        };
        return await runner.RunAsync(
            new ConfirmDialogRequest(title, message, label, Danger: power is PowerAction.Shutdown or PowerAction.Stop or PowerAction.Reboot, Target: where,
                Icon: CommandIcons.Power(power), Tone: ActionTones.Of(power)),
            () => api.PowerAsync(target.DatacenterId, target.VmId, power), $"{label} — {name}");
    }

    // --- Proposed command: ready terminal, "Run" for a read ---

    /// <summary>
    ///     What a proposed command allows here, read again against the machine and the person's rights: where it runs, the ready terminal (node
    ///     shell; container terminal, or VM terminal with a serial port), otherwise the Console tab, and "Run" for a read from the whitelist.
    /// </summary>
    public async Task<AiCommandOptions> CommandOptionsAsync(AiSolutionTarget? target, string command)
    {
        ArgumentNullException.ThrowIfNull(command);
        var where = AiCommandRules.Where(command, target is not null, hasNode: false);
        var none = new AiCommandOptions(where, null, null, null, false, "", "");
        if (target is null || access.IsViewingAs || !AiCommandRules.CanType(command))
            return none;
        try
        {
            target = await ResolvedAsync(target);
            if ((await api.GetGuestAsync(target.DatacenterId, target.VmId)).Data is not { } guest)
                return none;
            var summary = guest.Summary;
            var console = guest.Allows(Capabilities.VmConsole);
            // "Run" reads /etc in the guest or on the node: "VM command" on the VM.
            var readOnly = AiCommandRules.IsReadOnly(command, where) && guest.Allows(Capabilities.VmCommand);
            var dc = Uri.EscapeDataString(target.DatacenterId);
            if (where == AiCommandWhere.Host)
            {
                var shell = access.CanOnDatacenter(Capabilities.NodesMaintenance, target.DatacenterId) && summary.Node is { Length: > 0 };
                return new AiCommandOptions(where, shell ? Text.T("Ouvrir dans le shell de {0}", summary.Node) : null,
                    shell ? $"/datacenters/{dc}/nodes/{Uri.EscapeDataString(summary.Node)}" : null, null, shell && console && readOnly, summary.Node,
                    Text.T("Nœud {0}", summary.Node));
            }

            var consoleHref = console ? $"/datacenters/{dc}/vms/{target.VmId}?tab=console" : null;
            var terminal = console && summary.IsRunning && (summary.Type == GuestType.Lxc || guest.HasSerial);
            return new AiCommandOptions(where, terminal ? Text.T("Ouvrir dans le terminal de {0}", summary.Name) : null, terminal ? consoleHref : null,
                terminal ? null : consoleHref, console && summary.IsRunning && readOnly, summary.Name,
                string.Format(CultureInfo.CurrentCulture, Messages.Ui_AiSolution_ScopeOn,
                    string.Format(CultureInfo.CurrentCulture, Messages.Ui_AiSolution_Scope, summary.Type == GuestType.Lxc ? "CT" : "VM", target.VmId, summary.Name), summary.Node));
        }
        catch (HttpRequestException)
        {
            return none;
        }
    }

    /// <summary>
    ///     Ready terminal: the command is handed to the terminal (<see cref="AiTerminalHandoff" />), which writes it after connecting, without Enter; false if
    ///     it cannot be typed as is. The terminal page opens next (same rights, same audit as its usual opening).
    /// </summary>
    public async Task<bool> OfferTerminalAsync(AiSolutionTarget target, AiCommandOptions options, string command, long? conversationId)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(options);
        target = await ResolvedAsync(target);
        return options.Where == AiCommandWhere.Host
            ? terminals.Offer(target.DatacenterId, options.Place, null, command, conversationId)
            : terminals.Offer(target.DatacenterId, null, target.VmId, command, conversationId);
    }

    /// <summary>
    ///     "Run" a read: a single confirmation, which shows the exact command and where it runs, with the arming of the datacenter; then
    ///     the API, which rechecks the whitelist (the node too), the rights, and audits. Null: cancelled or refused.
    /// </summary>
    public async Task<AiCommandRunDto?> RunCommandAsync(AiSolutionTarget target, AiCommandOptions options, string command, long conversationId)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(options);
        target = await ResolvedAsync(target);
        var protection = (await api.GetDatacenterAsync(target.DatacenterId)).Data?.Protection ?? DatacenterProtection.Production;
        var where = new OperationTarget(new DatacenterRef(target.DatacenterId, target.DatacenterName, protection), options.Scope, Detail: command, Passkey: PasskeyPlan.ForCodes([new OperationCode(OperationObjects.Vm, 90), new OperationCode(OperationObjects.Lxc, 90), new OperationCode(OperationObjects.Host, 90)]));
        var label = Text.T("Lancer la commande");
        return await runner.RunClientAsync(
            new ConfirmDialogRequest(label, Text.T("« {0} » sera lancée telle quelle ({1}) : une lecture, rien n'est modifié. La sortie s'affiche sous la solution.", command,
                options.Where == AiCommandWhere.Host ? Text.T("sur le nœud {0}", options.Place) : Text.T("dans {0}", options.Place)), Text.T("Lancer"),
                Target: where, Icon: "bi-play"),
            () => api.RunAiCommandAsync(target.DatacenterId, target.VmId, new AiCommandRequest { ConversationId = conversationId, Command = command }),
            label, Text.T("Commande lancée"));
    }
}

/// <summary>
///     What a proposed command allows: <see cref="TerminalLabel" /> and <see cref="TerminalHref" /> (ready terminal), <see cref="ConsoleHref" />
///     (Console tab instead, without a text terminal), <see cref="CanRun" /> ("Run" a read), <see cref="Place" /> (node, or VM name), <see cref="Scope" /> (target of the
///     confirmation).
/// </summary>
public sealed record AiCommandOptions(AiCommandWhere Where, string? TerminalLabel, string? TerminalHref, string? ConsoleHref, bool CanRun, string Place, string Scope);
