using System.Collections.Concurrent;
using Entities.Services;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Services;

/// <summary>
///     Size quota of the Ceph pools: Proxmox does not give it, the SSH key reads it ("ceph-pool-quotas", read only, neither arming nor
///     audit) on the node that answered for Ceph, provided its script is up to date. Kept <see cref="Lifetime" /> per datacenter; an
///     impossible reading (key missing, old script, silent node) leaves the quota unknown, never "none": the page guesses nothing.
/// </summary>
internal sealed class CephPoolQuotaReader(NodeSshService ssh, TimeProvider time, ILogger<CephPoolQuotaReader> logger)
{
    /// <summary>Lifetime of the kept reading (a quota rarely changes; "Set the quota" also forgets it at once).</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(2);

    /// <summary>Reading of the command at most (seconds).</summary>
    private static readonly TimeSpan _Limit = TimeSpan.FromSeconds(15);

    private readonly ConcurrentDictionary<string, (DateTimeOffset At, IReadOnlyDictionary<string, long>? Quotas)> _Cache = new(StringComparer.Ordinal);

    /// <summary>The datacenter's reading is forgotten (quota changed).</summary>
    public void Forget(string datacenterId) => _Cache.TryRemove(datacenterId, out _);

    /// <summary>The Ceph reading with the quota of each pool; as is if the quota cannot be read.</summary>
    public async Task<CephSnapshot> WithQuotasAsync(DatacenterRecord datacenter, CephSnapshot snapshot, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (snapshot.Pools is not { Count: > 0 } pools || snapshot.Node is not { } node)
            return snapshot;
        var quotas = await QuotasAsync(datacenter, node, ct);
        return quotas is null ? snapshot : snapshot with { Pools = [.. pools.Select(p => p with { QuotaBytes = quotas.TryGetValue(p.Name, out var bytes) ? bytes : 0 })] };
    }

    private async Task<IReadOnlyDictionary<string, long>?> QuotasAsync(DatacenterRecord datacenter, string node, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        if (_Cache.TryGetValue(datacenter.Id, out var cached) && now - cached.At < Lifetime)
            return cached.Quotas;
        IReadOnlyDictionary<string, long>? quotas = null;
        try
        {
            if (await ssh.IsReadyAsync(ct) && (await ssh.JoinedAsync(datacenter.Id, ct)).TryGetValue(node, out var version) && version >= NodeSshRules.CephPoolSince)
            {
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
                limit.CancelAfter(_Limit);
                var run = await ssh.RunAsync(datacenter, node, NodeSshCommand.CephPoolQuotas, AppUser.System, static _ => Task.CompletedTask, limit.Token);
                if (run.Success)
                    quotas = CephPoolRules.ParseQuotas(run.Output);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogInformation("Quota des pools Ceph de {Datacenter} illisible : {Message}", datacenter.Name, ex.Message);
        }

        _Cache[datacenter.Id] = (now, quotas);
        return quotas;
    }
}
