using System.Security.Cryptography;
using System.Text.Json;
using Entities.Models;
using Entities.Validation;
using Microsoft.EntityFrameworkCore;
using Entities.Services;

namespace Wilco.Api.Data;

/// <summary>
///     Settings of an integration as stored, secret decrypted. Never leaves the API: the front end receives an
///     <see cref="IntegrationDto" /> without the secret.
/// </summary>
public sealed record IntegrationSettings
{
    public required IntegrationType Type { get; init; }
    public bool Enabled { get; init; }

    /// <summary>Mail: server; Odoo: base URL; Teams: webhook host (display only).</summary>
    public string Url { get; init; } = "";

    public int? Port { get; init; }
    public string Username { get; init; } = "";

    /// <summary>Secret in clear text (encrypted at rest by the repository): SMTP password, Teams webhook URL or Odoo API key.</summary>
    public string? Secret { get; init; }

    public IntegrationOptions Options { get; init; } = new();

    /// <summary>Null as long as the settings have never been saved.</summary>
    public DateTimeOffset? UpdatedAt { get; init; }

    public string UpdatedBy { get; init; } = "";
    public DateTimeOffset? LastTestAt { get; init; }
    public bool? LastTestSuccess { get; init; }
    public string? LastTestMessage { get; init; }

    /// <summary>Saved secret that cannot be decrypted (master key changed): treated as absent.</summary>
    public bool SecretUnreadable { get; init; }

    public bool HasSecret => !string.IsNullOrEmpty(Secret);

    public bool IsComplete => IntegrationValidator.IsComplete(Type, Url, Username, HasSecret, Options);

    /// <summary>Enabled and complete: notifications go out through this channel.</summary>
    public bool IsReady => Enabled && IsComplete;

    /// <summary>Mail: effective port (the usual port of the encryption if none is entered).</summary>
    public int SmtpPort => Port ?? IntegrationValidator.DefaultSmtpPort(Options.Security);

    /// <summary>Default settings of a type never saved.</summary>
    public static IntegrationSettings Default(IntegrationType type) => type switch
    {
        IntegrationType.Smtp => new IntegrationSettings
        {
            Type = type, Options = new IntegrationOptions { Security = SmtpSecurity.StartTls }
        },
        IntegrationType.Odoo => new IntegrationSettings
        {
            Type = type,
            Options = new IntegrationOptions
            {
                Model = IntegrationValidator.DefaultOdooModel, RequesterEmailField = IntegrationValidator.DefaultRequesterEmailField
            }
        },
        _ => new IntegrationSettings { Type = type }
    };

    /// <summary>
    ///     Same connection (address, port, account, secret, options): the test of one holds for the others. The mail recipients and the displayed
    ///     sender name do not count: changing them does not change what the test proved (the "last test" is kept).
    /// </summary>
    public bool SameConnection(IntegrationSettings other) =>
        Type == other.Type && Url == other.Url && Port == other.Port && Username == other.Username && Secret == other.Secret
        && IntegrationStore.SerializeOptions(Connection(Options)) == IntegrationStore.SerializeOptions(Connection(other.Options));

    private static IntegrationOptions Connection(IntegrationOptions options) => options with { ItRecipients = [], FromName = null };

    /// <summary>The secret is never displayed, not even in the logs.</summary>
    public override string ToString() => $"Intégration {Type} ({Url})";
}

/// <summary>Integration settings: one row per type, secret encrypted (AES-256-GCM) on write, decrypted on read.</summary>
public interface IIntegrationStore
{
    /// <summary>Settings of a type (the default ones if it was never saved).</summary>
    Task<IntegrationSettings> GetAsync(IntegrationType type, CancellationToken ct);

    Task<IReadOnlyDictionary<IntegrationType, IntegrationSettings>> GetManyAsync(IReadOnlyCollection<IntegrationType> types, CancellationToken ct);
    Task<bool> ExistsAsync(IntegrationType type, CancellationToken ct);
    Task SaveAsync(IntegrationSettings settings, CancellationToken ct);
    Task SetLastTestAsync(IntegrationType type, DateTimeOffset at, bool success, string message, CancellationToken ct);
}

internal sealed class IntegrationStore(IDbContextFactory<WilcoDbContext> contexts, SecretsIntegrations secrets, ILogger<IntegrationStore> logger)
    : IIntegrationStore
{
    private static readonly JsonSerializerOptions _Json = new(JsonSerializerDefaults.Web);

    public async Task<IntegrationSettings> GetAsync(IntegrationType type, CancellationToken ct) =>
        (await GetManyAsync([type], ct))[type];

    public async Task<IReadOnlyDictionary<IntegrationType, IntegrationSettings>> GetManyAsync(IReadOnlyCollection<IntegrationType> types,
        CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var rows = await db.Integrations.AsNoTracking().Where(i => types.Contains(i.Type)).ToListAsync(ct);
        return types.Distinct().ToDictionary(t => t, t => rows.FirstOrDefault(r => r.Type == t) is { } row ? Read(row) : IntegrationSettings.Default(t));
    }

    public async Task<bool> ExistsAsync(IntegrationType type, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        return await db.Integrations.AnyAsync(i => i.Type == type, ct);
    }

    public async Task SaveAsync(IntegrationSettings settings, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = await db.Integrations.FirstOrDefaultAsync(i => i.Type == settings.Type, ct);
        if (row is null)
        {
            row = new IntegrationRow { Type = settings.Type };
            db.Integrations.Add(row);
        }

        row.Enabled = settings.Enabled;
        row.Url = settings.Url;
        row.Port = settings.Port;
        row.Username = settings.Username;
        // Secret in the connector vault: empty column, except in rollback to a version without a vault.
        row.Secret = string.IsNullOrEmpty(settings.Secret) ? null : secrets.Colonne(settings.Secret);
        row.Options = SerializeOptions(settings.Options);
        row.UpdatedAt = (settings.UpdatedAt ?? DateTimeOffset.UtcNow).ToUniversalTime();
        row.UpdatedBy = settings.UpdatedBy;
        row.LastTestAt = settings.LastTestAt?.ToUniversalTime();
        row.LastTestSuccess = settings.LastTestSuccess;
        row.LastTestMessage = TextRules.CutOrNull(settings.LastTestMessage, 1000);
        await db.SaveWithVaultAsync(() =>
        {
            if (string.IsNullOrEmpty(settings.Secret))
                secrets.Effacer(SecretsIntegrations.Integrations, settings.Type.ToString());
            else
                secrets.Ecrire(SecretsIntegrations.Integrations, settings.Type.ToString(), settings.Secret);
        }, ct);
    }

    public async Task SetLastTestAsync(IntegrationType type, DateTimeOffset at, bool success, string message, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var utc = at.ToUniversalTime();
        var text = TextRules.CutOrNull(message, 1000);
        await db.Integrations.Where(i => i.Type == type)
            .ExecuteUpdateAsync(s => s.SetProperty(i => i.LastTestAt, utc).SetProperty(i => i.LastTestSuccess, success).SetProperty(i => i.LastTestMessage, text), ct);
    }

    internal static string SerializeOptions(IntegrationOptions options) => JsonSerializer.Serialize(options, _Json);

    private IntegrationSettings Read(IntegrationRow row)
    {
        string? secret = null;
        var unreadable = false;
        if (row.Secret is { } stored)
        {
            try
            {
                secret = secrets.Lire(SecretsIntegrations.Integrations, row.Type.ToString(), stored);
            }
            catch (Exception ex) when (ex is CryptographicException or ArgumentException or FormatException)
            {
                // Master key changed or damaged value: the integration is treated as without a secret, the admin types it again.
                unreadable = true;
                logger.LogWarning("Secret de l'intégration {Type} indéchiffrable : à ressaisir", row.Type);
            }
        }

        return new IntegrationSettings
        {
            Type = row.Type,
            Enabled = row.Enabled,
            Url = row.Url,
            Port = row.Port,
            Username = row.Username,
            Secret = secret,
            Options = JsonSerializer.Deserialize<IntegrationOptions>(row.Options, _Json) ?? new IntegrationOptions(),
            UpdatedAt = row.UpdatedAt,
            UpdatedBy = row.UpdatedBy,
            LastTestAt = row.LastTestAt,
            LastTestSuccess = row.LastTestSuccess,
            LastTestMessage = row.LastTestMessage,
            SecretUnreadable = unreadable
        };
    }
}
