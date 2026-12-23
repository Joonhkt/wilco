using System.Globalization;
using System.Text.Json;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Entities.Validation;
using Wilco.Api.Auth;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Services;

public partial interface IGuestOperationsService
{
    /// <summary>
    ///     Network card targeted by "Plug back in" / "Unplug" (read only): its state, its declared fixed addresses and, when it is
    ///     unplugged, the running machines that already declare one of them.
    /// </summary>
    Task<GuestNicLinkDto> GetNicLinkAsync(string datacenterId, int vmId, string key, CancellationToken ct);

    /// <summary>
    ///     Plugs back in or unplugs a network card (<c>link_down</c> of its netN line, the rest kept): under arming veto, audited
    ///     (no. 68). Refused if the card is already in the wanted state.
    /// </summary>
    Task<OperationResult> SetNicLinkAsync(string datacenterId, int vmId, string key, bool connected, AppUser user, CancellationToken ct);
}

/// <summary>Network card of a VM or container plugged or unplugged: <c>PUT …/config</c> with the netN line rewritten.</summary>
internal sealed partial class GuestOperationsService
{
    public async Task<GuestNicLinkDto> GetNicLinkAsync(string datacenterId, int vmId, string key, CancellationToken ct)
    {
        if (ProxmoxValidator.NetKey(key) is { } invalid)
            throw ApiException.Validation(invalid);
        var context = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        var raw = await clients.RawConfigAsync(context, ct);
        var line = raw.GetValueOrDefault(key) ?? throw ApiException.Validation(string.Format(CultureInfo.CurrentCulture, Messages.Error_Config_UnknownNet, key));
        var network = GuestConfigParser.ParseNetwork(context.Guest.Type, key, line);
        var ips = NicLinkRules.CardIps(raw, key);
        var down = NicLinkRules.IsLinkDown(line);
        return new GuestNicLinkDto
        {
            Key = key, Connected = !down, Bridge = network.Bridge, Mac = network.Mac, Ips = ips,
            // Plugging back a copy next to its original: two machines on the same address; a warning, not a refusal.
            Conflicts = down && ips.Count > 0 ? await RunningWithSameIpAsync(context, ips, ct) : []
        };
    }

    public async Task<OperationResult> SetNicLinkAsync(string datacenterId, int vmId, string key, bool connected, AppUser user, CancellationToken ct)
    {
        if (ProxmoxValidator.NetKey(key) is { } invalid)
            throw ApiException.Validation(invalid);
        var context = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        var raw = await clients.RawConfigAsync(context, ct);
        var line = raw.GetValueOrDefault(key) ?? throw ApiException.Validation(string.Format(CultureInfo.CurrentCulture, Messages.Error_Config_UnknownNet, key));
        if (NicLinkRules.IsLinkDown(line) != connected)
            throw ApiException.Validation(string.Format(CultureInfo.CurrentCulture, connected ? Messages.NicLink_AlreadyOn : Messages.NicLink_AlreadyOff, key));
        var value = NicLinkRules.WithLink(line, connected);
        return await ExecuteAsync(context, user, AuditActions.GuestNicLink,
            string.Format(CultureInfo.CurrentCulture, connected ? Messages.Task_NicLinkOn : Messages.Task_NicLinkOff, context.Guest.Name, key),
            $"{key}: link_down={(connected ? 0 : 1)}",
            client => client.PutAsync($"{context.Path}/config", new Dictionary<string, string?> { [key] = value }, ct), ct: ct);
    }

    /// <summary>
    ///     Other running machines of the datacenter (never a template) that declare one of the addresses: their configurations are read
    ///     a few at a time, an unreadable one is skipped (it says nothing more).
    /// </summary>
    private async Task<IReadOnlyList<NicLinkConflictDto>> RunningWithSameIpAsync(GuestContext context, IReadOnlyList<string> ips, CancellationToken ct)
    {
        var running = (await inventory.GetGuestsAsync(context.Datacenter, ct))
            .Where(g => g.VmId != context.Guest.VmId && g.IsRunning && !g.IsTemplate)
            .ToList();
        using var gate = new SemaphoreSlim((int)Math.Max(1, settings.GetInteger(OperationsSettings.BulkParallelism)));
        var reader = clients.CreateReader(context.Datacenter);
        var reads = running.Select(async guest =>
        {
            await gate.WaitAsync(ct);
            try
            {
                var config = PveJson.TextMap(await reader.GetAsync<JsonElement>($"{new GuestContext(context.Datacenter, guest).Path}/config", ct: ct));
                return (guest.VmId, guest.Name, guest.Pool, Ips: NicLinkRules.AllIps(config));
            }
            catch (ApiException ex)
            {
                logger.LogDebug("Rebrancher : configuration de la machine {VmId} non lue : {Message}", guest.VmId, ex.Message);
                return (guest.VmId, guest.Name, guest.Pool, Ips: (IReadOnlyList<string>)[]);
            }
            finally
            {
                gate.Release();
            }
        });
        return NicLinkRules.Conflicts(ips, await Task.WhenAll(reads));
    }
}
