using System.Globalization;
using Entities.Models;
using Entities.Resources;
using Entities.Validation;
using Wilco.Api.Auth;
using Wilco.Api.Exceptions;

namespace Wilco.Api.Services;

/// <summary>
///     Password of a VM account through the QEMU agent: <c>POST …/agent/set-user-password</c>. The password only goes to
///     Proxmox: the audit only keeps the account, the Proxmox client only logs the path.
/// </summary>
internal sealed partial class GuestOperationsService
{
    public async Task<OperationResult> SetUserPasswordAsync(string datacenterId, int vmId, GuestPasswordRequest request, AppUser user, CancellationToken ct)
    {
        if (ProxmoxValidator.GuestPassword(request) is { } error)
            throw ApiException.Validation(error);
        var context = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        if (context.Guest.Type != GuestType.Qemu || !context.Guest.IsRunning || context.Guest.IsTemplate)
            throw ApiException.InvalidState(Messages.Guest_PasswordNeedsAgent);
        var username = request.Username;
        return await ExecuteAsync(context, user, AuditActions.GuestPassword,
            string.Format(CultureInfo.CurrentCulture, Messages.Task_GuestPassword, context.Guest.Name, username), $"username={username}",
            async client =>
            {
                await client.PostAsync($"{context.Path}/agent/set-user-password",
                    new Dictionary<string, string?> { ["username"] = username, ["password"] = request.Password }, ct);
                return null;
            }, changesInventory: false, ct: ct);
    }
}
