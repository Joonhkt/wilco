using System.Security.Cryptography;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Entities.Validation;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Services.Connexion;

namespace Wilco.Api.Services;

/// <summary>
///     My destinations ("all notifications must be possible for everyone through every available channel"): my Teams (direct
///     message through Entra ID) and my webhook. The webhook address is stored in the vault (encrypted) and never comes out, neither in a
///     response
///     nor in the audit (the host only); each change is audited (account, no. 91-54).
/// </summary>
public interface INotificationDestinations
{
    Task<NotificationDestinationsDto> GetAsync(BellViewer viewer, CancellationToken ct);

    /// <summary>Saves my webhook (address and format); the address replaces the previous one, never read back.</summary>
    Task<NotificationDestinationsDto> SaveWebhookAsync(BellViewer viewer, PersonalWebhookRequest request, CancellationToken ct);

    /// <summary>"Link my Teams": finds me in Entra ID by my account address.</summary>
    Task<NotificationDestinationsDto> LinkTeamsAsync(BellViewer viewer, CancellationToken ct);

    /// <summary>Removes my Teams or webhook destination (and the address from the vault).</summary>
    Task<NotificationDestinationsDto> RemoveAsync(BellViewer viewer, NotificationRoute route, CancellationToken ct);
}

/// <summary>Destinations read to send (decrypted address: never leaves the API).</summary>
internal interface IPersonalTargets
{
    Task<WebhookTarget?> WebhookAsync(string ownerId, CancellationToken ct);
    Task<PersonalTeamsUser?> TeamsAsync(string ownerId, CancellationToken ct);

    /// <summary>People who have set this destination (Teams or webhook).</summary>
    Task<IReadOnlySet<string>> OwnersAsync(NotificationRoute route, CancellationToken ct);

    /// <summary>Remembers the outcome of the last test.</summary>
    Task RecordTestAsync(string ownerId, NotificationRoute route, bool success, string message, CancellationToken ct);
}

internal sealed class NotificationDestinations(
    IDbContextFactory<WilcoDbContext> contexts,
    SecretsIntegrations secrets,
    IAuditService audit,
    TimeProvider time,
    ILogger<NotificationDestinations> logger,
    ISettingsService settings,
    IPersonalTeams? teams = null) : INotificationDestinations, IPersonalTargets
{
    private static readonly WebhookFormat[] _Formats = [WebhookFormat.Json, WebhookFormat.Slack, WebhookFormat.Mattermost];

    public async Task<NotificationDestinationsDto> GetAsync(BellViewer viewer, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        await using var db = await contexts.CreateDbContextAsync(ct);
        var rows = await db.NotificationDestinations.AsNoTracking().Where(d => d.OwnerId == viewer.OwnerId).ToListAsync(ct);
        var mail = viewer.Email is { Length: > 0 } email && IntegrationValidator.Email(email) is null;
        var usable = teams is not null && await teams.ReadyAsync(ct);
        return new NotificationDestinationsDto
        {
            Mail = viewer.Email,
            MailUsable = mail,
            Teams = Read(rows.FirstOrDefault(r => r.Route == NotificationRoute.Teams), NotificationRoute.Teams) with { Usable = usable },
            Webhook = Read(rows.FirstOrDefault(r => r.Route == NotificationRoute.Webhook), NotificationRoute.Webhook)
        };
    }

    public async Task<NotificationDestinationsDto> SaveWebhookAsync(BellViewer viewer, PersonalWebhookRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        ArgumentNullException.ThrowIfNull(request);
        var url = request.Url?.Trim() ?? "";
        if (!_Formats.Contains(request.Format))
            throw ApiException.Validation(Messages.Validation_Webhook_Format);
        // A refused address (ftp:, unreadable) has the same text as http://: "https:// only", never "or http:// internally".
        if (WebhookValidator.Validate(new WebhookRequest { Name = "personal", Format = request.Format, Url = url }, null) is { } error)
            throw ApiException.Validation(error == Messages.Validation_Webhook_Url ? Messages.Validation_Webhook_PersonalHttps : error);
        var uri = new Uri(url);
        if (uri.Scheme != Uri.UriSchemeHttps)
            throw ApiException.Validation(Messages.Validation_Webhook_PersonalHttps);
        if (!OutboundAddressRules.IsAllowedPersonalWebhook(uri, settings.GetText(NotificationsSettings.PersonalWebhookInternalHosts)))
            throw ApiException.Validation(Messages.Validation_Webhook_PersonalInternal);
        var host = WebhookPayload.Host(url);
        await using (var db = await contexts.CreateDbContextAsync(ct))
        {
            var row = await RowAsync(db, viewer.OwnerId, NotificationRoute.Webhook, ct);
            row.Url = secrets.Colonne(url);
            (row.Format, row.Host, row.Label, row.UpdatedAt) = (request.Format.ToString(), host, host, time.GetUtcNow());
            (row.LastTestAt, row.LastTestSuccess, row.LastTestMessage) = (null, null, null);
            await db.SaveWithVaultAsync(() => secrets.Ecrire(SecretsIntegrations.PersonalWebhookUrl, row.Id, url), ct);
        }

        await AuditAsync(viewer, "Webhook", $"{request.Format} · {host}");
        return await GetAsync(viewer, ct);
    }

    public async Task<NotificationDestinationsDto> LinkTeamsAsync(BellViewer viewer, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        if (viewer.Email is not { Length: > 0 } email || IntegrationValidator.Email(email) is not null)
            throw ApiException.Validation(Messages.Notif_Teams_NoMail);
        if (teams is null || !await teams.ReadyAsync(ct))
            throw ApiException.Validation(Messages.Notif_Teams_NoEntra);
        PersonalTeamsUser? found;
        try
        {
            found = await teams.FindAsync(email, ct);
        }
        catch (Exception ex) when (ex is GraphPermissionException or Integrations.IntegrationException or HttpRequestException or OidcUnavailableException)
        {
            logger.LogWarning(ex, "Mon Teams : personne non lue dans Entra ID");
            throw ApiException.Validation(Messages.Notif_Teams_ReadPermission);
        }

        if (found is null)
            throw ApiException.Validation(Messages.Notif_Teams_NotFound);
        await using (var db = await contexts.CreateDbContextAsync(ct))
        {
            var row = await RowAsync(db, viewer.OwnerId, NotificationRoute.Teams, ct);
            (row.TeamsUserId, row.Label, row.UpdatedAt) = (found.ObjectId, found.DisplayName, time.GetUtcNow());
            (row.LastTestAt, row.LastTestSuccess, row.LastTestMessage) = (null, null, null);
            await db.SaveChangesAsync(ct);
        }

        await AuditAsync(viewer, "Teams", found.DisplayName);
        return await GetAsync(viewer, ct);
    }

    public async Task<NotificationDestinationsDto> RemoveAsync(BellViewer viewer, NotificationRoute route, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        if (route is not (NotificationRoute.Teams or NotificationRoute.Webhook))
            throw ApiException.Validation(Messages.Notif_Choices_RouteRefused);
        await using (var db = await contexts.CreateDbContextAsync(ct))
        {
            var row = await db.NotificationDestinations.FirstOrDefaultAsync(d => d.OwnerId == viewer.OwnerId && d.Route == route, ct);
            if (row is not null)
            {
                db.NotificationDestinations.Remove(row);
                await db.SaveChangesAsync(ct);
                if (route == NotificationRoute.Webhook)
                    secrets.Effacer(SecretsIntegrations.PersonalWebhookUrl, row.Id);
            }
        }

        await AuditAsync(viewer, route.ToString(), "—");
        return await GetAsync(viewer, ct);
    }

    /// <summary>
    ///     Account deleted: its destinations (webhook address erased from the vault, never written to the log), its choices and its
    ///     bell readings.
    /// </summary>
    internal static async Task ForgetAsync(WilcoDbContext db, SecretsIntegrations? secrets, string ownerId, CancellationToken ct)
    {
        var rows = await db.NotificationDestinations.Where(d => d.OwnerId == ownerId).ToListAsync(ct);
        db.NotificationDestinations.RemoveRange(rows);
        await db.SaveChangesAsync(ct);
        foreach (var row in rows.Where(r => r.Route == NotificationRoute.Webhook))
            secrets?.Effacer(SecretsIntegrations.PersonalWebhookUrl, row.Id);
        await db.NotificationChoices.Where(c => !c.IsProfile && c.OwnerId == ownerId).ExecuteDeleteAsync(ct);
        await db.BellPreferences.Where(p => p.OwnerId == ownerId).ExecuteDeleteAsync(ct);
        await db.BellReads.Where(r => r.OwnerId == ownerId).ExecuteDeleteAsync(ct);
    }

    public async Task<WebhookTarget?> WebhookAsync(string ownerId, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        if (await db.NotificationDestinations.AsNoTracking().FirstOrDefaultAsync(d => d.OwnerId == ownerId && d.Route == NotificationRoute.Webhook, ct) is not { } row)
            return null;
        string? url;
        try
        {
            url = secrets.Lire(SecretsIntegrations.PersonalWebhookUrl, row.Id, row.Url);
        }
        catch (Exception ex) when (ex is CryptographicException or ArgumentException or FormatException)
        {
            // Master key changed: the person enters their address again.
            logger.LogWarning("Mon webhook : adresse indéchiffrable, à ressaisir");
            return null;
        }

        return string.IsNullOrEmpty(url)
            ? null
            : new WebhookTarget(new WebhookDto
            {
                Id = row.Id, Name = "personal", Format = Enum.TryParse<WebhookFormat>(row.Format, out var format) ? format : WebhookFormat.Json, Host = row.Host
            }, url, null);
    }

    public async Task<PersonalTeamsUser?> TeamsAsync(string ownerId, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = await db.NotificationDestinations.AsNoTracking().FirstOrDefaultAsync(d => d.OwnerId == ownerId && d.Route == NotificationRoute.Teams, ct);
        return row?.TeamsUserId is { Length: > 0 } id ? new PersonalTeamsUser(id, row.Label ?? "") : null;
    }

    public async Task<IReadOnlySet<string>> OwnersAsync(NotificationRoute route, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        return (await db.NotificationDestinations.AsNoTracking().Where(d => d.Route == route).Select(d => d.OwnerId).ToListAsync(ct)).ToHashSet(StringComparer.Ordinal);
    }

    public async Task RecordTestAsync(string ownerId, NotificationRoute route, bool success, string message, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var text = message.Length > 1000 ? message[..1000] : message;
        var now = time.GetUtcNow();
        await db.NotificationDestinations.Where(d => d.OwnerId == ownerId && d.Route == route)
            .ExecuteUpdateAsync(s => s.SetProperty(d => d.LastTestAt, now).SetProperty(d => d.LastTestSuccess, success).SetProperty(d => d.LastTestMessage, text), ct);
    }

    private static NotificationDestinationDto Read(NotificationDestinationRow? row, NotificationRoute route) => row is null
        ? new NotificationDestinationDto { Route = route }
        : new NotificationDestinationDto
        {
            Route = route, Configured = true, Label = row.Label,
            Format = route == NotificationRoute.Webhook && Enum.TryParse<WebhookFormat>(row.Format, out var format) ? format : null,
            LastTestAt = row.LastTestAt, LastTestSuccess = row.LastTestSuccess, LastTestMessage = row.LastTestMessage
        };

    private static async Task<NotificationDestinationRow> RowAsync(WilcoDbContext db, string ownerId, NotificationRoute route, CancellationToken ct)
    {
        var row = await db.NotificationDestinations.FirstOrDefaultAsync(d => d.OwnerId == ownerId && d.Route == route, ct);
        if (row is not null)
            return row;
        row = new NotificationDestinationRow { Id = Guid.NewGuid().ToString("N"), OwnerId = ownerId, Route = route };
        db.NotificationDestinations.Add(row);
        return row;
    }

    private Task AuditAsync(BellViewer viewer, string what, string detail) =>
        audit.LogAsync(viewer.User, AuditActions.AccountUpdate, AuditEntityTypes.User, viewer.OwnerId, new AuditContext
        {
            EntityName = viewer.User.Email, Detail = Entities.Localization.AuditDetail.Of(nameof(Messages.Notif_Dest_Audit), what, detail)
        });
}
