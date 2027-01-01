using System.Security.Cryptography;
using Entities.Models;
using Entities.Services;
using Microsoft.EntityFrameworkCore;

namespace Wilco.Api.Data;

/// <summary>Webhook to call, address and secret decrypted: never leaves the API nor goes into a log (<see cref="ToString" /> masks them).</summary>
internal sealed record WebhookTarget(WebhookDto Webhook, string? Url, string? Secret)
{
    /// <summary>Enabled and address readable: notifications go out.</summary>
    public bool Ready => Webhook.Enabled && !string.IsNullOrEmpty(Url);

    public override string ToString() =>
        $"{nameof(WebhookTarget)} {{ Id = {Webhook.Id}, Name = {Webhook.Name}, Format = {Webhook.Format}, Host = {Webhook.Host}, " +
        $"Url = {(string.IsNullOrEmpty(Url) ? "(vide)" : "***")}, Secret = {(string.IsNullOrEmpty(Secret) ? "(vide)" : "***")} }}";
}

/// <summary>Outgoing webhooks in the database (requests already validated by the service), address and secret encrypted.</summary>
internal interface IWebhookStore
{
    Task<IReadOnlyList<WebhookDto>> GetAllAsync(CancellationToken ct);
    Task<IReadOnlyList<WebhookTarget>> GetTargetsAsync(CancellationToken ct);

    /// <summary>Creates (<paramref name="id" /> null) or replaces a webhook; empty address or secret: the saved ones; null if it does not exist.</summary>
    Task<WebhookDto?> SaveAsync(string? id, WebhookRequest request, string by, CancellationToken ct);

    Task<WebhookDto?> DeleteAsync(string id, CancellationToken ct);

    /// <summary>Remembers the outcome of the last test.</summary>
    Task RecordTestAsync(string id, bool success, string message, CancellationToken ct);
}

internal sealed class WebhookStore(IDbContextFactory<WilcoDbContext> contexts, SecretsIntegrations secrets, TimeProvider time, ILogger<WebhookStore> logger)
    : IWebhookStore
{
    public async Task<IReadOnlyList<WebhookDto>> GetAllAsync(CancellationToken ct) => [.. (await GetTargetsAsync(ct)).Select(t => t.Webhook)];

    public async Task<IReadOnlyList<WebhookTarget>> GetTargetsAsync(CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var rows = await db.Webhooks.AsNoTracking().ToListAsync(ct);
        return [.. rows.Select(Read).OrderBy(t => t.Webhook.Name, StringComparer.CurrentCultureIgnoreCase)];
    }

    public async Task<WebhookDto?> SaveAsync(string? id, WebhookRequest request, string by, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = id is null ? null : await db.Webhooks.FindAsync([id], ct);
        if (id is not null && row is null)
            return null;
        if (row is null)
        {
            row = new WebhookRow { Id = Guid.NewGuid().ToString("N"), Name = "", Format = "", Url = "" };
            db.Webhooks.Add(row);
        }

        var formatChanged = !string.Equals(row.Format, request.Format.ToString(), StringComparison.Ordinal);
        // Address and secret in the connector vault: empty columns, except in rollback to a version without a vault.
        var url = request.Url?.Trim() ?? "";
        if (url.Length > 0)
            (row.Url, row.Host) = (secrets.Colonne(url), WebhookPayload.Host(url));
        if (!string.IsNullOrEmpty(request.Secret))
            row.Secret = secrets.Colonne(request.Secret);
        else if (request.ClearSecret)
            row.Secret = null;
        row.Name = request.Name.Trim();
        row.Format = request.Format.ToString();
        row.Enabled = request.Enabled;
        // Destination, secret or format changed: the last test no longer says anything.
        if (url.Length > 0 || !string.IsNullOrEmpty(request.Secret) || request.ClearSecret || formatChanged)
            (row.LastTestAt, row.LastTestSuccess, row.LastTestMessage) = (null, null, null);
        row.UpdatedAt = time.GetUtcNow();
        row.UpdatedBy = by;
        await db.SaveWithVaultAsync(() =>
        {
            // New secret or none first: the previous one never meets the new address.
            if (!string.IsNullOrEmpty(request.Secret))
                secrets.Ecrire(SecretsIntegrations.WebhookSecret, row.Id, request.Secret);
            else if (request.ClearSecret)
                secrets.Effacer(SecretsIntegrations.WebhookSecret, row.Id);
            if (url.Length > 0)
                secrets.Ecrire(SecretsIntegrations.WebhookUrl, row.Id, url);
        }, ct);
        return Read(row).Webhook;
    }

    public async Task<WebhookDto?> DeleteAsync(string id, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = await db.Webhooks.FindAsync([id], ct);
        if (row is null)
            return null;
        db.Webhooks.Remove(row);
        await db.SaveChangesAsync(ct);
        var removed = Read(row).Webhook;
        secrets.Effacer(SecretsIntegrations.WebhookUrl, row.Id);
        secrets.Effacer(SecretsIntegrations.WebhookSecret, row.Id);
        return removed;
    }

    public async Task RecordTestAsync(string id, bool success, string message, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var text = message.Length > 1000 ? message[..1000] : message;
        var now = time.GetUtcNow();
        await db.Webhooks.Where(w => w.Id == id)
            .ExecuteUpdateAsync(s => s.SetProperty(w => w.LastTestAt, now).SetProperty(w => w.LastTestSuccess, success).SetProperty(w => w.LastTestMessage, text), ct);
    }

    private WebhookTarget Read(WebhookRow row)
    {
        var unreadable = false;
        string? Decrypt(string colonne, string? value)
        {
            try
            {
                return secrets.Lire(colonne, row.Id, value) is { Length: > 0 } clair ? clair : null;
            }
            catch (Exception ex) when (ex is CryptographicException or ArgumentException or FormatException)
            {
                // Master key changed or damaged value: the webhook no longer goes out, the admin types the address or secret again.
                unreadable = true;
                logger.LogWarning("Webhook {Name} : adresse ou secret indéchiffrable, à ressaisir", row.Name);
                return null;
            }
        }

        var url = Decrypt(SecretsIntegrations.WebhookUrl, row.Url);
        var secret = Decrypt(SecretsIntegrations.WebhookSecret, row.Secret);
        return new WebhookTarget(new WebhookDto
        {
            Id = row.Id, Name = row.Name, Format = Enum.TryParse<WebhookFormat>(row.Format, out var format) ? format : WebhookFormat.Json, Host = row.Host,
            Enabled = row.Enabled, HasSecret = row.Secret is not null, SecretUnreadable = unreadable, UpdatedAt = row.UpdatedAt, UpdatedBy = row.UpdatedBy,
            LastTestAt = row.LastTestAt, LastTestSuccess = row.LastTestSuccess, LastTestMessage = row.LastTestMessage
        }, url, secret);
    }
}
