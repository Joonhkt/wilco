using Microsoft.EntityFrameworkCore;
using Wilco.Api.Auth;
using Wilco.Api.Data;

namespace Wilco.Api.Modules.Grafana;

/// <summary>
///     Token of the Grafana service account: stored in the connector's vault like the integration secrets (the settings row
///     "systeme.grafana.jeton" only keeps its existence, empty in the database), never returned, never logged.
/// </summary>
public interface IGrafanaTokenStore
{
    /// <summary>Token in plain text (in memory only), or <c>null</c> if there is none or it is unreadable.</summary>
    Task<string?> GetAsync(CancellationToken ct);

    Task<bool> HasAsync(CancellationToken ct);

    Task SetAsync(string token, AppUser user, CancellationToken ct);

    Task DeleteAsync(CancellationToken ct);
}

internal sealed class GrafanaTokenStore(IDbContextFactory<WilcoDbContext> contexts, SecretsIntegrations secrets, TimeProvider time, ILogger<GrafanaTokenStore> logger)
    : IGrafanaTokenStore
{
    /// <summary>Settings row that names the token in the vault ("systeme." prefix: never read as a catalog setting).</summary>
    internal const string RowKey = "systeme.grafana.jeton";

    private readonly SecretSettingRow _Row = new(contexts, secrets, time, logger, SecretsIntegrations.Settings, RowKey, "Jeton de Grafana");

    public Task<string?> GetAsync(CancellationToken ct) => _Row.GetAsync(ct);

    public async Task<bool> HasAsync(CancellationToken ct) => await _Row.GetAsync(ct) is not null;

    public Task SetAsync(string token, AppUser user, CancellationToken ct) => _Row.SetAsync(token, user, ct);

    public Task DeleteAsync(CancellationToken ct) => _Row.DeleteAsync(ct);
}
