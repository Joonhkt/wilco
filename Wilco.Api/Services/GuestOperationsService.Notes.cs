using System.Globalization;
using Entities.Models;
using Entities.Resources;
using Entities.Validation;
using Wilco.Api.Auth;
using Wilco.Api.Exceptions;

namespace Wilco.Api.Services;

public partial interface IGuestOperationsService
{
    /// <summary>VM note (Proxmox description) written in place from the page; empty: removed; audited.</summary>
    Task<OperationResult> SetNotesAsync(string datacenterId, int vmId, string notes, AppUser user, CancellationToken ct);
}

/// <summary>Note of a VM: the description of its Proxmox configuration (PUT …/config), like the "Notes" field of the Proxmox interface.</summary>
internal sealed partial class GuestOperationsService
{
    public async Task<OperationResult> SetNotesAsync(string datacenterId, int vmId, string notes, AppUser user, CancellationToken ct)
    {
        if (ProxmoxValidator.GuestNotes(notes) is { } error)
            throw ApiException.Validation(error);
        var context = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        var text = (notes ?? "").Trim();
        var form = new Dictionary<string, string?>(StringComparer.Ordinal);
        if (text.Length == 0)
            form["delete"] = "description";
        else
            form["description"] = text;
        return await ExecuteAsync(context, user, AuditActions.GuestNotes, string.Format(CultureInfo.CurrentCulture, Messages.Task_GuestNotes, context.Guest.Name),
            text.Length == 0 ? "note retirée" : $"note : {text.Length.ToString(CultureInfo.InvariantCulture)} caractère(s)",
            client => client.PutAsync($"{context.Path}/config", form, ct), ct: ct);
    }
}
