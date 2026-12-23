using System.Collections.Concurrent;
using Entities.Models;
using Entities.Settings;

namespace Wilco.Api.Services;

/// <summary>
///     <see cref="INodeSpecsService" /> kept in memory for repeated readings (Load report, MCP tool <c>list_nodes</c>): the hardware
///     of a node and its KSM are only read again from Proxmox and the management card after the duration of the setting
///     <see cref="MaterielCacheSettings.CacheMinutes" /> (0: never kept). Only successful readings are kept; an error is never retained, nor an
///     unreadable status or disk list from Proxmox, nor a management card that is configured but unreachable (read again at the next request).
/// </summary>
public interface INodeSpecsCache : INodeSpecsService
{
    /// <summary>
    ///     KSM of a node (bytes): <paramref name="read" /> only runs if the last value is older than the keep duration; null (unreadable) is not
    ///     kept.
    /// </summary>
    Task<double?> GetKsmAsync(string datacenterId, string node, Func<Task<double?>> read);

    /// <summary>
    ///     Forgets the kept hardware and KSM of all the nodes of a datacenter: the next reading goes to Proxmox (Refresh button of the Load
    ///     report).
    /// </summary>
    void Forget(string datacenterId);
}

internal sealed class NodeSpecsCache(INodeSpecsService inner, ISettingsService settings, TimeProvider time) : INodeSpecsCache
{
    private readonly ConcurrentDictionary<(string Kind, string Datacenter, string Node), (DateTimeOffset At, object Value)> _Entries = new();

    public Task<NodeHardwareSpecs> GetAsync(string datacenterId, string node, CancellationToken ct) =>
        KeptAsync("specs", datacenterId, node, () => inner.GetAsync(datacenterId, node, ct), specs => !specs.CardUnread && specs.Cpu is not null && specs.Disks is not null);

    public Task<double?> GetKsmAsync(string datacenterId, string node, Func<Task<double?>> read) =>
        KeptAsync("ksm", datacenterId, node, read, value => value is not null);

    public void Forget(string datacenterId)
    {
        foreach (var key in _Entries.Keys.Where(k => k.Datacenter == datacenterId))
            _Entries.TryRemove(key, out _);
    }

    private async Task<T> KeptAsync<T>(string kind, string datacenterId, string node, Func<Task<T>> read, Func<T, bool>? keep = null)
    {
        var minutes = Math.Max(0, settings.GetInteger(MaterielCacheSettings.CacheMinutes));
        var key = (kind, datacenterId, node);
        var now = time.GetUtcNow();
        if (minutes > 0 && _Entries.TryGetValue(key, out var entry) && entry.Value is T kept && now - entry.At < TimeSpan.FromMinutes(minutes))
            return kept;
        var value = await read();
        if (minutes > 0 && (keep?.Invoke(value) ?? true))
            _Entries[key] = (time.GetUtcNow(), value!);
        return value;
    }
}
