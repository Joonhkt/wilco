using System.Globalization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Validation;
using Wilco.Api.Auth;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Services;

/// <summary>Snapshots of a VM: list, creation, rollback, deletion.</summary>
internal sealed partial class GuestOperationsService
{
    public async Task<IReadOnlyList<SnapshotDto>> GetSnapshotsAsync(string datacenterId, int vmId, CancellationToken ct)
    {
        var context = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        var snapshots = await ReadSnapshotsAsync(context, ct);
        if (snapshots.Count == 0)
            return snapshots;
        // "By" column: who took it in the application (audit); nothing for a snapshot taken outside the application.
        var creations = await auditLog.GetSnapshotCreationsAsync(context.Datacenter.Id, context.Guest.VmId, ct);
        return [.. snapshots.Select(s => s with { CreatedBy = SnapshotAuthorRules.AuthorOf(s.Name, s.Created, creations) })];
    }

    public async Task<OperationResult> CreateSnapshotAsync(string datacenterId, int vmId, SnapshotCreateRequest request, AppUser user,
        CancellationToken ct)
    {
        if ((ProxmoxValidator.SnapshotName(request.Name) ?? ProxmoxValidator.Description(request.Description)
                ?? SnapshotExpiryRules.ValidateAtCreation(request.AutoDelete, request.AutoDeleteHours)) is { } error)
            throw ApiException.Validation(error);

        var context = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        await EnsureNotTemplateAsync(context, user, AuditActions.SnapshotCreate, Messages.Error_Snapshot_Template);
        if (await EfiWithoutOvmfAsync(clients, context, ct))
            throw ApiException.InvalidState(Messages.Error_Snapshot_EfiWithoutOvmf);
        var snapshots = await ReadSnapshotsAsync(context, ct);
        if (snapshots.Any(s => s.Name == request.Name))
            throw ApiException.Conflict(string.Format(CultureInfo.CurrentCulture, Messages.Error_Snapshot_Exists, request.Name));

        // RAM is only included for a running QEMU VM.
        var includeRam = request.IncludeRam && context.Guest is { Type: GuestType.Qemu, IsRunning: true };
        var form = new Dictionary<string, string?> { ["snapname"] = request.Name, ["description"] = request.Description };
        if (context.Guest.Type == GuestType.Qemu)
            form["vmstate"] = includeRam ? "1" : "0";

        return await ExecuteAsync(context, user, AuditActions.SnapshotCreate,
            string.Format(CultureInfo.CurrentCulture, Messages.Task_SnapshotCreate, context.Guest.Name, LaboRules.ShownSnapshotName(request.Name, context.Guest.Tags)),
            $"snapshot « {request.Name} », {(includeRam ? "avec" : "sans")} la RAM",
            client => client.PostAsync($"{context.Path}/snapshot", form, ct), ct: ct);
    }

    public async Task<OperationResult> RollbackSnapshotAsync(string datacenterId, int vmId, string snapshot, SnapshotRollbackRequest request,
        AppUser user, CancellationToken ct)
    {
        var context = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        await EnsureNotTemplateAsync(context, user, AuditActions.SnapshotRollback, Messages.Error_Snapshot_Template);
        EnsureConfirmed(context, request.ConfirmName);
        var target = await EnsureSnapshotShownAsync(context, user, AuditActions.SnapshotRollback, snapshot, request.Created, ct);

        if (request.KeepCurrent)
            await EnsureKeepCurrentPossibleAsync(context, ct);
        if (request.KeepCurrent)
            await KeepCurrentStateAsync(context, snapshot, user, ct);

        var form = request.StartAfter ? new Dictionary<string, string?> { ["start"] = "1" } : null;
        var result = await ExecuteAsync(context, user, AuditActions.SnapshotRollback,
            string.Format(CultureInfo.CurrentCulture, Messages.Task_SnapshotRollback, context.Guest.Name, LaboRules.ShownSnapshotName(snapshot, context.Guest.Tags)),
            $"snapshot « {snapshot} »{(request.StartAfter ? ", puis démarrage" : "")}",
            client => client.PostAsync($"{context.Path}/snapshot/{Uri.EscapeDataString(snapshot)}/rollback", form, ct), ct: ct);
        // Proxmox stops the VM by itself, and only starts it again at the very end: failed on the way, nobody else would say that it is off.
        if (context.Guest.IsRunning && (request.StartAfter || target.IncludesRam) && result.Upid is { } upid)
            _ = NoteOffAfterAsync(datacenterId, vmId, upid, startsAtItsEnd: true);
        return result;
    }

    /// <summary>
    ///     Running QEMU VM whose config has "efidisk0" without the "ovmf" BIOS: its live snapshot (and its deletion) fails on "drive-efidisk0"
    ///    . The config is only read for a running QEMU; unreadable: false (Proxmox will answer by itself).
    /// </summary>
    internal static async Task<bool> EfiWithoutOvmfAsync(IProxmoxClientFactory clients, GuestContext context, CancellationToken ct)
    {
        if (context.Guest is not { Type: GuestType.Qemu, IsRunning: true })
            return false;
        try
        {
            var config = GuestConfigParser.Parse(context.Guest.Type,
                await clients.RawConfigAsync(context, ct));
            return SnapshotQemuRules.EfiWithoutOvmf(context.Guest.Type, true, config.Disks, config.Bios);
        }
        catch (ApiException)
        {
            return false;
        }
    }

    /// <summary>On ZFS, Proxmox only goes back to the most recent snapshot: refused before taking the snapshot of the current state.</summary>
    private async Task EnsureKeepCurrentPossibleAsync(GuestContext context, CancellationToken ct)
    {
        var config = GuestConfigParser.Parse(context.Guest.Type,
            await clients.RawConfigAsync(context, ct));
        if (SnapshotLastRules.OnZfs(config.Disks, await inventory.GetStoragesAsync(context.Datacenter, ct)))
            throw ApiException.InvalidState(Messages.Error_Snapshot_KeepZfs);
    }

    /// <summary>
    ///     "Snapshot of the current state before": "avant-retour-JJMM-HHMM" taken and awaited before the rollback; if it fails, nothing is
    ///     overwritten (the rollback does not happen).
    /// </summary>
    private async Task KeepCurrentStateAsync(GuestContext context, string target, AppUser user, CancellationToken ct)
    {
        var name = SnapshotLastRules.BeforeRollbackName(time.GetLocalNow(), (await ReadSnapshotsAsync(context, ct)).Select(s => s.Name));
        var kept = await CreateSnapshotAsync(context.Datacenter.Id, context.Guest.VmId,
            new SnapshotCreateRequest { Name = name, Description = string.Format(CultureInfo.CurrentCulture, Messages.Snapshot_BeforeRollback_Description, target) }, user, ct);
        if (kept.Upid is { } upid && (await tracker.WaitAsync(upid, ct)).State is not (TaskState.Ok or TaskState.Warning))
            throw ApiException.InvalidState(string.Format(CultureInfo.CurrentCulture, Messages.Error_Snapshot_KeepFailed, name));
    }

    public async Task<OperationResult> DeleteSnapshotAsync(string datacenterId, int vmId, string snapshot, string confirmName, AppUser user,
        CancellationToken ct, DateTimeOffset? created = null)
    {
        var context = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        EnsureConfirmed(context, confirmName);
        await EnsureSnapshotShownAsync(context, user, AuditActions.SnapshotDelete, snapshot, created, ct);
        if (await EfiWithoutOvmfAsync(clients, context, ct))
            throw ApiException.InvalidState(Messages.Error_SnapshotDelete_EfiWithoutOvmf);

        var result = await ExecuteAsync(context, user, AuditActions.SnapshotDelete,
            string.Format(CultureInfo.CurrentCulture, Messages.Task_SnapshotDelete, context.Guest.Name, LaboRules.ShownSnapshotName(snapshot, context.Guest.Tags)), $"snapshot « {snapshot} »",
            client => client.DeleteAsync($"{context.Path}/snapshot/{Uri.EscapeDataString(snapshot)}", ct: ct), ct: ct);
        // Whatever the caller (interface, MCP, action plan, maintenance, Lab): its planned deletion must not target a future snapshot of the same name.
        // Resolved on demand: the planned deletions service depends on this one. Only the "planned" rows are cancelled, never the one in progress.
        // Cancelled right away (the UPID is returned, the caller tracks it): a row created later for a snapshot recreated with the same name is never touched.
        // If the task fails (rbd error, timeout), they are set back to "planned" in the background; if the API restarts during the task, they stay
        // cancelled (safe side: nothing is deleted by mistake).
        if (services.GetService<ISnapshotExpiryService>() is { } expiries)
        {
            var cancelled = await expiries.CancelForSnapshotAsync(datacenterId, vmId, snapshot, null, ct);
            if (result.Upid is { } upid && cancelled.Count > 0)
                _ = RestoreWhenNotDeletedAsync(upid, cancelled, snapshot);
        }

        return result;
    }

    private async Task RestoreWhenNotDeletedAsync(string upid, IReadOnlyList<long> ids, string snapshot)
    {
        try
        {
            // The request is over when the task ends: its database context is closed, hence a separate scope.
            var scopes = services.GetRequiredService<IServiceScopeFactory>();
            using var limit = new CancellationTokenSource(TimeSpan.FromHours(2));
            if (!SnapshotExpiryRules.RestoreAfterFailedDelete((await tracker.WaitAsync(upid, limit.Token)).State))
                return;
            await using var scope = scopes.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<ISnapshotExpiryService>().RestoreAsync(ids, CancellationToken.None);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            logger.LogWarning(ex, "Suppression prévue d'un snapshot : remise en prévue impossible après l'échec de la suppression à la main ({Snapshot})", snapshot);
        }
    }
}
