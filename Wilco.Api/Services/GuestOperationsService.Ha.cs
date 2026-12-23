using Entities.Settings;
using System.Globalization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Validation;
using Wilco.Api.Auth;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Services;

/// <summary>High availability of a VM: declaration, state, removal, groups.</summary>
internal sealed partial class GuestOperationsService
{
    public async Task<OperationResult> SetHaAsync(string datacenterId, int vmId, HaRequest request, AppUser user, CancellationToken ct)
    {
        if ((ProxmoxValidator.Description(request.Comment) ?? ProxmoxValidator.HaGroup(request.Group) ?? ProxmoxValidator.HaTries(request.MaxRestart)
             ?? ProxmoxValidator.HaTries(request.MaxRelocate)) is { } error)
            throw ApiException.Validation(error);

        var context = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        var sid = HaSid(context);
        var exists = await HaResourceExistsAsync(context, sid, ct);
        var form = new Dictionary<string, string?>
        {
            ["state"] = request.State.ToString().ToLowerInvariant(), ["comment"] = TextRules.NullIfBlank(request.Comment)
        };
        // Group: null leaves it as is; empty removes the VM from its group ("delete" on an existing resource).
        if (!string.IsNullOrEmpty(request.Group))
            form["group"] = request.Group;
        var groupDetail = request.Group is null ? "" : $"; group={(request.Group.Length == 0 ? "-" : request.Group)}";
        // Restarts and relocations: written only if given.
        if (request.MaxRestart is { } restart)
        {
            form["max_restart"] = restart.ToString(CultureInfo.InvariantCulture);
            groupDetail += $"; max_restart={form["max_restart"]}";
        }

        if (request.MaxRelocate is { } relocate)
        {
            form["max_relocate"] = relocate.ToString(CultureInfo.InvariantCulture);
            groupDetail += $"; max_relocate={form["max_relocate"]}";
        }

        if (exists)
        {
            // Comment cleared, group removed: properties deleted (Proxmox ignores the deletion of an absent property).
            var deletions = new List<string>();
            if (request.Group is { Length: 0 })
                deletions.Add("group");
            if (form["comment"] is null)
                deletions.Add("comment");
            if (deletions.Count > 0)
                form["delete"] = string.Join(',', deletions);
            return await ExecuteAsync(context, user, AuditActions.HaUpdate, "", $"sid={sid}; state={form["state"]}{groupDetail}",
                client => client.PutAsync($"cluster/ha/resources/{Uri.EscapeDataString(sid)}", form, ct), ct: ct);
        }

        form["sid"] = sid;
        await EnsureNotTemplateAsync(context, user, AuditActions.HaAdd, Messages.Error_Ha_Template);
        return await ExecuteAsync(context, user, AuditActions.HaAdd, "", $"sid={sid}; state={form["state"]}{groupDetail}",
            client => client.PostAsync("cluster/ha/resources", form, ct), ct: ct);
    }

    public async Task<OperationResult> RemoveHaAsync(string datacenterId, int vmId, AppUser user, CancellationToken ct)
    {
        var context = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        var sid = HaSid(context);
        if (!await HaResourceExistsAsync(context, sid, ct))
            throw await RefusedAsync(context, user, AuditActions.HaRemove,
                ApiException.InvalidState(string.Format(CultureInfo.CurrentCulture, Messages.Error_Ha_NotManaged, context.DisplayName)));

        return await ExecuteAsync(context, user, AuditActions.HaRemove, "", $"sid={sid}",
            client => client.DeleteAsync($"cluster/ha/resources/{Uri.EscapeDataString(sid)}", ct: ct), ct: ct);
    }

    /// <summary>Requested state of a VM already under HA (group and comment kept); a VM outside HA is refused, never added.</summary>
    private async Task<OperationResult> SetHaStateAsync(string datacenterId, int vmId, HaRequestedState state, AppUser user, CancellationToken ct)
    {
        var context = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        var sid = HaSid(context);
        if (!await HaResourceExistsAsync(context, sid, ct))
            throw await RefusedAsync(context, user, AuditActions.HaUpdate,
                ApiException.InvalidState(string.Format(CultureInfo.CurrentCulture, Messages.Error_Ha_NotManaged, context.DisplayName)));

        var value = state.ToString().ToLowerInvariant();
        return await ExecuteAsync(context, user, AuditActions.HaUpdate, "", $"sid={sid}; state={value}",
            client => client.PutAsync($"cluster/ha/resources/{Uri.EscapeDataString(sid)}", new Dictionary<string, string?> { ["state"] = value }, ct), ct: ct);
    }

    /// <summary>
    ///     Grouped put under HA: resource created in the started state, restarts and relocations from the settings (1 and 1, the Proxmox
    ///     defaults), without group or comment. Proxmox refuses a VM already under HA ("already defined"): it comes back as failed.
    /// </summary>
    private async Task<OperationResult> AddHaAsync(string datacenterId, int vmId, AppUser user, CancellationToken ct)
    {
        var context = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        await EnsureNotTemplateAsync(context, user, AuditActions.HaAdd, Messages.Error_Ha_Template);
        var sid = HaSid(context);
        var (restart, relocate) = (settings.GetInteger(OperationsSettings.HaMaxRestart).ToString(CultureInfo.InvariantCulture),
            settings.GetInteger(OperationsSettings.HaMaxRelocate).ToString(CultureInfo.InvariantCulture));
        var form = new Dictionary<string, string?> { ["sid"] = sid, ["state"] = "started", ["max_restart"] = restart, ["max_relocate"] = relocate };
        return await ExecuteAsync(context, user, AuditActions.HaAdd, "", $"sid={sid}; state=started; max_restart={restart}; max_relocate={relocate}",
            client => client.PostAsync("cluster/ha/resources", form, ct), ct: ct);
    }

    /// <summary>
    ///     Template refused before writing: Proxmox neither takes nor restores a snapshot of it ("you can't take a snapshot if it's a template")
    ///     and does not put it under HA (refusal midway).
    /// </summary>
    private async Task EnsureNotTemplateAsync(GuestContext context, AppUser user, string auditAction, string message)
    {
        // Refusal noted in the log, like the other HA refusals (RefusedAsync).
        if (context.Guest.IsTemplate)
            throw await RefusedAsync(context, user, auditAction, ApiException.InvalidState(string.Format(CultureInfo.CurrentCulture, message, context.Guest.Name)));
    }

    /// <summary>VM already declared in HA (read of cluster/ha/resources just before acting).</summary>
    private async Task<bool> IsUnderHaAsync(GuestTarget target, CancellationToken ct)
    {
        var context = await inventory.FindGuestAsync(target.DatacenterId, target.VmId, ct);
        return await HaResourceExistsAsync(context, HaSid(context), ct);
    }

    public async Task<IReadOnlyList<HaGroupDto>> GetHaGroupsAsync(string datacenterId, int vmId, CancellationToken ct)
    {
        var context = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        try
        {
            var groups = await clients.CreateReader(context.Datacenter).GetAsync<List<PveHaGroup>>("cluster/ha/groups", ct: ct);
            return groups.Where(g => !string.IsNullOrEmpty(g.Group))
                .OrderBy(g => g.Group, StringComparer.Ordinal)
                .Select(g => new HaGroupDto(g.Group, [.. HaAffinityRules.ParseNodes(g.Nodes).Keys.Order(StringComparer.Ordinal)]))
                .ToList();
        }
        catch (ProxmoxApiException ex)
        {
            // PVE 9: groups have become affinity rules; missing Sys.Audit right: the HA window keeps the current group.
            logger.LogInformation("Groupes HA de {Datacenter} illisibles : {Message}", context.Datacenter.Name, ex.Message);
            return [];
        }
    }

    private async Task<bool> HaResourceExistsAsync(GuestContext context, string sid, CancellationToken ct)
    {
        var resources = await clients.CreateReader(context.Datacenter).GetAsync<List<PveHaResource>>("cluster/ha/resources", ct: ct);
        return resources.Any(r => r.Sid == sid);
    }

    /// <summary>HA resource of the VM (group, comment), null if unreadable.</summary>
    private async Task<PveHaResource?> ReadHaResourceAsync(GuestContext context, ProxmoxClient reader, CancellationToken ct)
    {
        try
        {
            var sid = HaSid(context);
            return (await reader.GetAsync<List<PveHaResource>>("cluster/ha/resources", ct: ct)).FirstOrDefault(r => r.Sid == sid);
        }
        catch (ProxmoxApiException ex)
        {
            logger.LogInformation("Groupe HA de {Guest} illisible : {Message}", context.DisplayName, ex.Message);
            return null;
        }
    }

    private static string HaSid(GuestContext context) =>
        (context.Guest.Type == GuestType.Lxc ? "ct:" : "vm:") + context.Guest.VmId.ToString(CultureInfo.InvariantCulture);
}
