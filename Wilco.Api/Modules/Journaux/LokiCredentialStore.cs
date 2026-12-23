using Microsoft.EntityFrameworkCore;
using Wilco.Api.Auth;
using Wilco.Api.Data;

namespace Wilco.Api.Modules.Journaux;

/// <summary>
///     Loki password (Basic) or token (Bearer): stored in the connector's vault like the integration secrets (the
///     "systeme.loki.identifiant" settings row only keeps its name, empty in the database), never returned, never logged.
/// </summary>
public interface ILokiCredentialStore
{
    /// <summary>Secret in plain text (in memory only), or <c>null</c> if there is none or it is unreadable.</summary>
    Task<string?> GetAsync(CancellationToken ct);

    Task<bool> HasAsync(CancellationToken ct);

    Task SetAsync(string secret, AppUser user, CancellationToken ct);

    Task DeleteAsync(AppUser user, CancellationToken ct);
}

internal sealed class LokiCredentialStore(IDbContextFactory<WilcoDbContext> contexts, SecretsIntegrations secrets, TimeProvider time, ILogger<LokiCredentialStore> logger)
    : ILokiCredentialStore
{
    private readonly SecretSettingRow _Row = new(contexts, secrets, time, logger, SecretsIntegrations.Ia, SecretsIntegrations.LokiRow, "Identifiant de Loki");

    public Task<string?> GetAsync(CancellationToken ct) => _Row.GetAsync(ct);

    public async Task<bool> HasAsync(CancellationToken ct) => await _Row.GetAsync(ct) is not null;

    public Task SetAsync(string secret, AppUser user, CancellationToken ct) => _Row.SetAsync(secret, user, ct);

    public Task DeleteAsync(AppUser user, CancellationToken ct) => _Row.DeleteAsync(ct);
}
