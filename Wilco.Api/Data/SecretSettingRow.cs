using Microsoft.EntityFrameworkCore;
using Wilco.Api.Auth;

namespace Wilco.Api.Data;

/// <summary>
///     Secret of a module stored in the vault under a row of the settings (empty value in the database, except in rollback): reading,
///     writing and erasing shared by the Loki username and the Prometheus and Grafana tokens. <c>column</c>: vault domain
///     (<see cref="SecretsIntegrations" />); <c>rowKey</c>: key of the row; <c>label</c>: name of the secret in the log.
/// </summary>
internal sealed class SecretSettingRow(
    IDbContextFactory<WilcoDbContext> contexts,
    SecretsIntegrations secrets,
    TimeProvider time,
    ILogger logger,
    string column,
    string rowKey,
    string label)
{
    /// <summary>Secret in clear text, null if it is not saved or unreadable (master key changed).</summary>
    public async Task<string?> GetAsync(CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var stored = await db.AppSettings.AsNoTracking().Where(s => s.Key == rowKey).Select(s => s.Value).FirstOrDefaultAsync(ct);
        try
        {
            return secrets.Lire(column, rowKey, stored) is { Length: > 0 } secret ? secret : null;
        }
        catch (Exception ex) when (ex is System.Security.Cryptography.CryptographicException or FormatException or InvalidOperationException or ArgumentException)
        {
            logger.LogWarning("{Secret} illisible (clé maître changée ?) : ignoré", label);
            return null;
        }
    }

    /// <summary>True as soon as the row exists, readable or not.</summary>
    public async Task<bool> ExistsAsync(CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        return await db.AppSettings.AsNoTracking().AnyAsync(s => s.Key == rowKey, ct);
    }

    public async Task SetAsync(string secret, AppUser user, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = await db.AppSettings.FirstOrDefaultAsync(s => s.Key == rowKey, ct);
        var value = secrets.Colonne(secret);
        if (row is null)
            db.AppSettings.Add(new SettingRow { Key = rowKey, Value = value, UpdatedAt = time.GetUtcNow(), UpdatedBy = user.Email });
        else
            (row.Value, row.UpdatedAt, row.UpdatedBy) = (value, time.GetUtcNow(), user.Email);
        await db.SaveWithVaultAsync(() => secrets.Ecrire(column, rowKey, secret), ct);
    }

    public async Task DeleteAsync(CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        await db.AppSettings.Where(s => s.Key == rowKey).ExecuteDeleteAsync(ct);
        secrets.Effacer(column, rowKey);
    }
}
