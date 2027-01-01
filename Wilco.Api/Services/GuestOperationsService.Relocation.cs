using System.Globalization;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Wilco.Api.Auth;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;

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

/// <summary>What a move that did not end left on arrival: an unfinished copy, or nothing known when the arrival is <paramref name="Silent" />.</summary>
public sealed record CutCopy(string DestinationName, bool Silent);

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

    /// <summary>Unfinished live copy of this VM left by a cut move, this VM being then the only whole one, or arrival that does not answer; null: neither.</summary>
    Task<CutCopy?> CutCopyAsync(string datacenterId, int vmId, CancellationToken ct);

    /// <summary>
    ///     Refuses a VM of a move whose other side runs, or cannot be read: for a start offered by wilco, which never says "Start" on an unknown state.
    ///     The refusal is audited, like that of the button.
    /// </summary>
    Task EnsureNoTwinAsync(string datacenterId, int vmId, AppUser user, CancellationToken ct);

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

    /// <summary>
    ///     Why a VM of a move must not start: the same VM runs on the other side, with the same addresses. Original or copy, move ended or cut on its way
    ///     (Proxmox may have finished the copy alone). Null: it may start (never moved, other side stopped, gone or no longer the same machine; or
    ///     silent: this VM is then the only one left to start, unless <paramref name="mustBeRead" />).
    /// </summary>
    private async Task<string?> TwinRunsAsync(GuestContext context, CancellationToken ct, bool mustBeRead = false)
    {
        if (moves is null)
            return null;
        var (datacenterId, vmId) = (context.Datacenter.Id, context.Guest.VmId);
        // Both VMs of an ended move, the kept one and the other: either may have been started by hand since.
        var rows = (await moves.KeptAsync(ct)).Where(r => (r.SourceId == datacenterId && r.VmId == vmId) || (r.DestinationId == datacenterId && r.ArrivalVmId == vmId))
            .Concat(await moves.UnfinishedAsync(datacenterId, [vmId], ct)).DistinctBy(r => r.Id);
        foreach (var row in rows)
        {
            var (otherId, otherName, otherVmId) = row.SourceId == datacenterId && row.VmId == vmId
                ? (row.DestinationId, row.DestinationName, row.ArrivalVmId)
                : (row.SourceId, row.SourceName, row.VmId);
            try
            {
                var other = await inventory.FindGuestAsync(otherId, otherVmId, ct);
                var status = await clients.CreateReader(other.Datacenter).GetAsync<PveGuestStatus>($"{other.Path}/status/current", ct: ct);
                // A copy that waits for its end is listed as running: the only whole VM must be able to start beside it.
                if (status.Status == GuestStatuses.Running && status.QmpStatus != GuestStatuses.InMigrate && RelocationService.SameMachine(row.Type, await GetRawConfigAsync(datacenterId, vmId, ct), await GetRawConfigAsync(otherId, otherVmId, ct)))
                    return string.Format(CultureInfo.CurrentCulture, Messages.Relocation_Error_TwinRuns, row.Name, otherName, context.Datacenter.Name);
            }
            catch (ApiException ex)
            {
                logger.LogWarning("Démarrage de {Guest} gardée par un déménagement : {Datacenter} illisible ({Message})", row.Name, otherName, ex.Message);
                if (mustBeRead && ex.Code != ApiErrorCodes.NotFound)
                    return string.Format(CultureInfo.CurrentCulture, Messages.Relocation_Error_TwinUnread, row.Name, otherName, context.Datacenter.Name, ex.Message);
            }
        }

        return null;
    }

    public async Task EnsureNoTwinAsync(string datacenterId, int vmId, AppUser user, CancellationToken ct)
    {
        var context = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        if (await TwinRunsAsync(context, ct, mustBeRead: true) is { } twin)
            throw await RefusedAsync(context, user, AuditActions.FromPower(PowerAction.Start), ApiException.InvalidState(twin));
    }

    public async Task<CutCopy?> CutCopyAsync(string datacenterId, int vmId, CancellationToken ct)
    {
        if (moves is null)
            return null;
        CutCopy? silent = null;
        foreach (var row in (await moves.UnfinishedAsync(datacenterId, [vmId], ct)).Where(r => r.SourceId == datacenterId && r.VmId == vmId))
        {
            IReadOnlyDictionary<string, string> arrived;
            try
            {
                // Read now, beside the caches: a copy already deleted there says nothing about this VM any more.
                var copy = await inventory.FindFreshGuestAsync(row.DestinationId, row.ArrivalVmId, ct);
                var status = await clients.CreateReader(copy.Datacenter).GetAsync<PveGuestStatus>($"{copy.Path}/status/current", ct: ct);
                if (status.QmpStatus != GuestStatuses.InMigrate)
                    continue;
                arrived = await clients.RawConfigAsync(copy, ct);
            }
            catch (ApiException ex)
            {
                logger.LogInformation("Copy of {Guest} in {Datacenter} not read ({Message})", row.Name, row.DestinationName, ex.Message);
                if (ex.Code != ApiErrorCodes.NotFound)
                    silent ??= new CutCopy(row.DestinationName, true);
                continue;
            }

            if (RelocationService.SameMachine(row.Type, await GetRawConfigAsync(datacenterId, vmId, ct), arrived))
                return new CutCopy(row.DestinationName, false);
        }

        return silent;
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
