using Wilco.Api.Services;
using Wilco.Connecteur.Proxmox;

namespace Wilco.Api.Tests.Support;

/// <summary>No cluster already declared: the duplicate refusal does not apply (tests that declare a same fake cluster several times).</summary>
internal sealed class NoClusterIdentityGuard : IClusterIdentityGuard
{
    public Task<ClusterCheck> CheckAsync(ProxmoxConnection connection, string? selfId, CancellationToken ct) => Task.FromResult(ClusterCheck.None);

    public Task<ClusterMove> CompareAsync(ProxmoxConnection before, ProxmoxConnection after, CancellationToken ct) => Task.FromResult(ClusterMove.None);
}
