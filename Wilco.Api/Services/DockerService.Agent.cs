using System.Globalization;
using Entities.Constants;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Validation;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Exceptions;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

internal sealed partial class DockerService
{
    /// <summary>
    ///     Can the key be installed through the guest agent? (the default path): QEMU VM powered on, agent enabled in its
    ///     configuration and not on Windows (ostype), maintenance SSH key on its node, agent that answers a read (agent/get-osinfo;
    ///     a read refused to the token does not count: the installation goes through the node, as root); with <paramref name="address" />, an IP of this
    ///     VM. Otherwise the reason, on one line. Nothing is written, nothing is audited.
    /// </summary>
    public async Task<DockerAgentProbeDto> ProbeAgentAsync(string datacenterId, int vmId, string? address, CancellationToken ct)
    {
        var context = await inventory.FindFreshGuestAsync(datacenterId, vmId, ct);
        if (await GivenRefusalAsync(context.Datacenter.Id, vmId, context.Guest.Name, ct) is { } given)
            return new DockerAgentProbeDto { Reason = given };
        var (refusal, os) = await AgentRefusalAsync(context, ct);
        var reason = DockerAgentRules.Reason(refusal, context.Guest.Name, "");
        if (reason is null && await commandShell.ProblemAsync(context, ct) is { } node)
            reason = node;
        if (reason is null && !string.IsNullOrWhiteSpace(address))
            reason = await AddressRefusalAsync(context, address.Trim(), ct);
        return new DockerAgentProbeDto { Ready = reason is null, Reason = reason, Os = os, AgentMissing = refusal == DockerAgentRefusal.AgentSilent };
    }

    /// <summary>
    ///     The command of the manual procedure (wilco key in the account's authorized_keys, account added to the docker group), run as root
    ///     in the VM by the QEMU agent, through the free command path ("guest-run" SSH key: arming, passkey on the exact command,
    ///     audit); Docker, account and sudo checked first in the same command. Also audited under the number of the Docker host (1654), success and
    ///     failure; a refusal (silent agent, Windows, Docker missing, host given to its module…) returns its reason.
    /// </summary>
    public async Task<DockerTryDto> InstallKeyByAgentAsync(string datacenterId, int vmId, DockerAgentKeyRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (DockerValidator.User(request.User) is { } invalid)
            throw ApiException.Validation(invalid);
        var login = request.User.Trim();
        var context = await inventory.FindFreshGuestAsync(datacenterId, vmId, ct);
        var name = context.Guest.Name;
        DockerHostRow? saved;
        await using (var db = await contexts.CreateDbContextAsync(ct))
            saved = await db.DockerHosts.AsNoTracking().FirstOrDefaultAsync(h => h.DatacenterId == context.Datacenter.Id && h.VmId == vmId, ct);
        // Without a choice (MCP): the level of the saved host, never "Read and written" by default; new host: the level must be chosen.
        var step = DockerAgentRules.AgentStep(request.Step, saved?.Access) ?? throw ApiException.Validation(F(Messages.DockerAgent_LevelRequired, name));
        if (!string.IsNullOrWhiteSpace(request.StacksDir))
            EnsureMayChooseFolder(context, saved, request.StacksDir);
        var stacksDir = string.IsNullOrWhiteSpace(request.StacksDir) ? saved?.StacksDir ?? "" : request.StacksDir;
        var what = F(step switch
        {
            DockerAccessStep.Read => Messages.DockerAgent_AuditRead,
            DockerAccessStep.RemoveWrite => Messages.DockerAgent_AuditRemoveWrite,
            _ => Messages.DockerAgent_Audit
        }, login);
        string? failure = null;
        var done = false;
        // The key of the core never enters a host that its module keeps.
        async Task RefuseGivenAsync()
        {
            if (await GivenRefusalAsync(context.Datacenter.Id, vmId, name, ct) is { } given)
                throw ApiException.InvalidState(given);
        }

        try
        {
            await RefuseGivenAsync();
            var (refusal, _) = await AgentRefusalAsync(context, ct);
            if (DockerAgentRules.Reason(refusal, name, login) is { } before)
            {
                failure = before;
                done = true;
                throw ApiException.Validation(before);
            }

            if ((step != DockerAccessStep.ReadWrite || stacksDir.Length > 0) && DockerValidator.Directory(stacksDir) is { } badDir)
            {
                (failure, done) = (badDir, true);
                throw ApiException.Validation(badDir);
            }

            var key = await KeyAsync(user, ct);
            var parts = DockerAgentRules.Parts(step, login, key.PublicKey, DockerReadRules.InstanceTag(context.Datacenter.Id, vmId), stacksDir)
                        ?? throw ApiException.Validation(Messages.Validation_DockerUser);
            // Read-only: three commands (each shorter than the length of a command in the VM), each only if the previous one succeeded.
            int? exit = null;
            foreach (var part in parts)
            {
                await RefuseGivenAsync();
                var result = await guestCommands.RunAsync(datacenterId, vmId, new GuestCommandRequest { Command = part }, user, ct);
                exit = result.TimedOut ? null : result.ExitCode;
                if (exit != 0)
                    break;
            }

            failure = DockerAgentRules.Reason(DockerAgentRules.After(exit), name, login, exit);
            done = true;
            // Host already saved: its level follows the installation (a removal of write applies right away, a re-read goes through the script).
            if (failure is null)
                await SetAccessAsync(context.Datacenter.Id, vmId, step == DockerAccessStep.ReadWrite ? DockerAccessLevel.ReadWrite : DockerAccessLevel.Read, ct);
        }
        catch (ApiException ex) when (!done)
        {
            // Arming refused, agent silent at launch, node SSH key missing: the reason of the free command, returned as is.
            failure = ex.Message;
            done = true;
            throw;
        }
        finally
        {
            var outcome = done ? failure : F(Messages.Docker_Interrupted, what);
            await audit.LogAsync(user, AuditActions.DockerHost, AuditEntityTypes.VirtualMachine, vmId.ToString(CultureInfo.InvariantCulture),
                new AuditContext
                {
                    EntityName = name, Datacenter = context.Datacenter, Code = OperationCodes.DockerHostGestures.ByAgent(step), Success = outcome is null,
                    Detail = AuditDetail.Verbatim(what) + (outcome is null ? null : AuditDetail.Of(nameof(Messages.Words_Semicolon)) + outcome)
                });
        }

        if (failure is not null)
            logger.LogWarning("Docker, {Vm} : clé non posée par l'agent : {Error}", name, failure);
        return new DockerTryDto { Error = failure };
    }

    /// <summary>
    ///     Automatic connection allowed to an armed action: only one per action (<see cref="DockerRepair.Tried" />), by whoever can connect
    ///     the host ("VM configuration" on this VM, like "Connect automatically"). The right is read here, in the request: a
    ///     job step takes it over as is.
    /// </summary>
    private async Task<DockerRepair> RepairForAsync(DatacenterRecord datacenter, DockerHostRow row, AppUser user, CancellationToken ct)
    {
        var guest = (await GuestsAsync(datacenter, ct))?.FirstOrDefault(g => g.VmId == row.VmId);
        return new DockerRepair(user, guest is not null && access.Scope(Capabilities.VmConfig).CoversGuest(datacenter.Id, row.VmId, guest.Pool));
    }

    /// <summary>
    ///     Account missing or key refused during an armed action: <see cref="InstallKeyByAgentAsync" /> for the host's account (account and
    ///     group created if missing, current key, docker group; arming rechecked by the free command, audited on success and failure).
    ///     Null: installed, the action can retry once; otherwise the reason (not a VM, silent agent, Windows, Docker or sudo missing, lock).
    /// </summary>
    private async Task<string?> RepairByAgentAsync(DockerRepair repair, DockerHostRow row, string vm, CancellationToken ct)
    {
        repair.Tried = true;
        if (!repair.Allowed)
            return F(Messages.Roles_Error_FunctionDenied, FunctionCatalog.Find(Capabilities.VmConfig)?.Label ?? Capabilities.VmConfig, vm);
        try
        {
            // Same level as the host: a read-only host is never switched to write by a repair.
            var step = row.Access == DockerAccessLevel.Read ? DockerAccessStep.Read : DockerAccessStep.ReadWrite;
            var done = await InstallKeyByAgentAsync(row.DatacenterId, row.VmId, new DockerAgentKeyRequest { User = row.User, Step = step, StacksDir = row.StacksDir },
                repair.User, ct);
            if (done.Error is null)
                logger.LogInformation("Docker, {Vm} : clé refusée, posée par l'agent invité pour {User} ; nouvel essai", vm, row.User);
            return done.Error;
        }
        catch (ApiException ex)
        {
            return ex.Message;
        }
    }

    /// <summary>Level of a saved host, after a successful installation through the agent (nothing without a saved host: "Connect" then saves it).</summary>
    private async Task SetAccessAsync(string datacenterId, int vmId, DockerAccessLevel access, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        await db.DockerHosts.Where(h => h.DatacenterId == datacenterId && h.VmId == vmId).ExecuteUpdateAsync(s => s.SetProperty(h => h.Access, access), ct);
    }

    /// <summary>Write action on a read-only host: refused here, before any read or job (the read script would refuse it too).</summary>
    private static void EnsureWritable(DockerHostRow row, string vm)
    {
        if (row.Access == DockerAccessLevel.Read)
            throw ApiException.Validation(F(Messages.Docker_ReadOnly, vm));
    }

    /// <summary>Refusal before launch (<see cref="DockerAgentRules.Before" />) and system read by the agent (<see cref="GuestAgentCheck" />).</summary>
    private async Task<(DockerAgentRefusal Refusal, string? Os)> AgentRefusalAsync(GuestContext context, CancellationToken ct)
    {
        var guest = context.Guest;
        var (answers, windows, os) = await GuestAgentCheck.ReadAsync(clients, settings, context, ct);
        return (DockerAgentRules.Before(guest.Type, guest.IsTemplate, guest.IsRunning, answers, windows), os);
    }
}

/// <summary>Automatic connection of an armed action: who acts, right to connect the host, already attempted (only once).</summary>
internal sealed class DockerRepair(AppUser user, bool allowed)
{
    public AppUser User { get; } = user;
    public bool Allowed { get; } = allowed;
    public bool Tried { get; set; }
}
