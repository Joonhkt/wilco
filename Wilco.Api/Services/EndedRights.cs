using Entities.Models;
using Entities.Settings;
using Wilco.Api.Auth;
using Wilco.Api.Exceptions;

namespace Wilco.Api.Services;

/// <summary>Security: the rights given on a VM do not go to the next VM of its number (<see cref="IRightsService.SuspendGuestsAsync" />).</summary>
internal sealed class EndedRights(IRightsService rights, IGuestOperationsService guests, IAccessContext access, ISettingsService settings, TimeProvider time)
    : IGuestStateKeeper
{
    public Task ForgetGuestsAsync(string datacenterId, IReadOnlyCollection<int> vmIds, DateTimeOffset before, CancellationToken ct) =>
        rights.SuspendGuestsAsync(datacenterId, vmIds, before, ct);

    public Task<IReadOnlyCollection<int>> KeptGuestsAsync(string datacenterId, CancellationToken ct) => rights.GuestsWithRightsAsync(datacenterId, ct);

    /// <summary>
    ///     First reading after a startup: VMs deleted meanwhile, and VMs deleted then created again under the same number, whose rights are older
    ///     than the VM. Creation unknown: nothing changes.
    /// </summary>
    public async Task RetainGuestsAsync(string datacenterId, IReadOnlySet<int> alive, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(alive);
        var named = await rights.GuestsWithRightsAsync(datacenterId, ct);
        var gone = named.Where(vmId => !alive.Contains(vmId)).ToList();
        if (gone.Count > 0)
            await rights.SuspendGuestsAsync(datacenterId, gone, time.GetUtcNow(), ct);

        var margin = TimeSpan.FromSeconds(settings.GetInteger(InventaireSettings.ReusedNumberMarginSeconds));
        // The reading that started this may be that of a limited account.
        using var everything = access.Unrestricted();
        foreach (var vmId in named.Where(alive.Contains))
        {
            if (await CreationAsync(datacenterId, vmId, ct) is { Latest: { } born })
                await rights.SuspendGuestsAsync(datacenterId, [vmId], born - margin, ct);
        }
    }

    private async Task<GuestCreation?> CreationAsync(string datacenterId, int vmId, CancellationToken ct)
    {
        try
        {
            return await guests.GetCreationAsync(datacenterId, vmId, ct);
        }
        catch (ApiException ex) when (ex.StatusCode == StatusCodes.Status404NotFound)
        {
            // Still in the cluster, but the token does not see it any more.
            return null;
        }
    }
}
