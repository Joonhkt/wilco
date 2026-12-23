using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Wilco.Api.Data;

namespace Wilco.Api.HealthChecks;

/// <summary>Readiness: the PostgreSQL database answers. The Proxmox datacenters are not part of it: an unreachable
/// cluster is business data, not a reason to take the API out of service.</summary>
internal sealed class DatabaseHealthCheck(IDbContextFactory<WilcoDbContext> contexts) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            await using var db = await contexts.CreateDbContextAsync(cancellationToken);
            return await db.Database.CanConnectAsync(cancellationToken)
                ? HealthCheckResult.Healthy()
                : HealthCheckResult.Unhealthy("PostgreSQL ne répond pas");
        }
        catch (Exception ex)
        {
            return HealthCheckResult.Unhealthy("PostgreSQL inaccessible", ex);
        }
    }
}
