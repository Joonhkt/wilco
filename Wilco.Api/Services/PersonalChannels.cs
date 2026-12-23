using System.Net;
using System.Net.Sockets;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Integrations;
using Wilco.Api.Services.Connexion;

namespace Wilco.Api.Services;

/// <summary>My Teams and my webhook, tried in one click (My account › Notifications › Test).</summary>
public interface IPersonalChannels
{
    /// <summary>Sends a test message to my destination; the result goes into the notification log and my audit.</summary>
    Task<IntegrationTestResult> TestAsync(BellViewer viewer, NotificationRoute route, CancellationToken ct);
}

/// <summary>
///     Sends to ONE person through their Teams (direct message by Entra ID) or their webhook: the same text as the email, in their language;
///     nothing goes out without a destination set. The webhook address is never written to the log (the "personal" name and the host only).
/// </summary>
internal sealed class PersonalChannels(
    IPersonalTargets targets,
    NotificationDispatcher dispatcher,
    IAuditService audit,
    ILanguageService languages,
    TimeProvider time,
    ILogger<PersonalChannels> logger,
    ISettingsService settings,
    IHostAddressResolver dns,
    IPersonalTeams? teams = null,
    IUserLanguageStore? userLanguages = null) : IPersonalChannels
{
    /// <summary>Sends <paramref name="compose" /> to this person by this means; null: no destination set, nothing went out. <b>Never throws</b>.</summary>
    public async Task<NotificationResultDto?> SendAsync(NotificationRoute route, string ownerId, string who, string kind, Func<NotificationText> compose,
        NotificationLink? link, AppUser author, bool retry = true)
    {
        try
        {
            return await SendOrThrowAsync(route, ownerId, who, kind, compose, link, author, retry);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Notification personnelle ({Route}) non envoyée", route);
            return null;
        }
    }

    /// <summary>Like <see cref="SendAsync" />, but a failure (unreadable destination, send error) is passed up instead of passing for "nothing set".</summary>
    private async Task<NotificationResultDto?> SendOrThrowAsync(NotificationRoute route, string ownerId, string who, string kind, Func<NotificationText> compose,
        NotificationLink? link, AppUser author, bool retry)
    {
        NotificationText text;
        using (new LanguageScope(await LanguageAsync(ownerId)))
        {
            text = compose();
            text = text with { Subject = NotificationFormat.SingleLine(text.Subject) };
        }

        return route switch
        {
            NotificationRoute.Webhook when await targets.WebhookAsync(ownerId, CancellationToken.None) is { } target =>
                await RefusalAsync(target.Url) is not { } refusal
                    ? (await dispatcher.WebhookAsync(target, new WebhookMessage(kind, text.Subject, text.Body, "", null, time.GetUtcNow(), null), link, author,
                        retry, personal: true)).Result
                    : await dispatcher.RecordAsync(NotificationChannel.Webhook, NotificationDispatcher.WebhookRecipient(target.Webhook), text.Subject, text.Body,
                        NotificationStatus.Failed, refusal, link, author),
            NotificationRoute.Teams when teams is not null && await targets.TeamsAsync(ownerId, CancellationToken.None) is { } user =>
                (await dispatcher.TeamsDirectAsync($"{who} · Teams", text.Subject, text.Body, link, author,
                    (absolute, ct) => teams.SendAsync(user.ObjectId, text.Subject, NotificationService.WithoutTitle(text.Subject, text.Body), absolute, ct))).Result,
            _ => null
        };
    }

    public async Task<IntegrationTestResult> TestAsync(BellViewer viewer, NotificationRoute route, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        if (route is not (NotificationRoute.Teams or NotificationRoute.Webhook))
            throw ApiException.Validation(Messages.Notif_Choices_RouteRefused);
        NotificationResultDto? sent;
        try
        {
            sent = await SendOrThrowAsync(route, viewer.OwnerId, viewer.User.Email, "test",
                () => new NotificationText(Messages.Notif_Dest_TestSubject, Messages.Notif_Dest_TestBody), new NotificationLink(null, null, "/account"), viewer.User,
                retry: false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // Failure during the test: a failed test, never "no destination".
            logger.LogWarning(ex, "Essai de ma destination ({Route}) en échec", route);
            sent = new NotificationResultDto { Status = NotificationStatus.Failed, Error = Messages.Notif_Dest_TestFailed };
        }

        var result = sent ?? throw ApiException.Validation(Messages.Notif_Dest_NotSet);
        var success = result.Status == NotificationStatus.Sent;
        var message = success ? route == NotificationRoute.Teams ? Messages.Notif_Dest_TestOkTeams : Messages.Notif_Dest_TestOkWebhook : result.Error ?? "";
        await targets.RecordTestAsync(viewer.OwnerId, route, success, message, ct);
        await audit.LogAsync(viewer.User, AuditActions.IntegrationTest, AuditEntityTypes.User, viewer.OwnerId,
            new AuditContext { EntityName = viewer.User.Email, Success = success, Detail = AuditDetail.Of(nameof(Messages.Notif_Dest_TestAudit), route, message) });
        return new IntegrationTestResult { Success = success, Message = message, Reference = result.Reference };
    }

    /// <summary>
    ///     Guard of a personal webhook at send time: the input rule, then the resolved addresses (none internal unless the host is allowed), against
    ///     a public name that points to the internal network. Returns the reason for refusal (name not found or internal address), null if allowed.
    /// </summary>
    private async Task<string?> RefusalAsync(string? url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
            return Messages.Validation_Webhook_PersonalInternal;
        var allowList = settings.GetText(NotificationsSettings.PersonalWebhookInternalHosts);
        var host = uri.Host.Trim('[', ']');
        if (!OutboundAddressRules.IsAllowedPersonalWebhook(uri, allowList))
            return Messages.Validation_Webhook_PersonalInternal;
        if (OutboundAddressRules.IsAllowedInternal(host, allowList))
            return null;
        IPAddress[] addresses;
        // Name slow to resolve (silent DNS): refused at the set timeout, before any connection; WaitAsync also bounds a resolver that ignores cancellation.
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(Math.Max(1, settings.GetInteger(NotificationsSettings.PersonalWebhookDnsSeconds))));
        try
        {
            addresses = IPAddress.TryParse(host, out var literal) ? [literal] : [.. (await dns.ResolveAsync(host, limit.Token).WaitAsync(limit.Token)).Select(IPAddress.Parse)];
        }
        catch (Exception ex) when (ex is SocketException or OperationCanceledException)
        {
            logger.LogWarning(ex, "Mon webhook : hôte {Host} non résolu", host);
            return Messages.Validation_Webhook_PersonalUnresolved;
        }

        if (OutboundAddressRules.IsAllowedPersonalAddresses(host, addresses, allowList))
            return null;
        logger.LogWarning("Mon webhook : hôte {Host} refusé (adresse interne)", host);
        return addresses.Length == 0 ? Messages.Validation_Webhook_PersonalUnresolved : Messages.Validation_Webhook_PersonalInternal;
    }

    /// <summary>Language chosen by the person (My account), otherwise that of the application, otherwise French.</summary>
    private async Task<string> LanguageAsync(string ownerId)
    {
        try
        {
            return (userLanguages is null ? null : Languages.Normalize(await userLanguages.GetAsync(ownerId, CancellationToken.None))) ?? languages.DefaultLanguage;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Langue par défaut illisible : envoi en français");
            return Languages.French;
        }
    }
}
