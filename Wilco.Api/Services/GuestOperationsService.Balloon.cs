using System.Globalization;
using Wilco.Connecteur.Zone;
using Wilco.Contrats;
using System.Text.Json;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Auth;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Services;

public partial interface IGuestOperationsService
{
    /// <summary>Dynamic RAM of the VM: state, current and proposed minimum, estimated reclaimable RAM (display only), RAM given to the guest.</summary>
    Task<GuestBalloonDto> GetBalloonAsync(string datacenterId, int vmId, CancellationToken ct);

    /// <summary>Sets the minimum memory of the balloon (<c>balloon</c> in the config), without a reboot if it is already active; audited.</summary>
    Task<OperationResult> SetBalloonAsync(string datacenterId, int vmId, long minimumMb, AppUser user, CancellationToken ct);

    /// <summary>Forces the balloon right away to the target (QEMU monitor), if the driver responds; audited.</summary>
    Task<OperationResult> BalloonNowAsync(string datacenterId, int vmId, long targetMb, AppUser user, CancellationToken ct);
}

/// <summary>Dynamic RAM (balloon) of a QEMU VM: <see cref="BalloonRules" /> for the rules, the "balloon" key of the config for writing.</summary>
internal sealed partial class GuestOperationsService
{
    public async Task<GuestBalloonDto> GetBalloonAsync(string datacenterId, int vmId, CancellationToken ct)
    {
        var context = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        var (reading, memoryMb, actual) = await ReadBalloonAsync(context, ct);
        var running = context.Guest.IsRunning;
        var state = BalloonRules.State(reading, running);
        var margin = settings.GetInteger(HealthSettings.BalloonMarginMb);
        var proposed = BalloonRules.ProposedMinimumMb(memoryMb, context.Guest.MemUsed, (int)settings.GetInteger(HealthSettings.BalloonCoefficient), margin);
        var reclaimable = running ? BalloonRules.ReclaimableBytes(memoryMb * ByteUnits.Mib, context.Guest.MemUsed, margin, reading.BalloonMb) : 0;
        return new GuestBalloonDto(state, memoryMb, reading.BalloonMb, proposed, reclaimable, actual, (int)settings.GetInteger(HealthSettings.BalloonReadDelaySeconds));
    }

    public async Task<OperationResult> SetBalloonAsync(string datacenterId, int vmId, long minimumMb, AppUser user, CancellationToken ct)
    {
        var context = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        var (reading, memoryMb, _) = await ReadBalloonAsync(context, ct);
        if (!BalloonRules.IsValidMinimum(minimumMb, memoryMb))
            throw ApiException.Validation(string.Format(CultureInfo.CurrentCulture, Messages.Balloon_MinimumRange, BalloonRules.MinimumFloorMb, memoryMb));
        if (reading.BalloonMb == minimumMb)
            throw ApiException.Validation(Messages.Validation_NothingToChange);
        var nextStart = context.Guest.IsRunning && reading.BalloonMb == 0;
        return await ExecuteAsync(context, user, AuditActions.SetBalloon,
            string.Format(CultureInfo.CurrentCulture, nextStart ? Messages.Task_BalloonNextStart : Messages.Task_Balloon, context.Guest.Name, minimumMb), $"balloon={minimumMb}",
            client => client.PutAsync($"{context.Path}/config", new Dictionary<string, string?> { ["balloon"] = minimumMb.ToString(CultureInfo.InvariantCulture) }, ct), ct: ct);
    }

    public async Task<OperationResult> BalloonNowAsync(string datacenterId, int vmId, long targetMb, AppUser user, CancellationToken ct)
    {
        var context = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        var (reading, memoryMb, _) = await ReadBalloonAsync(context, ct);
        if (BalloonRules.State(reading, context.Guest.IsRunning) is BalloonState.NoDriver)
            throw ApiException.Validation(Messages.Balloon_NoDriver);
        if (!BalloonRules.CanForce(BalloonRules.State(reading, context.Guest.IsRunning), targetMb, memoryMb, reading.BalloonMb ?? 0) || !context.Guest.IsRunning)
            throw ApiException.Validation(string.Format(CultureInfo.CurrentCulture, Messages.Balloon_NowRefused, BalloonRules.MinimumFloorMb, memoryMb));
        return await ExecuteAsync(context, user, AuditActions.BalloonNow,
            string.Format(CultureInfo.CurrentCulture, Messages.Task_BalloonNow, context.Guest.Name, targetMb), $"balloon {targetMb}",
            _ => SendBalloonAsync(context, user, targetMb, ct), ct: ct);
    }

    /// <summary>
    ///     Balloon target set by the catalog action (the QEMU monitor is never a generic write); the refusal of the
    ///     monitor (403) is told with the missing right. Without a Proxmox task (null).
    /// </summary>
    private async Task<string?> SendBalloonAsync(GuestContext context, AppUser user, long targetMb, CancellationToken ct)
    {
        try
        {
            await clients.GesteVmAsync(context.Datacenter, user, new Geste(GestesVm.Ballon, CatalogueVm.Ballon(context.Guest.Node, context.Guest.VmId, targetMb)), ct);
        }
        catch (ProxmoxApiException ex) when (ex.ProxmoxStatus == StatusCodes.Status403Forbidden)
        {
            throw ApiException.Forbidden(Messages.Balloon_MonitorRights);
        }

        return null;
    }

    /// <summary>Balloon facts: memory and balloon from the config, ballooninfo and given RAM from status/current (running VM only).</summary>
    private async Task<(BalloonReading Reading, long MemoryMb, long? ActualMb)> ReadBalloonAsync(GuestContext context, CancellationToken ct)
    {
        if (context.Guest.Type != GuestType.Qemu)
            throw ApiException.Validation(Messages.Balloon_ContainerHasNone);
        var reader = clients.CreateReader(context.Datacenter);
        var raw = PveJson.TextMap(await reader.GetAsync<JsonElement>($"{context.Path}/config", new Dictionary<string, string?> { ["current"] = "1" }, ct));
        var memory = long.TryParse(raw.GetValueOrDefault("memory"), NumberStyles.None, CultureInfo.InvariantCulture, out var m) ? m : 512;
        long? balloon = long.TryParse(raw.GetValueOrDefault("balloon"), NumberStyles.None, CultureInfo.InvariantCulture, out var b) ? b : null;
        var hasStats = false;
        long? actual = null;
        if (context.Guest.IsRunning)
        {
            var status = await reader.GetAsync<PveGuestStatus>($"{context.Path}/status/current", ct: ct);
            hasStats = BalloonRules.HasStats(status.Ballooninfo);
            actual = hasStats && status.Balloon is > 0 ? status.Balloon / ByteUnits.Mib : null;
        }

        return (new BalloonReading(memory, balloon, hasStats), memory, actual);
    }
}
