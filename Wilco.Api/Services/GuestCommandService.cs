using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Auth;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using Wilco.Connecteur.Zone;
using Wilco.Contrats;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>
///     Free command in a VM (QEMU agent) or a container (pct exec), through the node SSH key ("guest-run"): never on the
///     node. Arming first, limits from the settings (duration, output, length), audit of the command, its code, its duration and its bounded
///     output (success and failure; a refusal before any launch too).
/// </summary>
public interface IGuestCommandService
{
    Task<GuestCommandResultDto> RunAsync(string datacenterId, int vmId, GuestCommandRequest request, AppUser user, CancellationToken ct);

    /// <summary>
    ///     "Last errors" from the log of the VM or the container: a fixed read command, chosen according to the system
    ///     (<see cref="GuestErrorsRules" />), run like <see cref="RunAsync" /> (arming, audit); secrets masked in the output.
    /// </summary>
    Task<GuestCommandResultDto> ReadErrorsAsync(string datacenterId, int vmId, AppUser user, CancellationToken ct);

    /// <summary>
    ///     Restarts a service of the catalog (<see cref="ServicesVm" />, setting "Services that can be restarted in a VM") in a powered-on
    ///     VM: an action from the connector catalog, never
    ///     a command line; the connector chooses the command according to the system it reads itself. Audited (success and failure).
    /// </summary>
    Task RestartServiceAsync(string datacenterId, int vmId, string service, AppUser user, CancellationToken ct);
}

/// <summary>Access to the SSH key for a command: what prevents it, and the command played on the guest's node.</summary>
internal interface IGuestCommandShell
{
    Task<string?> ProblemAsync(GuestContext context, CancellationToken ct);

    Task<NodeSshRun> RunAsync(GuestContext context, AppUser user, string argument, string auditDetails, CancellationToken ct);
}

/// <summary>Through the node SSH key: the Proxmox token does not have VM.GuestAgent.Unrestricted (a direct agent/exec is refused).</summary>
internal sealed class GuestCommandShell(NodeSshService ssh) : IGuestCommandShell
{
    public Task<string?> ProblemAsync(GuestContext context, CancellationToken ct) =>
        ssh.GuestProblemAsync(context, GuestCommandRules.Since, ct);

    public Task<NodeSshRun> RunAsync(GuestContext context, AppUser user, string argument, string auditDetails, CancellationToken ct) =>
        ssh.RunAsync(context.Datacenter, context.Guest.Node, NodeSshCommand.GuestRun, user, static _ => Task.CompletedTask, ct, argument,
            auditDetails: auditDetails, auditGuest: new NodeSshAuditGuest(context.Guest.VmId, context.Guest.Name, context.Guest.Type));
}

internal sealed class GuestCommandService(IInventoryService inventory, IGuestCommandShell shell, IProxmoxClientFactory clients, ISettingsService settings,
    IAuditService audit) : IGuestCommandService
{
    public async Task<GuestCommandResultDto> ReadErrorsAsync(string datacenterId, int vmId, AppUser user, CancellationToken ct)
    {
        var context = await inventory.FindFreshGuestAsync(datacenterId, vmId, ct);
        // The system comes from the VM configuration (ostype), never from the request: Windows receives PowerShell, the rest journalctl.
        string? osType = null;
        if (context.Guest is { Type: GuestType.Qemu, IsRunning: true })
        {
            // No agent to run it: said without sending anything, and without a failure in the audit at each opening of the logs.
            if (await AgentMissingAsync(context, ct))
                throw new GuestAgentAbsentException(F(Messages.GuestCommand_NoAgent, $"VM {context.Guest.VmId} {context.Guest.Name}"));
            osType = GuestConfigParser.Parse(context.Guest.Type, await clients.RawConfigAsync(context, ct)).OsType;
        }

        var windows = GuestErrorsRules.IsWindows(context.Guest.Type, osType);
        var command = GuestErrorsRules.CommandFor(context.Guest.Type, osType, settings.GetInteger(GuestCommandSettings.ErrorLines));
        var result = await RunAsync(datacenterId, vmId, new GuestCommandRequest { Command = command }, user, ct);
        // Windows: the agent sometimes returns the OEM code page (850), seen byte by byte by the node script ("suivantÿ: "); Linux returns UTF-8.
        // Linux: the real reason in plain terms when nothing is readable (SELinux of the QEMU agent, no log), instead of the command's mark.
        var output = windows ? GuestTextDecoder.Repair(result.Output) : GuestErrorsRules.Explain(result.Output);
        return result with { Output = AiExplainRules.RedactSecrets(output) };
    }

    /// <summary>Proxmox itself says that no agent answers in the VM (500); a right missing for this reading or a cut says nothing about the agent.</summary>
    private async Task<bool> AgentMissingAsync(GuestContext context, CancellationToken ct)
    {
        try
        {
            await clients.CreateReader(context.Datacenter).GetAsync<JsonElement>($"{context.Path}/agent/get-osinfo", null, settings.AgentTimeout(), ct);
            return false;
        }
        catch (ProxmoxApiException ex) when (ex.ProxmoxStatus == 500)
        {
            return true;
        }
        catch (Exception ex) when (ex is ApiException or HttpRequestException || (ex is OperationCanceledException && !ct.IsCancellationRequested))
        {
            return false;
        }
    }

    public async Task RestartServiceAsync(string datacenterId, int vmId, string service, AppUser user, CancellationToken ct)
    {
        var context = await inventory.FindFreshGuestAsync(datacenterId, vmId, ct);
        var guest = context.Guest;
        var place = $"VM {guest.VmId} {guest.Name}";
        // Failure by default (cancellation, connector cut): only an action that came back without error is audited as successful.
        string? failure = F(Messages.Docker_Interrupted, service);
        try
        {
            if (guest.Type != GuestType.Qemu || guest.IsTemplate)
                throw ApiException.Validation(Messages.GuestCommand_NotGuest);
            if (!guest.IsRunning)
                throw ApiException.Validation(F(Messages.GuestCommand_NotRunning, place));
            if (CatalogueVm.Commande(service, false, ServicesVm.Lire(settings.GetText(ZoneSettings.VmServices))) is null)
                throw ApiException.Validation(Messages.GuestCommand_Invalid);
            await clients.GesteVmAsync(context.Datacenter, user,
                new Geste(GestesVm.RedemarrerService, CatalogueVm.RedemarrerService(guest.Node, guest.VmId, service)), ct);
            failure = null;
        }
        catch (Exception ex) when (ex is ApiException or ProxmoxApiException)
        {
            failure = ex.Message;
            throw;
        }
        finally
        {
            await audit.LogAsync(user, AuditActions.GuestRestartService, AuditEntityTypes.FromGuest(guest.Type),
                guest.VmId.ToString(CultureInfo.InvariantCulture), new AuditContext
                {
                    EntityName = guest.Name, Datacenter = context.Datacenter, Success = failure is null,
                    Detail = failure is null ? AuditDetail.Of(nameof(Messages.GuestCommand_Audit), service)
                        : AuditDetail.Failure(AuditDetail.Of(nameof(Messages.GuestCommand_Audit), service), failure)
                });
        }
    }

    public async Task<GuestCommandResultDto> RunAsync(string datacenterId, int vmId, GuestCommandRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var context = await inventory.FindFreshGuestAsync(datacenterId, vmId, ct);
        var guest = context.Guest;
        var command = request.Command ?? "";
        var shown = GuestCommandRules.TruncateUtf8(command, settings.GetInteger(GuestCommandSettings.MaxCommandBytes));
        var place = $"{(guest.Type == GuestType.Lxc ? "CT" : "VM")} {guest.VmId} {guest.Name}";

        // Under "Production arming by passkey", the exact command is signed: a test datacenter does not offer it (refusal up front, before
        // any step); elsewhere the veto judges the real command against the signed scope, the pre-check without a command would wrongly refuse it.
        var passkey = settings.GetBoolean(ZoneSettings.ProductionPasskey);
        // The cleanup of a template, always the same text, is judged with its template, on a test datacenter too.
        if (passkey && context.Datacenter.Protection == DatacenterProtection.Test && command != ReadyTemplateRules.CleanCommand)
            throw await RefuseAsync(ApiException.Forbidden(Messages.GuestCommand_PasskeyOnTest));
        // Arming first: refused, nothing is run (the veto traces its refusal).
        if (!passkey)
            await clients.EnsureNodeCommandArmedAsync(context.Datacenter, user, NodeSshCommand.GuestRun, ct);
        var seconds = settings.GetInteger(GuestCommandSettings.MaxSeconds);
        var maxOutput = (int)Math.Clamp(settings.GetInteger(GuestCommandSettings.MaxOutputBytes), 1, GuestCommandRules.MaxOutputBytes);
        if (GuestCommandRules.Problem(command, settings.GetInteger(GuestCommandSettings.MaxCommandBytes)) is { } problem)
            throw await RefuseAsync(ApiException.Validation(problem));
        if (guest.IsTemplate || guest.Type is not (GuestType.Qemu or GuestType.Lxc))
            throw await RefuseAsync(ApiException.Validation(Messages.GuestCommand_NotGuest));
        if (!guest.IsRunning)
            throw await RefuseAsync(ApiException.Validation(F(Messages.GuestCommand_NotRunning, place)));
        if (await shell.ProblemAsync(context, ct) is { } blocked)
            throw await RefuseAsync(ApiException.Validation(blocked));
        if (GuestCommandRules.Argument(guest.Type, vmId, seconds, maxOutput, command) is not { } argument)
            throw await RefuseAsync(ApiException.Validation(Messages.GuestCommand_Invalid));

        var started = Stopwatch.GetTimestamp();
        NodeSshRun run;
        try
        {
            run = await shell.RunAsync(context, user, argument, F(Messages.GuestCommand_Audit, command), ct);
        }
        catch (Exception ex) when (ex is TimeoutException || (ex is OperationCanceledException && !ct.IsCancellationRequested))
        {
            // API-side timeout exceeded (node that does not hand back control): audited as a failure by the SSH key.
            throw ApiException.InvalidState(F(Messages.GuestCommand_Failed, place, F(Messages.GuestCommand_NoAnswer, seconds + GuestCommandRules.MarginSeconds)));
        }

        if (!run.Success)
            throw ApiException.InvalidState(F(Messages.GuestCommand_Failed, place, run.Error));
        var output = GuestCommandRules.ReadOutput(run.Output, maxOutput);
        // Nothing was sent (refusal by the script, audited as a failure): told as coming from wilco, never as a code from the command.
        if (!output.Launched)
            throw output.ExitCode == GuestCommandRules.NotOnNodeExitCode
                ? ApiException.Validation(F(Messages.GuestCommand_NotOnNode, place, guest.Node))
                : new GuestAgentAbsentException(F(Messages.GuestCommand_NoAgent, place));
        // guest-exec blocked by the qemu-ga config: French message with the remedy, not the raw sentence from the agent.
        if (output.ExitCode != 0 && GuestCommandRules.ExecDisabled(output.Text))
            throw ApiException.Validation(F(Messages.GuestCommand_ExecDisabled, place));
        return new GuestCommandResultDto
        {
            Target = place, ExitCode = output.ExitCode, TimedOut = output.TimedOut, Output = output.Text, Truncated = output.Truncated,
            Seconds = Math.Round(Stopwatch.GetElapsedTime(started).TotalSeconds, 1)
        };

        async Task<ApiException> RefuseAsync(ApiException refusal)
        {
            await audit.LogAsync(user, AuditActions.GuestCommand, AuditEntityTypes.FromGuest(guest.Type), guest.VmId.ToString(CultureInfo.InvariantCulture),
                new AuditContext
                {
                    EntityName = guest.Name, Datacenter = context.Datacenter, Success = false,
                    Detail = AuditDetail.Failure(AuditDetail.Of(nameof(Messages.GuestCommand_Audit), shown), refusal.Message)
                });
            return refusal;
        }
    }
}
