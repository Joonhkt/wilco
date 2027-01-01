using System.Globalization;
using System.Text.Json;
using Entities.Constants;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;

namespace Wilco.Api.Services;

/// <summary>
///     Client page "operator view": large buttons ("Restart the application", "Restart the VPN" at level 1; "Restart all", "Stop
///     everything", "Force stop", "Start all" at level 2), lock of the client during an operation, .rdp file of a VM. Each
///     large button requires its function on the whole client, its datacenter armed and no operation in progress; every refusal and every launch
///     is recorded in the client's name. The restarts are Semaphore tasks tracked like the catalogue operations; the sequences
///     go VM by VM through <see cref="IGuestOperationsService" /> (database then application, reverse order for stopping).
/// </summary>
public interface IClientActionsService
{
    Task<ClientActionResultDto> RunAsync(string code, ClientActionKind action, string? confirmCode, AppUser user, EffectiveAccessDto access, CancellationToken ct);

    /// <summary>Operation in progress on the client (page banner, read again as long as it lasts).</summary>
    Task<ClientLockStateDto> GetLockAsync(string code, EffectiveAccessDto access, CancellationToken ct);

    /// <summary>.rdp file of a client VM ("Guacamole" on the client or the VM): address read by the QEMU agent, never a password.</summary>
    Task<ClientRdpFileDto> GetRdpFileAsync(string code, int vmId, AppUser user, EffectiveAccessDto access, CancellationToken ct);
}

internal sealed partial class ClientsService : IClientActionsService
{
    private const string CodeVariable = "client_code";

    // =========================================================================================== Gros boutons

    public async Task<ClientActionResultDto> RunAsync(string code, ClientActionKind action, string? confirmCode, AppUser user, EffectiveAccessDto access,
        CancellationToken ct)
    {
        var capability = ClientOperatorRules.IsLevel2(action) ? Capabilities.ClientsUpdate : Capabilities.ClientsOperate;
        var (client, view) = await VisibleForWriteAsync(code, user, access, capability, ct);
        // A large button acts on the whole client: an "A VM" scope is not enough.
        if (view.Partial || !ClientRules.CoversClient(access.Grants, capability, client))
            throw await DeniedAsync(user, client, capability, null);
        var datacenter = await RequireClientDatacenterAsync(user, client, null, ct);
        var what = ActionTitle(action);
        if (client.IsDestroyed)
            throw await ActionRefusedAsync(user, client, datacenter, action, what, ApiException.Conflict(string.Format(CultureInfo.CurrentCulture, Messages.ClientOps_Error_Destroyed, client.Name)));
        // Cutting off the whole client: code typed again, like the catalogue operations that require retyping.
        if (ClientOperationRules.RequiresRetype(ClientOperatorRules.Confirmation(action))
            && !ConfirmNameRules.Matches(confirmCode, client.Code))
        {
            throw await ActionRefusedAsync(user, client, datacenter, action, what,
                ApiException.ConfirmationRequired(string.Format(CultureInfo.CurrentCulture, Messages.ClientOps_Error_Retype, client.Code)));
        }

        if (!arming.IsArmed(user.ArmingId, datacenter))
        {
            throw await ActionRefusedAsync(user, client, datacenter, action, what,
                ApiException.Locked(string.Format(CultureInfo.CurrentCulture, Messages.Error_Datacenter_Locked, datacenter.Name), datacenter.Name));
        }

        // Reserved for the time of the launch: two clicks in the same second do not launch two tasks.
        using var reservation = sequences.TryReserve(client.Code)
                                ?? throw await ActionRefusedAsync(user, client, datacenter, action, what, LaunchRefusal(client));
        if (await locks.FindAsync(client, datacenter, ct) is { } running)
            throw await ActionRefusedAsync(user, client, datacenter, action, what, ClientLocks.Refusal(client, running));

        return ClientOperatorRules.IsSequence(action)
            ? await StartSequenceAsync(client, datacenter, action, what, user, access, ct)
            : await RelaunchAsync(client, datacenter, action, what, user, ct);
    }

    /// <summary>Restart through a Semaphore template (application services, VPN), launched with the client's environment and tracked like an
    /// operation.</summary>
    private async Task<ClientActionResultDto> RelaunchAsync(ClientDto client, DatacenterRecord datacenter, ClientActionKind action, string what, AppUser user,
        CancellationToken ct)
    {
        var setting = action == ClientActionKind.RelaunchVpn ? ClientsOperatorSettings.VpnRelaunchTemplate : ClientsOperatorSettings.RelaunchTemplate;
        int environment, project;
        try
        {
            (environment, project) = await RequireLaunchableAsync(client, datacenter, ct);
        }
        catch (ApiException ex)
        {
            throw await ActionRefusedAsync(user, client, datacenter, action, what, ex);
        }

        if (await checkTasks.TemplateAsync(project, setting, ct) is not { } template)
            throw await ActionRefusedAsync(user, client, datacenter, action, what, ApiException.Validation(ClientCheckMessages.TemplateMissing(setting, project)));

        var variables = JsonSerializer.Serialize(new Dictionary<string, string> { [CodeVariable] = client.Code });
        SemaphoreTaskDto task;
        try
        {
            // Neither the launch nor its tracking row is cut by an abandoned request, like the catalogue operations.
            task = await StartTaskAsync(project, template.Id, environment, variables, null, CancellationToken.None);
        }
        catch (ApiException ex)
        {
            await audit.LogAsync(user, AuditActions.ClientRun, AuditEntityTypes.Client, client.Code, new AuditContext
            {
                EntityName = client.Name, Datacenter = datacenter, Success = false,
                Detail = AuditDetail.Of(nameof(Messages.AuditText_Client_RunNotLaunched), what, template.Name, ex.Message)
            });
            throw;
        }

        var operation = new ClientOperationDto
        {
            Id = 0, ProjectId = project, TemplateId = template.Id, TemplateName = template.Name, Label = what, Category = ClientOperationCategory.Maintenance,
            Capability = Capabilities.ClientsOperate
        };
        var row = await RecordRunAsync(client, datacenter, ClientRunKind.Action, operation, task, environment, user, [], null, CancellationToken.None);
        await TraceLaunchAsync(user, AuditActions.ClientRun, client, datacenter, template.Name, task, row,
            RunDetail(nameof(Messages.ClientOps_Audit_Launched), what, template.Name, task.Id, []));
        return new ClientActionResultDto
        {
            Action = action, Run = row.ToDto(canStop: true),
            Message = row.LaunchUnknown ? row.Message! : string.Format(CultureInfo.CurrentCulture, Messages.ClientActions_Launched, what, task.Id)
        };
    }

    /// <summary>
    ///     Sequence on the client's VMs: reserved (only one at a time per client), recorded, then run in the background VM by VM; each VM waits for the
    ///     previous one's task to end. The page lock follows the progress.
    /// </summary>
    private async Task<ClientActionResultDto> StartSequenceAsync(ClientDto client, DatacenterRecord datacenter, ClientActionKind action, string what,
        AppUser user, EffectiveAccessDto access, CancellationToken ct)
    {
        var dc = await ReadDatacenterAsync(client.DatacenterId, ct);
        // Unreadable datacenter: its VMs are unknown, not "in a state that does not allow it".
        if (dc.Error is { } unreadable)
        {
            throw await ActionRefusedAsync(user, client, datacenter, action, what,
                new ApiException(ApiErrorCodes.ProxmoxUnreachable, unreadable, StatusCodes.Status503ServiceUnavailable));
        }

        var context = Visible(Context(client, dc, access), client, dc);
        var targets = ClientOperatorRules.Targets(context.Vms, action);
        if (targets.Count == 0)
            throw await ActionRefusedAsync(user, client, datacenter, action, what, ApiException.InvalidState(string.Format(CultureInfo.CurrentCulture, Messages.ClientActions_NoVm, what)));
        var state = ClientLockRules.Sequence(what, time.GetUtcNow(), 0, targets.Count, null, datacenter.Id, user.Email);
        if (!sequences.TryStart(client.Code, state))
            throw await ActionRefusedAsync(user, client, datacenter, action, what, ClientLocks.Refusal(client, sequences.Get(client.Code) ?? state));

        // Identity gate: each VM confirmed now (displayed name and markers), checked again just before its action (the sequence takes time).
        IGuestGate gate;
        string? number;
        try
        {
            gate = await guests.ConfirmShownAsync([.. targets.Select(v => new GuestTarget { DatacenterId = datacenter.Id, VmId = v.VmId, Name = v.Name })], ct,
                ClientOperatorRules.PowerOf(action) == PowerAction.Start);
            var order = string.Join(", ", targets.Select(v => string.Create(CultureInfo.InvariantCulture, $"{v.Name} ({v.VmId})")));
            number = await audit.LogAsync(user, AuditActions.ClientOperation, AuditEntityTypes.Client, client.Code, new AuditContext
            {
                EntityName = client.Name, Datacenter = datacenter, Detail = AuditDetail.Of(nameof(Messages.AuditText_Client_SequenceLaunched), what, order)
            });
        }
        catch
        {
            // Whatever cuts the launch, the lock of the client never outlives it.
            sequences.End(client.Code);
            throw;
        }

        // Run in the background: the request returns, the page follows the lock; shutting down the application interrupts the wait (failure recorded).
        _ = Task.Run(() => RunSequenceAsync(client, datacenter, action, what, targets, state, user, number, access, gate), CancellationToken.None);
        return new ClientActionResultDto
        {
            Action = action, Lock = state, Message = string.Format(CultureInfo.CurrentCulture, Messages.ClientActions_SequenceLaunched, what, targets.Count)
        };
    }

    private async Task RunSequenceAsync(ClientDto client, DatacenterRecord datacenter, ClientActionKind action, string what, IReadOnlyList<ClientVmDto> targets,
        ClientLockDto state, AppUser user, string? number, EffectiveAccessDto access, IGuestGate gate)
    {
        // One operation launched, one no.: each VM of the sequence, its task and the end reuse that of the launch.
        OperationScope.Current = string.IsNullOrEmpty(number) ? null : number;
        var power = ClientOperatorRules.PowerOf(action);
        var timeout = TimeSpan.FromSeconds(Math.Max(1, settings.GetInteger(ClientsOperatorSettings.StepTimeoutSeconds)));
        var stopping = lifetime.ApplicationStopping;
        var done = 0;
        string? failure = null;
        // Lock lifted only once the end is recorded: whoever sees the client free already finds it in the log, and the next sequence
        // does not record its launch before the end of this one.
        try
        {
            try
            {
                foreach (var vm in targets)
                {
                    // Outside a job: the arming is extended before each VM, otherwise it expires on the way and cuts the sequence.
                    arming.KeepArmed(user.ArmingId, datacenter);
                    // Scope read again at the step: a VM that left the client's pool (or a removed client) is never hit.
                    if (!await StillClientVmAsync(client.Code, vm.VmId, access, stopping))
                    {
                        failure = string.Format(CultureInfo.CurrentCulture, Messages.ClientActions_StepNotInClient, vm.Name);
                        break;
                    }

                    await gate.PassAsync(new GuestTarget { DatacenterId = datacenter.Id, VmId = vm.VmId, Name = vm.Name }, stopping);
                    var result = await guests.PowerAsync(datacenter.Id, vm.VmId, power, user, stopping);
                    sequences.Update(client.Code, ClientLockRules.Step(state, done, result.Upid));
                    if (result.Upid is { } upid)
                    {
                        using var wait = CancellationTokenSource.CreateLinkedTokenSource(stopping);
                        wait.CancelAfter(timeout);
                        TaskDto task;
                        try
                        {
                            task = await tracker.WaitAsync(upid, wait.Token);
                            if (task.State is TaskState.Ok or TaskState.Warning)
                                await WaitReachedAsync(datacenter.Id, vm.VmId, power, wait.Token);
                        }
                        catch (OperationCanceledException) when (!stopping.IsCancellationRequested)
                        {
                            failure = string.Format(CultureInfo.CurrentCulture, Messages.ClientActions_StepTimeout, vm.Name, (int)timeout.TotalSeconds);
                            break;
                        }

                        if (task.State is not (TaskState.Ok or TaskState.Warning))
                        {
                            failure = string.Format(CultureInfo.CurrentCulture, Messages.ClientActions_StepFailed, vm.Name, task.ExitStatus ?? task.State.ToString());
                            break;
                        }
                    }

                    done++;
                    sequences.Update(client.Code, ClientLockRules.Step(state, done, null));
                }
            }
            catch (OperationCanceledException) when (stopping.IsCancellationRequested)
            {
                failure = string.Format(CultureInfo.CurrentCulture, Messages.ClientActions_AppStopping, targets[Math.Min(done, targets.Count - 1)].Name);
            }
            catch (ApiException ex)
            {
                failure = string.Format(CultureInfo.CurrentCulture, Messages.ClientActions_StepFailed, targets[Math.Min(done, targets.Count - 1)].Name, ex.Message);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                logger.LogError(ex, "Enchaînement « {What} » du client {Client} interrompu", what, client.Code);
                failure = ex.Message;
            }

            await TraceSequenceEndAsync(client, datacenter, what, targets.Count, state, user, number, done, failure);
        }
        finally
        {
            sequences.End(client.Code);
        }
    }

    /// <summary>The VM is still in the client's scope (registry and pool read again now); client invisible or VM gone: false.</summary>
    private async Task<bool> StillClientVmAsync(string code, int vmId, EffectiveAccessDto access, CancellationToken ct)
    {
        try
        {
            var client = await FindVisibleAsync(code, access, ct);
            // VM read again in Proxmox (not the kept inventory): its pool now, then the caller's view of this client.
            var fresh = (await inventory.FindFreshGuestAsync(client.DatacenterId, vmId, ct)).Guest;
            return ClientRules.PoolGuests([fresh], client).Any(g => g.VmId == vmId) && ClientRules.View(access.Grants, client, [vmId]).VmIds.Contains(vmId);
        }
        catch (ApiException)
        {
            return false;
        }
    }

    /// <summary>
    ///     Waits for the VM to be seen in the targeted state (status read again), within the step's timeout: under HA, the Proxmox task ends as
    ///     soon as the request
    ///     is passed on, the VM starts or stops afterwards.
    /// </summary>
    private async Task WaitReachedAsync(string datacenterId, int vmId, PowerAction power, CancellationToken ct)
    {
        while (!ClientOperatorRules.Reached(power, (await inventory.FindFreshGuestAsync(datacenterId, vmId, ct)).Guest))
            await Task.Delay(settings.PollInterval(), time, ct);
    }

    private async Task TraceSequenceEndAsync(ClientDto client, DatacenterRecord datacenter, string what, int total, ClientLockDto state, AppUser user,
        string? number, int done, string? failure)
    {
        try
        {
            await audit.LogAsync(user, AuditActions.ClientOperation, AuditEntityTypes.Client, client.Code, new AuditContext
            {
                EntityName = client.Name, Datacenter = datacenter, Success = failure is null, Duration = time.GetUtcNow() - state.StartedAt, OperationNumber = number,
                Detail = failure is null
                    ? AuditDetail.Of(nameof(Messages.AuditText_Client_SequenceDone), what, done, total)
                    : AuditDetail.Of(nameof(Messages.AuditText_Client_SequenceStopped), what, done, total, failure)
            });
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            logger.LogError(ex, "Fin de l'enchaînement « {What} » du client {Client} non tracée", what, client.Code);
        }
    }

    private async Task<ApiException> ActionRefusedAsync(AppUser user, ClientDto client, DatacenterRecord datacenter, ClientActionKind action, string what,
        ApiException refusal)
    {
        await audit.LogAsync(user, ClientOperatorRules.IsSequence(action) ? AuditActions.ClientOperation : AuditActions.ClientRun, AuditEntityTypes.Client,
            client.Code, new AuditContext { EntityName = client.Name, Datacenter = datacenter, Success = false, Detail = AuditDetail.Of(nameof(Messages.AuditText_Client_ActionRefused), what, refusal.Message) });
        return refusal;
    }

    private static string ActionTitle(ClientActionKind action) => action switch
    {
        ClientActionKind.RelaunchApp => Messages.ClientActions_RelaunchApp,
        ClientActionKind.RelaunchVpn => Messages.ClientActions_RelaunchVpn,
        ClientActionKind.RestartAll => Messages.ClientActions_RestartAll,
        ClientActionKind.ShutdownAll => Messages.ClientActions_ShutdownAll,
        ClientActionKind.StopAll => Messages.ClientActions_StopAll,
        _ => Messages.ClientActions_StartAll
    };

    // =========================================================================================== Verrou

    public async Task<ClientLockStateDto> GetLockAsync(string code, EffectiveAccessDto access, CancellationToken ct)
    {
        var client = await FindVisibleAsync(code, access, ct);
        var dc = await ReadDatacenterAsync(client.DatacenterId, ct);
        var partial = Visible(Context(client, dc, access), client, dc).View.Partial;
        return new ClientLockStateDto(ClientLockRules.Shown(await locks.FindAsync(client, dc.Datacenter, ct), partial), partial ? [] : await locks.UnfollowedAsync(client, ct));
    }

    /// <summary>Refusal of a launch during another launch on the same client (409).</summary>
    private static ApiException LaunchRefusal(ClientDto client) => ClientLocks.Refusal(client, new ClientLockDto { Title = Messages.ClientLock_Launching });

    /// <summary>
    ///     Reserves the client for a launch (released by Dispose, once the task is recorded), then refuses if it has an operation in progress;
    ///     each refusal (409) is recorded in the client's name under <paramref name="action" />.
    /// </summary>
    private async Task<IDisposable> ReserveAsync(AppUser user, ClientDto client, DatacenterRecord datacenter, string action, string what, CancellationToken ct)
    {
        if (sequences.TryReserve(client.Code) is not { } reservation)
        {
            var refusal = LaunchRefusal(client);
            await audit.LogAsync(user, action, AuditEntityTypes.Client, client.Code, new AuditContext
            {
                EntityName = client.Name, Datacenter = datacenter, Success = false, Detail = AuditDetail.Of(nameof(Messages.AuditText_Client_ActionRefused), what, refusal.Message)
            });
            throw refusal;
        }

        try
        {
            await EnsureUnlockedAsync(user, client, datacenter, action, what, ct);
            return reservation;
        }
        catch
        {
            reservation.Dispose();
            throw;
        }
    }

    /// <summary>Refuses an action on the client during an operation in progress (409), refusal recorded in the client's name under
    /// <paramref name="action" />. </summary>
    private async Task EnsureUnlockedAsync(AppUser user, ClientDto client, DatacenterRecord datacenter, string action, string what, CancellationToken ct)
    {
        if (await locks.FindAsync(client, datacenter, ct) is not { } running)
            return;
        var refusal = ClientLocks.Refusal(client, running);
        await audit.LogAsync(user, action, AuditEntityTypes.Client, client.Code, new AuditContext
        {
            EntityName = client.Name, Datacenter = datacenter, Success = false, Detail = AuditDetail.Of(nameof(Messages.AuditText_Client_ActionRefused), what, refusal.Message)
        });
        throw refusal;
    }

    // =========================================================================================== Console

    /// <summary>VM the caller can reach at this client (console, RDP file): in their view and allowed by their permissions; otherwise refusal
    /// audited.</summary>
    private async Task<(ClientDto Client, ClientVmDto Vm)> AccessibleVmAsync(string code, int vmId, AppUser user, EffectiveAccessDto access,
        CancellationToken ct)
    {
        var client = await FindVisibleAsync(code, access, ct);
        var context = await ViewAsync(client, access, ct);
        if (context.Vms.FirstOrDefault(v => v.VmId == vmId) is not { } vm)
            throw await DeniedAsync(user, client, Capabilities.ClientsAccess, vmId, notInClient: true);
        if (!ClientRules.AllowsVm(access.Grants, Capabilities.ClientsAccess, client, vmId))
            throw await DeniedAsync(user, client, Capabilities.ClientsAccess, vmId, guestName: vm.Name);
        return (client, vm);
    }

    /// <summary>VM read again in the inventory when acting: not found, template or gone from the client's pool → refusal audited ("not at this
    /// client").</summary>
    private async Task<GuestContext> GuestInPoolAsync(AppUser user, ClientDto client, DatacenterRecord datacenter, string capability, int vmId,
        CancellationToken ct)
    {
        GuestContext guest;
        try
        {
            guest = await inventory.FindGuestAsync(datacenter.Id, vmId, ct);
        }
        catch (ApiException ex) when (ex.StatusCode == StatusCodes.Status404NotFound)
        {
            throw await DeniedAsync(user, client, capability, vmId, notInClient: true);
        }

        return guest.Guest.IsTemplate || !string.Equals(guest.Guest.Pool, client.Pool, StringComparison.Ordinal)
            ? throw await DeniedAsync(user, client, capability, vmId, notInClient: true)
            : guest;
    }

    public async Task<ConsoleTicketDto> OpenConsoleAsync(string code, int vmId, AppUser user, EffectiveAccessDto access, CancellationToken ct)
    {
        var (client, guest) = await RunningGuestAsync(code, vmId, user, access, ct);
        return await guests.OpenClientConsoleAsync(guest.Datacenter.Id, vmId, client, user, ct);
    }

    public async Task<GuestContext> ConsoleGuestAsync(string code, int vmId, AppUser user, EffectiveAccessDto access, CancellationToken ct) =>
        (await RunningGuestAsync(code, vmId, user, access, ct)).Guest;

    private async Task<(ClientDto Client, GuestContext Guest)> RunningGuestAsync(string code, int vmId, AppUser user, EffectiveAccessDto access, CancellationToken ct)
    {
        var (client, _) = await AccessibleVmAsync(code, vmId, user, access, ct);
        var datacenter = await RequireDatacenterAsync(client, ct);
        // VM read again when opening (the node and pool may have changed): it must still be in the client's pool, and running.
        var guest = await GuestInPoolAsync(user, client, datacenter, Capabilities.ClientsAccess, vmId, ct);
        if (!guest.Guest.IsRunning)
            throw ApiException.InvalidState(string.Format(CultureInfo.CurrentCulture, Messages.Clients_Console_NotRunning, guest.Guest.Name));
        return (client, guest);
    }

    // =========================================================================================== RDP file

    public async Task<ClientRdpFileDto> GetRdpFileAsync(string code, int vmId, AppUser user, EffectiveAccessDto access, CancellationToken ct)
    {
        var (client, vm) = await AccessibleVmAsync(code, vmId, user, access, ct);
        var datacenter = await RequireDatacenterAsync(client, ct);
        var detail = vm.IsRunning ? await guests.GetDetailAsync(datacenter.Id, vmId, true, ct) : null;
        var address = detail is { IpAddresses.Count: > 0 }
            ? detail.IpAddresses[0]
            : throw ApiException.InvalidState(string.Format(CultureInfo.CurrentCulture, Messages.ClientActions_RdpNoAddress, vm.Name));
        var port = (int)settings.GetInteger(ClientsOperatorSettings.RdpPort);
        return new ClientRdpFileDto(ClientAccessLinks.RdpFileName(vm.Name),
            ClientAccessLinks.RdpFile(address, port, settings.GetText(ClientsOperatorSettings.RdpUser), client.Code));
    }
}
