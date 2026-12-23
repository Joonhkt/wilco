using System.Globalization;
using System.Text.Json;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Services;

/// <summary>
///     HA service in error: removed then put back with the same options. Never state=disabled, which stops the VM
///     (<c>next_state_error</c> of pve-ha-manager).
/// </summary>
internal sealed partial class GuestOperationsService
{
    public async Task<OperationResult> RepairHaAsync(string datacenterId, int vmId, AppUser user, CancellationToken ct)
    {
        var context = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        var sid = HaSid(context);
        var reader = clients.CreateReader(context.Datacenter);
        var service = await HaServiceAsync(reader, sid, ct);
        if (!HaRepairRules.InError(service?.CrmState))
            throw await RefusedAsync(context, user, AuditActions.HaUpdate,
                ApiException.InvalidState(string.Format(CultureInfo.CurrentCulture, Messages.Ha_Repair_NotInError, context.DisplayName)));
        using var held = await HoldAsync(context, user);
        var (options, usesRules) = await PrepareRemovalAsync(context, reader, sid, service?.RequestState, user, ct);
        await RemoveAsync(context, reader, user, options, usesRules, IHaPutBackStore.Repair, $"sid={sid}; repair: removed, put back next ({Describe(options)})", ct);
        var (result, still) = await PutBackAsync(context, reader, options, user);
        return still is null ? result : throw ApiException.InvalidState(still);
    }

    public async Task<HaResourceOptions> TakeOutOfHaAsync(string datacenterId, int vmId, AppUser user, CancellationToken ct)
    {
        var context = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        var sid = HaSid(context);
        var reader = clients.CreateReader(context.Datacenter);
        var (options, usesRules) = await PrepareRemovalAsync(context, reader, sid, (await HaServiceAsync(reader, sid, ct))?.RequestState, user, ct);
        await RemoveAsync(context, reader, user, options, usesRules, IHaPutBackStore.Maintenance, $"sid={sid}; out of HA to migrate ({Describe(options)})", ct);
        return options;
    }

    public async Task<string?> PutBackUnderHaAsync(string datacenterId, int vmId, HaResourceOptions options, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(options);
        var context = await inventory.FindGuestAsync(datacenterId, vmId, CancellationToken.None);
        if (await ReplacedSinceTakenOutAsync(context, options, user) is { } replaced)
            return replaced;
        return (await PutBackAsync(context, clients.CreateReader(context.Datacenter), options, user)).StillInError;
    }

    /// <summary>
    ///     Guard of a put-back under HA noted earlier (number reused, security): is the VM with the number still the one taken out of HA? A VM
    ///     of another type ("vm:108" noted, container 108 today) or born after the note (<see cref="GuestLifeRules.Replaced" />, creation
    ///     re-read, never the one kept in memory) is not put under HA: the note is erased, the refusal audited, and its text returned (line of the
    ///     maintenance job, Health refusal). Same VM, or nothing noted: null, the put-back runs as before.
    /// </summary>
    private async Task<string?> ReplacedSinceTakenOutAsync(GuestContext context, HaResourceOptions options, AppUser user)
    {
        var replaced = !string.Equals(HaSid(context), options.Sid, StringComparison.Ordinal);
        if (!replaced && putBacks is not null
                      && await putBacks.GetAsync(context.Datacenter.Id, context.Guest.VmId, CancellationToken.None) is { } noted)
        {
            var born = (await GuestCreationReader.ReadAsync(clients.CreateReader(context.Datacenter), context, auditLog, settings, CancellationToken.None)).Latest;
            replaced = GuestLifeRules.Replaced(noted.CreatedAt, born, TimeSpan.FromSeconds(settings.GetInteger(InventaireSettings.ReusedNumberMarginSeconds)));
        }

        if (!replaced)
            return null;
        if (putBacks is not null)
            await putBacks.RemoveAsync(context.Datacenter.Id, context.Guest.VmId, CancellationToken.None);
        var refusal = string.Format(CultureInfo.CurrentCulture, Messages.Ha_PutBack_Replaced, context.DisplayName, options.Sid);
        logger.LogWarning("{Guest} a repris le n° d'une VM sortie du HA ({Sid}) : pas de remise sous HA", context.DisplayName, options.Sid);
        return (await RefusedAsync(context, user, AuditActions.HaAdd, ApiException.InvalidState(refusal))).Message;
    }

    public async Task<OperationResult> PutBackPendingAsync(string datacenterId, int vmId, AppUser user, CancellationToken ct)
    {
        var context = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        var pending = putBacks is null ? null : await putBacks.GetAsync(datacenterId, vmId, ct);
        if (pending is null)
            throw await RefusedAsync(context, user, AuditActions.HaAdd,
                ApiException.InvalidState(string.Format(CultureInfo.CurrentCulture, Messages.Ha_Repair_NotPending, context.DisplayName)));
        using var held = await HoldAsync(context, user);
        if (await ReplacedSinceTakenOutAsync(context, pending.Options, user) is { } replaced)
            throw ApiException.InvalidState(replaced);
        var reader = clients.CreateReader(context.Datacenter);
        if (HaRepairRules.PutBackRefusal(pending.Options, null, await RunningAsync(context, reader, ct), context.DisplayName) is { } refusal)
            throw await RefusedAsync(context, user, AuditActions.HaAdd, ApiException.InvalidState(refusal));
        var (result, still) = await PutBackAsync(context, reader, pending.Options, user);
        return still is null ? result : throw ApiException.InvalidState(still);
    }

    public async Task<HaResourceOptions?> PendingPutBackAsync(string datacenterId, int vmId, CancellationToken ct) =>
        putBacks is null ? null : (await putBacks.GetAsync(datacenterId, vmId, ct))?.Options;

    public IDisposable? HoldPutBack(string datacenterId, int vmId) => putBacks?.Hold(datacenterId, vmId);

    /// <summary>Only one put-back at a time per VM in this process (VM page, Health, maintenance); already running: refusal audited.</summary>
    private async Task<IDisposable?> HoldAsync(GuestContext context, AppUser user)
    {
        if (putBacks is null)
            return null;
        return putBacks.Hold(context.Datacenter.Id, context.Guest.VmId)
               ?? throw await RefusedAsync(context, user, AuditActions.HaUpdate,
                   ApiException.InvalidState(string.Format(CultureInfo.CurrentCulture, Messages.Ha_Repair_Busy, context.DisplayName)));
    }

    /// <summary>
    ///     Before any removal: options re-read, safe put-back (a put-back that would stop the VM is refused, point 1), Proxmox version read
    ///     (purge=0 from PVE 9; unreadable: nothing is removed, point 6). Each refusal is audited.
    /// </summary>
    private async Task<(HaResourceOptions Options, bool UsesRules)> PrepareRemovalAsync(GuestContext context, ProxmoxClient reader, string sid, string? requestState,
        AppUser user, CancellationToken ct)
    {
        var options = await ReadHaOptionsAsync(context, reader, sid, user, ct);
        if (HaRepairRules.PutBackRefusal(options, requestState, await RunningAsync(context, reader, ct), context.DisplayName) is { } refusal)
            throw await RefusedAsync(context, user, AuditActions.HaUpdate, ApiException.InvalidState(refusal));
        var usesRules = HaRepairRules.UsesRules(await PveMajorAsync(reader, ct))
                        ?? throw await RefusedAsync(context, user, AuditActions.HaUpdate,
                            ApiException.InvalidState(string.Format(CultureInfo.CurrentCulture, Messages.Ha_Repair_VersionUnknown, context.DisplayName)));
        return (options, usesRules);
    }

    /// <summary>
    ///     Options written to the database BEFORE the removal; removal audited (HaRemove). Removal failed and resource still there: the row
    ///     is erased; answer lost, resource gone: the row stays (Health "Put back under HA").
    /// </summary>
    private async Task RemoveAsync(GuestContext context, ProxmoxClient reader, AppUser user, HaResourceOptions options, bool usesRules, string origin, string details,
        CancellationToken ct)
    {
        if (putBacks is not null)
            await putBacks.SaveAsync(context.Datacenter.Id, context.Guest.VmId, options, origin, user.Email, ct);
        try
        {
            await ExecuteAsync(context, user, AuditActions.HaRemove, "", details, async client =>
            {
                await client.DeleteAsync($"cluster/ha/resources/{Uri.EscapeDataString(options.Sid)}", HaRepairRules.RemoveQuery(usesRules), ct);
                return null;
            }, ct: ct);
        }
        catch (Exception) when (putBacks is not null)
        {
            if (await IsUnderHaAsync(reader, options.Sid, CancellationToken.None) is true)
                await putBacks.RemoveAsync(context.Datacenter.Id, context.Guest.VmId, CancellationToken.None);
            throw;
        }
    }

    /// <summary>
    ///     Put-back after the removal, without the request's token: wait for the manager, audited POST (HaAdd, success and failure), re-read
    ///     of the service. Failure: error with the recovery command, row kept. Returns the "still in error" message or null.
    /// </summary>
    private async Task<(OperationResult Result, string? StillInError)> PutBackAsync(GuestContext context, ProxmoxClient reader, HaResourceOptions options, AppUser user)
    {
        var limit = TimeSpan.FromSeconds(Math.Max(0, settings.GetInteger(OperationsSettings.HaRepairWaitSeconds)));
        var result = new OperationResult();
        var outcome = await HaPutBackFlow.RunAsync(new HaPutBackSteps(
            async t => HaRepairRules.StillKnown(await reader.GetAsync<JsonElement>("cluster/ha/status/manager_status", ct: t), options.Sid),
            async t => await IsUnderHaAsync(reader, options.Sid, t) ?? throw new InvalidOperationException("HA resources unreadable"),
            async t => result = await ExecuteAsync(context, user, AuditActions.HaAdd, "", $"sid={options.Sid}; back under HA ({Describe(options)})", async client =>
            {
                await client.PostAsync("cluster/ha/resources", HaRepairRules.AddForm(options), t);
                return null;
            }, ct: t),
            async t => (await HaServiceAsync(reader, options.Sid, t))?.CrmState,
            Task.Delay), limit);
        if (outcome.State == HaPutBackState.Failed)
        {
            logger.LogWarning("{Guest} n'est plus sous HA : remise refusée ({Message})", context.DisplayName, outcome.Error);
            throw ApiException.InvalidState(string.Format(CultureInfo.CurrentCulture, Messages.Ha_Repair_PutBackFailed, context.DisplayName, outcome.Error,
                HaRepairRules.AddCommand(options)));
        }

        if (putBacks is not null)
            await putBacks.RemoveAsync(context.Datacenter.Id, context.Guest.VmId, CancellationToken.None);
        return (result, outcome.State == HaPutBackState.Repaired
            ? null
            : string.Format(CultureInfo.CurrentCulture, Messages.Ha_Repair_StillInError, context.DisplayName, outcome.CrmState ?? Messages.Ha_Repair_NotRead));
    }

    private static async Task<PveHaStatusItem?> HaServiceAsync(ProxmoxClient reader, string sid, CancellationToken ct) =>
        (await reader.GetAsync<List<PveHaStatusItem>>("cluster/ha/status/current", ct: ct)).FirstOrDefault(s => s.Type == "service" && s.Sid == sid);

    /// <summary>Resource present in cluster/ha/resources; unreadable: null.</summary>
    private static async Task<bool?> IsUnderHaAsync(ProxmoxClient reader, string sid, CancellationToken ct = default)
    {
        try
        {
            return (await reader.GetAsync<List<PveHaResource>>("cluster/ha/resources", ct: ct)).Any(r => r.Sid == sid);
        }
        catch (Exception ex) when (ex is ProxmoxApiException or HttpRequestException or TaskCanceledException)
        {
            return null;
        }
    }

    /// <summary>Running VM, re-read on Proxmox (not the inventory, which may be dated).</summary>
    private static async Task<bool> RunningAsync(GuestContext context, ProxmoxClient reader, CancellationToken ct) =>
        string.Equals((await reader.GetAsync<PveGuestStatus>($"{context.Path}/status/current", ct: ct)).Status, "running", StringComparison.Ordinal);

    /// <summary>Major version of Proxmox VE (GET /version); unreadable: null.</summary>
    private static async Task<int?> PveMajorAsync(ProxmoxClient reader, CancellationToken ct)
    {
        try
        {
            return NicPinningRules.PveMajor(await reader.GetAsync<JsonElement>("version", ct: ct));
        }
        catch (Exception ex) when (ex is ProxmoxApiException or HttpRequestException)
        {
            return null;
        }
    }

    /// <summary>Resource options re-read just before the removal; VM outside HA: refusal audited.</summary>
    private async Task<HaResourceOptions> ReadHaOptionsAsync(GuestContext context, ProxmoxClient reader, string sid, AppUser user, CancellationToken ct)
    {
        var resource = (await reader.GetAsync<List<PveHaResource>>("cluster/ha/resources", ct: ct)).FirstOrDefault(r => r.Sid == sid)
                       ?? throw await RefusedAsync(context, user, AuditActions.HaUpdate,
                           ApiException.InvalidState(string.Format(CultureInfo.CurrentCulture, Messages.Error_Ha_NotManaged, context.DisplayName)));
        return OptionsOf(sid, resource);
    }

    /// <summary>Options of a resource read (GET /cluster/ha/resources), all kept for an identical put-back.</summary>
    internal static HaResourceOptions OptionsOf(string sid, PveHaResource resource) => new()
    {
        Sid = sid, State = resource.State, Group = resource.Group, MaxRestart = resource.MaxRestart, MaxRelocate = resource.MaxRelocate,
        Comment = resource.Comment, Failback = resource.Failback
    };

    private static string Describe(HaResourceOptions options) =>
        string.Join(", ", HaRepairRules.AddForm(options).Where(p => p.Key != "sid").Select(p => $"{p.Key}={p.Value}"));
}
