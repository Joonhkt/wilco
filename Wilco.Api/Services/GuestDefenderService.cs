using System.Globalization;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Auth;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>Windows Defender of a Windows VM: read the state, turn real-time protection off or back on.</summary>
public interface IGuestDefenderService
{
    /// <summary>State read by the QEMU agent (SSH key, without arming); unknown with its reason (VM powered off, agent missing, SSH key).</summary>
    Task<GuestDefenderDto> GetAsync(string datacenterId, int vmId, AppUser user, CancellationToken ct);

    /// <summary>Turns real-time protection off (false) or back on (true): arming first, then the command, audited (success and failure).</summary>
    Task<OperationResult> SetAsync(string datacenterId, int vmId, bool enable, AppUser user, CancellationToken ct);
}

/// <summary>Access to the SSH key for Defender: what prevents the command, and the command played on the VM's node.</summary>
internal interface IDefenderShell
{
    Task<string?> ProblemAsync(GuestContext context, CancellationToken ct);

    Task<NodeSshRun> RunAsync(GuestContext context, NodeSshCommand command, AppUser user, string argument, string? auditDetails, CancellationToken ct);
}

/// <summary>Defender through the node SSH key (the token does not have VM.GuestAgent.Unrestricted: a direct agent/exec is refused).</summary>
internal sealed class DefenderShell(NodeSshService ssh) : IDefenderShell
{
    public Task<string?> ProblemAsync(GuestContext context, CancellationToken ct) =>
        ssh.GuestProblemAsync(context, NodeSshRules.DefenderSince, ct);

    public Task<NodeSshRun> RunAsync(GuestContext context, NodeSshCommand command, AppUser user, string argument, string? auditDetails, CancellationToken ct) =>
        ssh.RunAsync(context.Datacenter, context.Guest.Node, command, user, static _ => Task.CompletedTask, ct, argument, auditDetails: auditDetails,
            auditGuest: auditDetails is null ? null : new NodeSshAuditGuest(context.Guest.VmId, context.Guest.Name, context.Guest.Type));
}

internal sealed class GuestDefenderService(IInventoryService inventory, IDefenderShell shell, IProxmoxClientFactory clients, ISettingsService settings, IAuditService audit) : IGuestDefenderService
{
    public async Task<GuestDefenderDto> GetAsync(string datacenterId, int vmId, AppUser user, CancellationToken ct)
    {
        var context = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        var guest = context.Guest;
        if (guest.Type != GuestType.Qemu)
            throw ApiException.Validation(Messages.Defender_NotWindows);
        var dto = new GuestDefenderDto { DatacenterId = datacenterId, VmId = vmId, Name = guest.Name };
        if (!guest.IsRunning)
            return dto with { Problem = Messages.Defender_NoAgent };
        if (await shell.ProblemAsync(context, ct) is { } problem)
            return dto with { Problem = problem };
        var run = await shell.RunAsync(context, NodeSshCommand.DefenderStatus, user, vmId.ToString(CultureInfo.InvariantCulture), null, ct);
        var reading = DefenderRules.Parse(run.Output);
        return run.Success && reading.State != DefenderState.Unknown
            ? dto with { State = reading.State, TamperProtected = reading.TamperProtected }
            : dto with { Problem = Why(run) };
    }

    public async Task<OperationResult> SetAsync(string datacenterId, int vmId, bool enable, AppUser user, CancellationToken ct)
    {
        var context = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        var guest = context.Guest;
        if (guest.Type != GuestType.Qemu)
            throw ApiException.Validation(Messages.Defender_NotWindows);
        // Arming checked right away (clear refusal in the window), then again by the command itself.
        await clients.EnsureNodeCommandArmedAsync(context.Datacenter, user, NodeSshCommand.DefenderSet, ct);
        if (!guest.IsRunning)
            throw ApiException.Validation(Messages.Defender_NoAgent);
        if (await shell.ProblemAsync(context, ct) is { } problem)
            throw ApiException.Validation(problem);
        var argument = DefenderRules.SetArgument(vmId, enable);
        if (argument is null || !DefenderRules.IsSetArgument(argument))
            throw ApiException.Validation(Messages.Defender_NotWindows);
        var run = await shell.RunAsync(context, NodeSshCommand.DefenderSet, user, argument,
            F(enable ? Messages.Defender_Audit_On : Messages.Defender_Audit_Off, guest.Name, vmId), ct);
        var reading = DefenderRules.Parse(run.Output);
        if (run.Success && DefenderRules.Reached(reading, enable))
            return new OperationResult();
        if (DefenderRules.BlockedByTamper(reading, enable))
            throw ApiException.Validation(Messages.Defender_Tamper);
        if (Timeout(run))
            return await RereadAsync(context, guest, enable, user, ct);
        throw ApiException.Validation(NoAgent(run) ? Messages.Defender_NoAgent : F(Messages.Defender_Failed, guest.Name, Detail(run)));
    }

    /// <summary>
    ///     The agent took too long to answer during the change (the change may have been applied): the state is re-read after a delay,
    ///     several times if needed; reached → success (with its audit line), otherwise timeout message (never "start the VM").
    /// </summary>
    private async Task<OperationResult> RereadAsync(GuestContext context, GuestSummary guest, bool enable, AppUser user, CancellationToken ct)
    {
        var delay = TimeSpan.FromSeconds(Math.Max(1, settings.GetInteger(DefenderSettings.RereadDelaySeconds)));
        var attempts = (int)Math.Max(0, settings.GetInteger(DefenderSettings.RereadAttempts));
        var reading = new DefenderReading(DefenderState.Unknown, false, false);
        for (var i = 0; i < attempts; i++)
        {
            await Task.Delay(delay, ct);
            var run = await shell.RunAsync(context, NodeSshCommand.DefenderStatus, user, guest.VmId.ToString(CultureInfo.InvariantCulture), null, ct);
            reading = run.Success ? DefenderRules.Parse(run.Output) : reading;
            if (!DefenderRules.Reached(reading, enable))
                continue;
            // The command was traced as failed (agent timeout): the change is indeed applied, hence this success line.
            await audit.LogAsync(user, enable ? AuditActions.GuestDefenderOn : AuditActions.GuestDefenderOff, AuditEntityTypes.FromGuest(guest.Type),
                guest.VmId.ToString(CultureInfo.InvariantCulture), new AuditContext
                {
                    EntityName = guest.Name, Datacenter = context.Datacenter,
                    Detail = enable
                        ? AuditDetail.Of(nameof(Messages.Defender_Audit_On), guest.Name, guest.VmId)
                        : AuditDetail.Of(nameof(Messages.Defender_Audit_Off), guest.Name, guest.VmId)
                });
            return new OperationResult();
        }

        throw ApiException.Validation(F(Messages.Defender_Timeout, guest.Name, StateText(reading.State)));
    }

    private static string StateText(DefenderState state) => state switch
    {
        DefenderState.Active => Messages.Defender_State_Active,
        DefenderState.Disabled => Messages.Defender_State_Disabled,
        _ => Messages.Defender_State_Unknown
    };

    private static bool Timeout(NodeSshRun run) => DefenderRules.IsAgentTimeout(run.ExitCode, $"{run.Stderr} {run.Error}");

    private static bool NoAgent(NodeSshRun run) =>
        !Timeout(run) && (DefenderRules.IsAgentExit(run.ExitCode) || $"{run.Stderr} {run.Error}".Contains("guest agent", StringComparison.OrdinalIgnoreCase));

    private static string Detail(NodeSshRun run) => run.Stderr.Trim() is { Length: > 0 } stderr ? stderr
        : run.ExitCode == 5 ? Messages.Defender_SilentRefusal
        : string.IsNullOrWhiteSpace(run.Error) ? Messages.Defender_NoReason : run.Error;

    private static string Why(NodeSshRun run) =>
        Timeout(run) ? Messages.Defender_AgentSlow : NoAgent(run) ? Messages.Defender_NoAgent : run.ExitCode == 3 ? Messages.Defender_NotWindows : F(Messages.Defender_Unreadable, Detail(run));
}
