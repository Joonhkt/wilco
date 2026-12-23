using Entities.Interfaces;
using Entities.Services;
using Entities.Settings;

namespace Wilco.Services;

/// <summary>
///     Docker containers of each host VM of a datacenter, read like the Inventory (last reading kept by the API; a host never read yet is read then),
///     for "See the N objects in the Inventory" on the datacenter and node pages.
/// </summary>
internal static class DockerInventoryCounts
{
    /// <summary>Number of containers per host VM of the datacenter (empty if Docker is not readable: the Inventory then shows none either).</summary>
    public static async Task<IReadOnlyDictionary<(string DatacenterId, int VmId), int>> LoadAsync(IProxmoxApiClient api, PublicSettingsState settings,
        string datacenterId, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(api);
        ArgumentNullException.ThrowIfNull(settings);
        if ((await api.GetDockerAsync(ct)).Data is not { } overview)
            return new Dictionary<(string, int), int>();
        var hosts = overview.Hosts.Where(h => h.DatacenterId == datacenterId).ToList();
        if (hosts.Count == 0)
            return new Dictionary<(string, int), int>();
        using var gate = new SemaphoreSlim((int)Math.Max(1, await settings.GetIntegerAsync(DockerSettings.Parallel)));
        var reads = await Task.WhenAll(hosts.Select(async host =>
        {
            await gate.WaitAsync(ct);
            try
            {
                return (await api.ReadDockerHostAsync(host.DatacenterId, host.VmId, refresh: false, ct)).Data;
            }
            finally
            {
                gate.Release();
            }
        }));
        return InventoryDockerRules.CountByVm(reads);
    }
}
