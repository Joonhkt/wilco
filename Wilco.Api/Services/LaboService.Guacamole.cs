using System.Globalization;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>
///     Lab, RDP in the browser: one Guacamole connection per VM, created in the lab group at the first opening by its
///     owner, updated when the VM address changes, and removed when the environment is deleted. The application only touches
///     the connections it created (identifier kept in labo_vms, name checked); the VM password only goes into the
///     Guacamole connection, never into a response, a message or a log.
/// </summary>
internal sealed partial class LaboService
{
    public async Task<LaboGuacamoleLinkDto> OpenGuacamoleAsync(string id, int vmId, AppUser user, EffectiveAccessDto access, CancellationToken ct)
    {
        LaboVmRow? vm = null;
        DatacenterRecord? datacenter = null;
        LaboEnvironmentRow? env = null;
        try
        {
            (env, var vms, datacenter) = await LoadOwnedAsync(id, user, access, ct);
            vm = vms.FirstOrDefault(v => v.VmId == vmId) ?? throw ApiException.NotFound(F(Messages.Error_Labo_VmNotFound, vmId));
            var settings = await GetSettingsAsync(ct);
            // Owner only, like the credentials: the connection carries the VM password (an admin operates the environment,
            // without opening its sessions). Refused before any reading of Proxmox or Guacamole.
            if (LaboGuacamole.Access(env.OwnerId == user.Id, access.ViewAs, await guacamole.IsConfiguredAsync(ct), settings) is { } refused)
                throw Refusal(refused, env.OwnerName);
            EnsureConnectable(env);
            EnsureReady(env, allowExpired: true);

            var live = await LiveGuestsAsync(datacenter, ct, strict: true);
            var status = Ours([vm], live).Count == 1 ? live[vm.VmId].Status : AbsentVm;
            var address = (await AddressesAsync(datacenter, [vm], live, ct)).GetValueOrDefault(vm.VmId);
            if (LaboGuacamole.Vm(status, address) is { } off)
                throw Refusal(off, env.OwnerName);
            var account = await GuacamoleAccountAsync(user, ct) ?? throw ApiException.InvalidState(Messages.Labo_Rdp_NoAccount);

            var group = settings.GuacamoleGroup!;
            var name = LaboGuacamole.ConnectionName(vm.Name, env.Name, env.Id);
            var existing = vm.GuacamoleConnectionId is { } kept ? await guacamole.GetConnectionAsync(kept, ct) : null;
            var plan = LaboGuacamole.Plan(existing, name, group, vm.GuacamoleHost, address!);
            var connectionId = existing?.Identifier ?? "";
            if (plan != LaboGuacamoleWrite.Keep)
            {
                var password = vm.PasswordEncrypted is null ? "" : encryption.Decrypt(vm.PasswordEncrypted);
                connectionId = await SaveGuacamoleConnectionAsync(LaboGuacamole.Connection(plan == LaboGuacamoleWrite.Update ? existing!.Identifier : null, name, group,
                    address!, settings.AdminUser, password), ct);
            }

            // Identifier kept before giving read access: a Guacamole account not found does not prevent taking up this connection again later.
            await UpdateVmAsync(env.Id, vm.VmId, row =>
            {
                row.GuacamoleConnectionId = connectionId;
                row.GuacamoleHost = address;
            }, ct);
            await GrantReadAsync(account, connectionId, ct);
            // Read access removed from the former account of this same connection (rule "A person's Guacamole account" changed in the meantime).
            if (plan != LaboGuacamoleWrite.Create && vm.GuacamoleUser is { } previous && previous != account)
                await RevokeReadAsync(previous, connectionId, ct);
            await UpdateVmAsync(env.Id, vm.VmId, row => row.GuacamoleUser = account, ct);

            var url = await guacamole.ClientUrlAsync(connectionId, ct) ?? throw ApiException.ConnectorNotConfigured(Messages.Labo_Rdp_NotConfigured);
            var done = plan switch
            {
                LaboGuacamoleWrite.Create => nameof(Messages.AuditText_Labo_RdpCreated),
                LaboGuacamoleWrite.Update => nameof(Messages.AuditText_Labo_RdpUpdated),
                _ => nameof(Messages.AuditText_Labo_RdpUnchanged)
            };
            await audit.LogAsync(user, AuditActions.LaboRdpBrowser, AuditEntityTypes.VirtualMachine, vmId.ToString(CultureInfo.InvariantCulture), new AuditContext
            {
                EntityName = vm.Name, Datacenter = datacenter,
                Detail = AuditDetail.Of(nameof(Messages.AuditText_Labo_Rdp), env.Name, name, connectionId, AuditDetail.Of(done), address, account)
            });
            return new LaboGuacamoleLinkDto { Url = url, Account = account, ConnectionName = name };
        }
        catch (ApiException ex)
        {
            await audit.LogAsync(user, AuditActions.LaboRdpBrowser, AuditEntityTypes.VirtualMachine, vmId.ToString(CultureInfo.InvariantCulture), new AuditContext
            {
                EntityName = vm?.Name, Datacenter = datacenter, Success = false,
                Detail = env is null ? AuditDetail.Of(nameof(Messages.AuditText_Labo_RdpRefused), ex.Message) : AuditDetail.Of(nameof(Messages.AuditText_Labo_RdpRefusedEnv), env.Name, ex.Message)
            });
            throw;
        }
    }

    public Task<IReadOnlyList<GuacamoleGroupDto>> GetGuacamoleGroupsAsync(CancellationToken ct) => guacamole.GetConnectionGroupsAsync(ct);

    /// <summary>API refusal for what prevents opening the VM: 403 (owner, "view as"), 409 (connector not set up, option, VM).</summary>
    private static ApiException Refusal(LaboRdpBlock block, string owner)
    {
        var reason = LaboGuacamole.Reason(block, owner);
        return block switch
        {
            LaboRdpBlock.NotOwner or LaboRdpBlock.ViewAs => ApiException.Forbidden(reason),
            LaboRdpBlock.NotConfigured => ApiException.ConnectorNotConfigured(reason),
            _ => ApiException.InvalidState(reason)
        };
    }

    /// <summary>
    ///     A chosen (or changed) connection group must exist in Guacamole: it is re-read before saving the settings (connector not
    ///     set up or unreachable: refused, nothing is saved). An unchanged group is not re-read (Guacamole being down does not prevent setting
    ///     up the rest of the lab).
    /// </summary>
    private async Task EnsureGuacamoleGroupAsync(LaboSettingsDto settings, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(settings.GuacamoleGroup) || settings.GuacamoleGroup == (await GetSettingsAsync(ct)).GuacamoleGroup)
            return;
        if ((await guacamole.GetConnectionGroupsAsync(ct)).All(g => g.Identifier != settings.GuacamoleGroup))
            throw ApiException.Validation(F(Messages.Labo_Rdp_GroupMissing, settings.GuacamoleGroup));
    }

    /// <summary>
    ///     Writes the connection. A creation refused because a connection with the same name already exists in the group (lost response of a
    ///     previous creation, forgotten identifier) takes up that connection, if it really is ours (name and protocol), instead of failing.
    /// </summary>
    private async Task<string> SaveGuacamoleConnectionAsync(GuacamoleRdpConnection connection, CancellationToken ct)
    {
        try
        {
            return await guacamole.SaveRdpConnectionAsync(connection, ct);
        }
        catch (ApiException ex) when (connection.Identifier is null && ex.Code == ApiErrorCodes.BadRequest)
        {
            var same = (await guacamole.GetConnectionsAsync(ct))
                .FirstOrDefault(c => c.ParentIdentifier == connection.ParentIdentifier && LaboGuacamole.IsOurs(c, connection.Name));
            if (same is null)
                throw;
            logger.LogInformation("Connexion Guacamole « {Name} » déjà présente (n° {Id}) : reprise", connection.Name, same.Identifier);
            return await guacamole.SaveRdpConnectionAsync(connection with { Identifier = same.Identifier }, ct);
        }
    }

    /// <summary>Read access given to the person's Guacamole account; account not found (404): message saying what to do.</summary>
    private async Task GrantReadAsync(string account, string connectionId, CancellationToken ct)
    {
        try
        {
            await guacamole.SetConnectionReadAsync(account, connectionId, true, ct);
        }
        catch (ApiException ex) when (ex.Code == ApiErrorCodes.NotFound)
        {
            throw ApiException.InvalidState(F(Messages.Labo_Rdp_UnknownAccount, account));
        }
    }

    /// <summary>Read access removed from a former account: a failure (account deleted from Guacamole in the meantime…) is only logged.</summary>
    private async Task RevokeReadAsync(string account, string connectionId, CancellationToken ct)
    {
        try
        {
            await guacamole.SetConnectionReadAsync(account, connectionId, false, ct);
        }
        catch (ApiException ex)
        {
            logger.LogWarning("Lecture de la connexion Guacamole {Id} non retirée à l'ancien compte {Account} : {Message}", connectionId, account, ex.Message);
        }
    }

    /// <summary>
    ///     The person's Guacamole account (rule "A person's Guacamole account"): local account, its address and username;
    ///     identity (Entra ID, Dev mode), its address.
    /// </summary>
    private async Task<string?> GuacamoleAccountAsync(AppUser user, CancellationToken ct)
    {
        string? email;
        string? login = null;
        if (AccountRules.LocalId(user.Id) is { } localId)
        {
            await using var db = await contexts.CreateDbContextAsync(ct);
            var row = await db.Users.AsNoTracking().Where(u => u.Id == localId).Select(u => new { u.Email, u.Login }).FirstOrDefaultAsync(ct);
            (email, login) = (row?.Email, row?.Login);
        }
        else
            email = user.MailAddress ?? (user.Email is { Length: > 0 } identity && identity != "inconnu" ? identity : null);

        return LaboGuacamole.Account(appSettings.GetText(Entities.Settings.LaboSettings.GuacamoleAccount), email, login);
    }

    /// <summary>
    ///     "Remove the Guacamole connections" step of a deletion: each kept connection, if still ours, is deleted
    ///     (with it, the permissions targeting it). Guacamole down or refusing: the step ends with a warning, the failure is traced, and
    ///     the deletion of the environment continues.
    /// </summary>
    private JobStep GuacamoleCleanupStep(LaboEnvironmentRow env, DatacenterRecord datacenter, AppUser user) =>
        new(Messages.Labo_Step_Guacamole, async (context, token) =>
        {
            List<LaboVmRow> kept;
            await using (var db = await contexts.CreateDbContextAsync(token))
                kept = await db.LaboVms.AsNoTracking().Where(v => v.EnvironmentId == env.Id && v.GuacamoleConnectionId != null).ToListAsync(token);
            if (kept.Count == 0)
            {
                await context.ReportAsync(Messages.Labo_Step_GuacamoleNone);
                return null;
            }

            var removed = new List<string>();
            var failures = new List<string>();
            foreach (var vm in kept.OrderBy(v => v.Index))
            {
                var connectionId = vm.GuacamoleConnectionId!;
                try
                {
                    var existing = await guacamole.GetConnectionAsync(connectionId, token);
                    if (LaboGuacamole.IsOurs(existing, LaboGuacamole.ConnectionName(vm.Name, env.Name, env.Id)))
                    {
                        if (await guacamole.DeleteConnectionAsync(connectionId, token))
                            removed.Add($"{vm.Name} (n° {connectionId})");
                    }
                    else if (existing is not null)
                        logger.LogWarning("Connexion Guacamole {Id} gardée pour {Vm} : ce n'est plus la sienne ({Name}), laissée", connectionId, vm.Name, existing.Name);

                    await UpdateVmAsync(env.Id, vm.VmId, row => row.GuacamoleConnectionId = null, token);
                }
                catch (ApiException ex)
                {
                    failures.Add(Words.Labeled(vm.Name, ex.Message));
                }
            }

            if (removed.Count > 0)
                await AuditEnvironmentAsync(user, datacenter, env, AuditDetail.Of(nameof(Messages.AuditText_Labo_GuacamoleRemoved), ObjectList.Block(removed)), action: AuditActions.LaboRdpBrowser);
            if (failures.Count > 0)
            {
                var message = F(Messages.Labo_Step_GuacamoleFailed, string.Join(Words.Semicolon, failures));
                await AuditEnvironmentAsync(user, datacenter, env,
                    AuditDetail.Of(nameof(Messages.Labo_Step_GuacamoleFailed), AuditDetail.Join(AuditDetail.Of(nameof(Messages.Words_Semicolon)), failures.Select(f => (AuditDetail)f))),
                    success: false, action: AuditActions.LaboRdpBrowser);
                context.Warn(message);
                return null;
            }

            await context.ReportAsync(F(Messages.Labo_Step_GuacamoleDone, removed.Count));
            return null;
        });

    private async Task UpdateVmAsync(string environmentId, int vmId, Action<LaboVmRow> change, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = await db.LaboVms.FirstOrDefaultAsync(v => v.EnvironmentId == environmentId && v.VmId == vmId, ct);
        if (row is null)
            return;
        change(row);
        await db.SaveChangesAsync(ct);
    }
}
