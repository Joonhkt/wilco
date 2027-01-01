using System.Diagnostics;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Validation;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>
///     Outgoing webhooks (Integrations): each one is one more sending system in "To" of Settings › Notifications. The address
///     and the secret are encrypted and never come out; "Send a test" goes with the form values (empty: the saved ones)
///     and is written to the notification log.
/// </summary>
public interface IWebhookService
{
    Task<IReadOnlyList<WebhookDto>> GetAllAsync(CancellationToken ct);

    /// <summary>Creates (<paramref name="id" /> null) or modifies a webhook, audited.</summary>
    Task<WebhookDto> SaveAsync(string? id, WebhookRequest request, AppUser user, CancellationToken ct);

    Task DeleteAsync(string id, AppUser user, CancellationToken ct);

    /// <summary>Sends a test (form values; empty: those of webhook <paramref name="id" />), audited; the last test is remembered.</summary>
    Task<IntegrationTestResult> TestAsync(string? id, WebhookRequest request, AppUser user, CancellationToken ct);
}

internal sealed class WebhookService(IWebhookStore store, NotificationDispatcher dispatcher, IAuditService audit, TimeProvider time) : IWebhookService
{
    /// <summary>Page opened by the link of a test.</summary>
    private const string TestPage = "/integrations";

    /// <summary>Only one save at a time: "name already taken" and writing do not cross (process lock, like the others in the application).</summary>
    private static readonly SemaphoreSlim _SaveLock = new(1, 1);

    public Task<IReadOnlyList<WebhookDto>> GetAllAsync(CancellationToken ct) => store.GetAllAsync(ct);

    public async Task<WebhookDto> SaveAsync(string? id, WebhookRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var stopwatch = Stopwatch.StartNew();
        WebhookDto result;
        await _SaveLock.WaitAsync(ct);
        try
        {
            var target = id is null ? null : await FindAsync(id, ct);
            var saved = target?.Webhook;
            if ((WebhookValidator.Validate(request, saved) ?? SecretDestination(request, target)) is { } error)
                throw ApiException.Validation(error);
            // A duplicate already in the database stays editable (enable, format): only a new name must be free.
            if (!string.Equals(saved?.Name, request.Name.Trim(), StringComparison.OrdinalIgnoreCase) && WebhookValidator.NameTaken(await store.GetAllAsync(ct), id, request.Name))
                throw ApiException.Conflict(Messages.Error_Webhook_NameTaken);
            result = await store.SaveAsync(id, request, user.Email, ct) ?? throw ApiException.NotFound(Messages.Error_Webhook_NotFound);
        }
        finally
        {
            _SaveLock.Release();
        }
        await audit.LogAsync(user, id is null ? AuditActions.Create : AuditActions.Update, AuditEntityTypes.Integration, EntityId(result.Id), new AuditContext
        {
            EntityName = result.Name, Duration = stopwatch.Elapsed, Details = Details(result, request)
        });
        return result;
    }

    public async Task DeleteAsync(string id, AppUser user, CancellationToken ct)
    {
        var deleted = await store.DeleteAsync(id, ct) ?? throw ApiException.NotFound(Messages.Error_Webhook_NotFound);
        await audit.LogAsync(user, AuditActions.Delete, AuditEntityTypes.Integration, EntityId(id),
            new AuditContext { EntityName = deleted.Name, Detail = $"{deleted.Format} · {deleted.Host}" });
    }

    public async Task<IntegrationTestResult> TestAsync(string? id, WebhookRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var stopwatch = Stopwatch.StartNew();
        var saved = id is null ? null : await FindAsync(id, ct);
        if ((WebhookValidator.Validate(request, saved?.Webhook) ?? SecretDestination(request, saved)) is { } error)
            throw ApiException.Validation(error);
        var url = string.IsNullOrWhiteSpace(request.Url) ? saved?.Url : request.Url.Trim();
        if (string.IsNullOrEmpty(url))
            throw ApiException.Validation(Messages.Error_Webhook_Unreadable);
        var secret = !string.IsNullOrEmpty(request.Secret) ? request.Secret : request.ClearSecret ? null : saved?.Secret;

        var name = request.Name.Trim();
        var target = new WebhookTarget(new WebhookDto { Id = id ?? "", Name = name, Format = request.Format, Host = WebhookPayload.Host(url) }, url, secret);
        var message = WebhookPayload.TestMessage(name, time.GetUtcNow(), null);
        var outcome = await dispatcher.WebhookAsync(target, message, new NotificationLink(AuditEntityTypes.Integration, EntityId(id), TestPage), user, retry: false);
        var success = outcome.Result.Status == NotificationStatus.Sent;
        var result = new IntegrationTestResult
        {
            Success = success,
            Message = success ? F(Messages.Webhook_TestOk, target.Webhook.Host) : outcome.Result.Error ?? "",
            TechnicalDetails = outcome.TechnicalDetails,
            // Delivery identifier (X-Wilco-Delivery): that of the notification log and of the received header.
            Reference = outcome.Result.Reference
        };

        // The last test only applies to the saved destination.
        if (id is not null && string.IsNullOrWhiteSpace(request.Url) && string.IsNullOrEmpty(request.Secret) && !request.ClearSecret
            && request.Format == saved!.Webhook.Format)
            await store.RecordTestAsync(id, success, result.Message, ct);
        await audit.LogAsync(user, AuditActions.IntegrationTest, AuditEntityTypes.Integration, EntityId(id),
            new AuditContext { EntityName = name, Success = success, Duration = stopwatch.Elapsed, Details = result.Message });
        return result;
    }

    private async Task<WebhookTarget> FindAsync(string id, CancellationToken ct) =>
        (await store.GetTargetsAsync(ct)).FirstOrDefault(t => t.Webhook.Id == id) ?? throw ApiException.NotFound(Messages.Error_Webhook_NotFound);

    private static string? SecretDestination(WebhookRequest request, WebhookTarget? saved) =>
        saved is null ? null : WebhookValidator.StoredSecretDestination(request, saved.Url, saved.Webhook.HasSecret);

    /// <summary>Traced entity: "webhook/&lt;id&gt;" ("webhook/nouveau" for the test of a webhook not yet saved).</summary>
    private static string EntityId(string? id) => $"webhook/{id ?? "nouveau"}";

    private static string Details(WebhookDto webhook, WebhookRequest request)
    {
        var parts = new List<string> { webhook.Format.ToString(), webhook.Host, webhook.Enabled ? Messages.Webhook_Audit_Enabled : Messages.Webhook_Audit_Disabled };
        if (!string.IsNullOrWhiteSpace(request.Url))
            parts.Add(Messages.Webhook_Audit_UrlReplaced);
        if (!string.IsNullOrEmpty(request.Secret))
            parts.Add(Messages.Webhook_Audit_SecretReplaced);
        else if (request.ClearSecret)
            parts.Add(Messages.Webhook_Audit_SecretRemoved);
        return string.Join(" · ", parts);
    }
}
