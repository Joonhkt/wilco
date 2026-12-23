using System.Globalization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Wilco.Api.Auth;
using Wilco.Api.Exceptions;

namespace Wilco.Api.Services;

/// <summary>
///     remote_migrate of a VM (Relocate, direct link): <paramref name="Endpoint" /> carries the destination token (secret included) and
///     only goes to Proxmox, never to the log; <paramref name="Host" /> (destination node) is what the audit keeps of it.
/// </summary>
public sealed record RemoteMigrateRequest(string Endpoint, string Host, string DestinationName, string TargetStorage, string TargetBridge, bool Online,
    int? TargetVmId = null)
{
    /// <summary>The target-endpoint is never written, not even in a log.</summary>
    public override string ToString() => $"remote_migrate → {DestinationName} ({Host})";
}

public partial interface IGuestOperationsService
{
    /// <summary>
    ///     Relocate by the direct link: POST …/remote_migrate to the other datacenter, under the chosen number (the same by default), the
    ///     original kept stopped at the source (delete=0); live for a running VM, restart for a running container. Audited (Relocate),
    ///     task tracked.
    /// </summary>
    Task<OperationResult> RemoteMigrateAsync(string datacenterId, int vmId, RemoteMigrateRequest request, AppUser user, CancellationToken ct);

    /// <summary>
    ///     Relocate by the shared PBS: restore at the destination, under the chosen number and with the same MAC addresses (neither "unique" nor
    ///     name changed). Audited (Relocate) in the name of the VM about to be born.
    /// </summary>
    Task<OperationResult> RelocationRestoreAsync(string datacenterId, string node, GuestType type, int vmId, string name, string volId, string? storage,
        AppUser user, CancellationToken ct);

    /// <summary>Configuration of a VM as Proxmox gives it (key → value), without digest.</summary>
    Task<IReadOnlyDictionary<string, string>> GetRawConfigAsync(string datacenterId, int vmId, CancellationToken ct);

    /// <summary>Network cards (bridge, VLAN, address) and cloud-init of a relocated VM, at the destination: PUT …/config, audited like a configuration.</summary>
    Task<OperationResult> RelocationNetworkAsync(string datacenterId, int vmId, IReadOnlyDictionary<string, string?> changes, AppUser user, CancellationToken ct);
}

internal sealed partial class GuestOperationsService
{
    public async Task<OperationResult> RemoteMigrateAsync(string datacenterId, int vmId, RemoteMigrateRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var context = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        var qemu = context.Guest.Type == GuestType.Qemu;
        var form = new Dictionary<string, string?>
        {
            ["target-endpoint"] = request.Endpoint,
            ["target-vmid"] = (request.TargetVmId ?? vmId).ToString(CultureInfo.InvariantCulture),
            ["target-storage"] = request.TargetStorage,
            ["target-bridge"] = request.TargetBridge,
            ["online"] = qemu && request.Online ? "1" : null,
            // A container does not leave live: stopped, copied, restarted at the destination.
            ["restart"] = !qemu && request.Online ? "1" : null
        };
        return await ExecuteAsync(context, user, AuditActions.Relocate,
            string.Format(CultureInfo.CurrentCulture, Messages.Relocation_Task_Remote, context.Guest.Name, request.DestinationName),
            $"{context.Guest.Node} → {request.DestinationName} ({request.Host}); target-vmid={request.TargetVmId ?? vmId}; online={request.Online}; " +
            $"target-storage={request.TargetStorage}; " +
            $"target-bridge={request.TargetBridge}; originale gardée",
            client => client.PostAsync($"{context.Path}/remote_migrate", form, ct), ct: ct);
    }

    public async Task<OperationResult> RelocationRestoreAsync(string datacenterId, string node, GuestType type, int vmId, string name, string volId,
        string? storage, AppUser user, CancellationToken ct)
    {
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var context = new GuestContext(datacenter, new GuestSummary
        {
            DatacenterId = datacenter.Id, DatacenterName = datacenter.Name, VmId = vmId, Type = type, Name = name, Node = node
        });
        if ((await maintenances.UnavailableTargetsAsync(datacenter, "", ct, needsKvm: type != GuestType.Lxc)).TryGetValue(node, out var maintenance))
        {
            throw await RefusedAsync(context, user, AuditActions.Relocate, ApiException.InvalidState(NodeKvmRules.TargetRefusal(node, maintenance)));
        }

        var qemu = type == GuestType.Qemu;
        var form = new Dictionary<string, string?>
        {
            ["vmid"] = vmId.ToString(CultureInfo.InvariantCulture),
            [qemu ? "archive" : "ostemplate"] = volId,
            ["restore"] = qemu ? null : "1",
            ["storage"] = storage
        };
        return await ExecuteAsync(context, user, AuditActions.Relocate,
            string.Format(CultureInfo.CurrentCulture, Messages.Relocation_Task_Restore, name, datacenter.Name),
            $"archive={volId}; nœud={node}; stockage={storage ?? "origine"}; n° {vmId}, mêmes MAC",
            client => client.PostAsync($"nodes/{Uri.EscapeDataString(node)}/{(qemu ? "qemu" : "lxc")}", form, ct), ct: ct);
    }

    public async Task<IReadOnlyDictionary<string, string>> GetRawConfigAsync(string datacenterId, int vmId, CancellationToken ct)
    {
        var context = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        var config = await clients.RawConfigAsync(context, ct);
        config.Remove("digest");
        return config;
    }

    public async Task<OperationResult> RelocationNetworkAsync(string datacenterId, int vmId, IReadOnlyDictionary<string, string?> changes, AppUser user,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(changes);
        var context = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        return await ExecuteAsync(context, user, AuditActions.UpdateConfig, "",
            "déménagée : " + string.Join("; ", changes.Select(c => $"{c.Key}={c.Value}")),
            client => client.PutAsync($"{context.Path}/config", changes, ct), ct: ct);
    }
}
