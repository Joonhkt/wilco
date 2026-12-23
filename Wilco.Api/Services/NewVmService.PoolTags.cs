using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Services;

/// <summary>Pool and tags of a new VM or a new LXC: suggested choices, pool checked before the job.</summary>
internal sealed partial class NewVmService
{
    public async Task<GuestPoolTagsOptionsDto> GetPoolTagsOptionsAsync(string datacenterId, string function, CancellationToken ct)
    {
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var pools = await ReadPoolsAsync(datacenter, ct);
        var registered = (await registry.GetAllAsync(ct)).Where(c => c.DatacenterId == datacenter.Id && !string.IsNullOrEmpty(c.Pool))
            .GroupBy(c => c.Pool!, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First().Name, StringComparer.Ordinal);
        var guests = await inventory.GetGuestsAsync(datacenter, ct);
        return ScopedPoolTags(datacenter.Id, access.Scope(function), pools, registered, guests);
    }

    /// <summary>
    ///     Choices limited to the scope of the function: pools (and their client) that the person has, or all on the whole datacenter; tags of
    ///     their VMs only; "no pool" reserved for the whole datacenter (a VM taken out of every pool would leave their scope).
    /// </summary>
    internal static GuestPoolTagsOptionsDto ScopedPoolTags(string datacenterId, AccessScope scope, IReadOnlyList<string> pools,
        IReadOnlyDictionary<string, string> clients, IEnumerable<GuestSummary> guests)
    {
        var whole = scope.CoversDatacenter(datacenterId);
        return new GuestPoolTagsOptionsDto
        {
            Pools =
            [
                .. pools.Where(p => whole || scope.CoversGuest(datacenterId, 0, p)).Order(StringComparer.Ordinal)
                    .Select(p => new PoolChoiceDto(p, clients.GetValueOrDefault(p)))
            ],
            Tags =
            [
                .. guests.Where(g => whole || scope.CoversGuest(datacenterId, g.VmId, g.Pool)).SelectMany(g => g.Tags)
                    .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)
            ],
            CanClearPool = whole
        };
    }

    private async Task<IReadOnlyList<string>> ReadPoolsAsync(DatacenterRecord datacenter, CancellationToken ct)
    {
        try
        {
            return [.. (await clients.CreateReader(datacenter).GetAsync<List<PvePoolListItem>>("pools", ct: ct)).Select(p => p.PoolId)];
        }
        catch (ApiException ex)
        {
            logger.LogInformation("Pools de {Datacenter} illisibles : {Message}", datacenter.Name, ex.Message);
            return [];
        }
    }

    /// <summary>The requested pool exists on the datacenter (empty: no pool, nothing to check). Pools unreadable: Proxmox will decide.</summary>
    private async Task EnsurePoolExistsAsync(DatacenterRecord datacenter, string? pool, CancellationToken ct, bool named = false)
    {
        if (string.IsNullOrWhiteSpace(pool))
            return;
        var pools = await ReadPoolsAsync(datacenter, ct);
        if (pools.Count > 0 && !pools.Contains(pool.Trim(), StringComparer.Ordinal))
            throw ApiException.Validation(named ? string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.Clone_PoolNotFound, pool.Trim()) : Messages.Error_Pool_NotFound);
    }
}
