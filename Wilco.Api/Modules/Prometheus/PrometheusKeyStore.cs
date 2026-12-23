using Microsoft.EntityFrameworkCore;
using Wilco.Api.Auth;
using Wilco.Api.Data;

namespace Wilco.Api.Modules.Prometheus;

/// <summary>
///     Access token to Prometheus ("Authorization: Bearer", optional): stored in the connector's vault like the integration secrets
///    , never returned or logged. The settings row ("systeme.prometheus.jeton", outside the catalog) only carries
///     its existence (empty); on rollback to a version without a vault, it keeps it encrypted.
/// </summary>
public interface IPrometheusKeyStore
{
    /// <summary>Token in plain text, or null if there is none (or it is unreadable: master key changed).</summary>
    Task<string?> GetAsync(CancellationToken ct);

    Task<bool> ExistsAsync(CancellationToken ct);

    Task SetAsync(string token, AppUser user, CancellationToken ct);

    Task DeleteAsync(CancellationToken ct);
}

internal sealed class PrometheusKeyStore(IDbContextFactory<WilcoDbContext> contexts, SecretsIntegrations secrets, TimeProvider time, ILogger<PrometheusKeyStore> logger)
    : IPrometheusKeyStore
{
    /// <summary>Settings row that keeps the token ("systeme." prefix: never read as a catalog setting).</summary>
    internal const string RowKey = "systeme.prometheus.jeton";

    private readonly SecretSettingRow _Row = new(contexts, secrets, time, logger, SecretsIntegrations.Settings, RowKey, "Jeton de Prometheus");

    public Task<string?> GetAsync(CancellationToken ct) => _Row.GetAsync(ct);

    public Task<bool> ExistsAsync(CancellationToken ct) => _Row.ExistsAsync(ct);

    public Task SetAsync(string token, AppUser user, CancellationToken ct) => _Row.SetAsync(token, user, ct);

    public Task DeleteAsync(CancellationToken ct) => _Row.DeleteAsync(ct);
}
