using Entities.Models;
using Wilco.Api.Data;

namespace Wilco.Api.Tests.Support;

/// <summary>Network accesses in memory, read only: the firewalls and UniFi controllers given.</summary>
internal sealed class TargetsStore : INetworkAccessStore
{
    public IReadOnlyList<FirewallTarget> Firewalls { get; init; } = [];
    public IReadOnlyList<UnifiTarget> Unifi { get; init; } = [];

    public Task<IReadOnlyList<FirewallTarget>> GetFirewallTargetsAsync(CancellationToken ct) => Task.FromResult(Firewalls);
    public Task<IReadOnlyList<UnifiTarget>> GetUnifiTargetsAsync(CancellationToken ct) => Task.FromResult(Unifi);

    public Task PinHostKeyAsync(string id, string fingerprint, CancellationToken ct) => Task.CompletedTask;
    public Task<IReadOnlyList<NetworkFirewallDto>> GetFirewallsAsync(CancellationToken ct) => throw new NotSupportedException();
    public Task<NetworkFirewallDto?> SaveFirewallAsync(string? id, NetworkFirewallRequest request, string by, CancellationToken ct) => throw new NotSupportedException();
    public Task<NetworkFirewallDto?> DeleteFirewallAsync(string id, CancellationToken ct) => throw new NotSupportedException();
    public Task<IReadOnlyList<NetworkUnifiControllerDto>> GetUnifiAsync(CancellationToken ct) => throw new NotSupportedException();
    public Task<NetworkUnifiControllerDto?> SaveUnifiAsync(string? id, NetworkUnifiRequest request, string by, CancellationToken ct) => throw new NotSupportedException();
    public Task<NetworkUnifiControllerDto?> DeleteUnifiAsync(string id, CancellationToken ct) => throw new NotSupportedException();
}
