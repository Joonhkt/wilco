namespace Wilco.Api.Data;

/// <summary>
///     Finds an access point (PVE datacenter or PBS server) by its identifier: tasks and their logs
///     are followed the same way for both products.
/// </summary>
public interface IEndpointResolver
{
    Task<DatacenterRecord?> FindAsync(string id, CancellationToken ct);
    Task<IReadOnlyList<DatacenterRecord>> AllAsync(CancellationToken ct);
}

internal sealed class EndpointResolver(IDatacenterRepository datacenters, IPbsServerRepository pbs) : IEndpointResolver
{
    public async Task<DatacenterRecord?> FindAsync(string id, CancellationToken ct) =>
        await datacenters.GetAsync(id, ct) ?? await pbs.GetAsync(id, ct);

    public async Task<IReadOnlyList<DatacenterRecord>> AllAsync(CancellationToken ct) =>
        [.. await datacenters.GetAllAsync(ct), .. await pbs.GetAllAsync(ct)];
}
