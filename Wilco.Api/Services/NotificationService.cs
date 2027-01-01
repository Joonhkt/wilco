using System.Globalization;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Entities.Validation;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Integrations;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>Subject and text of a message, written in the rendering language; own link label ("See the request"), if it has one.</summary>
public sealed record NotificationText(string Subject, string Body, string? LinkLabel = null)
{
    /// <summary>Reply buttons of the Teams card, labels written in the message language; none for the other channels.</summary>
    public IReadOnlyList<TeamsAction> Choices { get; init; } = [];
}

/// <summary>Already formatted mail (mail of a backup run, report): subject, HTML of a template, its plain text and its images.</summary>
public sealed record ReportMailContent(string Subject, string Html, string Text, IReadOnlyList<MailImage>? Images = null);

/// <summary>
///     Entry point of notifications for the other features (lab: request to administrators, expiration reminders…). Each channel is
///     tried with the saved settings and recorded in the notification log: sent, failed (error kept, warning
///     log) or disabled (channel not configured). <b>Never throws</b> for a channel that is down.
/// </summary>
/// <remarks>
///     No cancellation token, like the audit: an accepted notification goes all the way, even if the request that triggered it is
///     abandoned. Each channel is bounded by its timeout ("notifications.delai" setting, 12 s by default).
///     <para>
///         Language: the message is written by <c>compose</c>, called in the language of each recipient. A mail
///         goes out in the language chosen by the person in My account, otherwise in the default language of Settings; a send to several
///         addresses is split by language. Shared channels (Teams, Odoo ticket, webhooks) are written in the default language.
///     </para>
/// </remarks>
public interface INotificationService
{
    /// <summary>
    ///     Request to administrators: Odoo ticket if <paramref name="createTicket" /> (and Odoo configured), then, in parallel, mail to the mail
    ///     server
    ///     recipients and Teams message (which quote the created ticket). The requester is named in each message, as reply address of the mail and
    ///     in the e-mail field of the ticket.
    /// </summary>
    /// <param name="compose">Subject (one line) and plain text (paragraphs separated by an empty line), written in the current language.</param>
    /// <param name="requester">Person behind the request, if it is not an automatic process.</param>
    /// <param name="createTicket">Also create a ticket in the Odoo helpdesk.</param>
    /// <param name="link">Concerned object and its path in the application ("/lab/environments/…").</param>
    /// <param name="author">Author recorded in the log (person or technical account of a scheduled process).</param>
    /// <param name="only">Systems to use (rule of Settings › Notifications); null: all.</param>
    Task<NotificationReport> NotifyItAsync(Func<NotificationText> compose, NotificationPerson? requester, bool createTicket, NotificationLink? link,
        AppUser author, IReadOnlyCollection<IntegrationType>? only = null);

    /// <summary>
    ///     Mail to a person (reminder, information), in their language. Address missing or invalid: failed in the log, without exception.
    ///     <paramref name="hidden" />: secret of the message (verification code), masked in the notification log.
    /// </summary>
    Task<NotificationResultDto> SendToUserAsync(string? email, Func<NotificationText> compose, NotificationLink? link, AppUser author,
        string? hidden = null, string? personId = null);

    /// <summary>Message in the set Teams channel (reminder to the infra lead, announcement), in the default language.</summary>
    Task<NotificationResultDto> NotifyTeamsAsync(Func<NotificationText> compose, NotificationLink? link, AppUser author);

    /// <summary>
    ///     Already formatted mail (mail of a backup run): HTML of a template and its plain text. <paramref name="to" /> empty: the
    ///     mail server recipients; an invalid address: failed in the log, without sending. Several languages: one mail per language,
    ///     and the worst result (the first failed one, otherwise the first sent).
    /// </summary>
    Task<NotificationResultDto> SendReportAsync(IReadOnlyList<string> to, Func<ReportMailContent> compose, NotificationLink? link, AppUser author);

    /// <summary>
    ///     Event of Settings › Notifications to the chosen systems: mail to the mail server recipients, Teams message, Odoo ticket.
    /// </summary>
    Task<NotificationReport> SendEventAsync(IReadOnlyList<IntegrationType> targets, Func<NotificationText> compose, NotificationLink? link, AppUser author);

    /// <summary>
    ///     Event to the chosen outgoing webhooks, each according to its format, signed if it has a secret; a disabled or
    ///     unreadable webhook is noted "canal inactif" in the log, an unknown identifier (removed webhook) is ignored. Written in the default
    ///     language.
    /// </summary>
    Task<NotificationReport> SendWebhooksAsync(IReadOnlyCollection<string> webhooks, Func<WebhookMessage> compose, NotificationLink? link, AppUser author);
}

/// <summary>Sends of an already written text, the same for all recipients (tests, texts without a language).</summary>
public static class NotificationServiceExtensions
{
    public static Task<NotificationReport> NotifyItAsync(this INotificationService service, string subject, string body, NotificationPerson? requester,
        bool createTicket, NotificationLink? link, AppUser author, IReadOnlyCollection<IntegrationType>? only = null) =>
        service.NotifyItAsync(() => new NotificationText(subject, body), requester, createTicket, link, author, only);

    public static Task<NotificationResultDto> SendToUserAsync(this INotificationService service, string? email, string subject, string body,
        NotificationLink? link, AppUser author) =>
        service.SendToUserAsync(email, () => new NotificationText(subject, body), link, author);

    public static Task<NotificationResultDto> NotifyTeamsAsync(this INotificationService service, string title, string text, NotificationLink? link,
        AppUser author) =>
        service.NotifyTeamsAsync(() => new NotificationText(title, text), link, author);

    public static Task<NotificationResultDto> SendReportAsync(this INotificationService service, IReadOnlyList<string> to, string subject, string html,
        string text, NotificationLink? link, AppUser author, IReadOnlyList<MailImage>? images = null) =>
        service.SendReportAsync(to, () => new ReportMailContent(subject, html, text, images), link, author);

    public static Task<NotificationReport> SendEventAsync(this INotificationService service, IReadOnlyList<IntegrationType> targets, string subject,
        string body, NotificationLink? link, AppUser author) =>
        service.SendEventAsync(targets, () => new NotificationText(subject, body), link, author);

    public static Task<NotificationReport> SendWebhooksAsync(this INotificationService service, IReadOnlyCollection<string> webhooks, WebhookMessage message,
        NotificationLink? link, AppUser author) =>
        service.SendWebhooksAsync(webhooks, () => message, link, author);
}

internal sealed class NotificationService(
    IIntegrationStore store,
    IWebhookStore webhookStore,
    NotificationDispatcher dispatcher,
    ILanguageService languages,
    ILogger<NotificationService> logger,
    BellPosts? posts = null)
    : INotificationService
{
    public async Task<NotificationReport> NotifyItAsync(Func<NotificationText> compose, NotificationPerson? requester, bool createTicket,
        NotificationLink? link, AppUser author, IReadOnlyCollection<IntegrationType>? only = null)
    {
        bool Uses(IntegrationType type) => only is null || only.Contains(type);
        var settings = await LoadAsync();
        var requesterEmail = requester?.Email is { } email && IntegrationValidator.Email(email) is null ? email : null;
        var shared = SharedLanguage();

        var results = new List<NotificationResultDto>();
        OdooTicket? ticket = null;
        if (createTicket && Uses(IntegrationType.Odoo))
            results.Add(await InAsync(shared, async () =>
            {
                var text = Compose(compose);
                var odoo = settings[IntegrationType.Odoo];
                if (!odoo.IsReady)
                    return await dispatcher.RecordAsync(NotificationChannel.Odoo, Shown(odoo.Url), text.Subject, text.Body, NotificationStatus.Disabled,
                        Messages.Integration_Disabled_Odoo, Linked(link, text), author);
                var outcome = await dispatcher.TicketAsync(odoo, text.Subject, text.Body, Facts(requester, null), requesterEmail, Linked(link, text), author);
                ticket = outcome.Ticket;
                return outcome.Result;
            }));

        var sends = new List<Task<IReadOnlyList<NotificationResultDto>>>();
        if (Uses(IntegrationType.Smtp))
            sends.Add(MailToItAsync(settings[IntegrationType.Smtp], compose, requester, ticket, requesterEmail, link, author));
        if (Uses(IntegrationType.Teams))
            sends.Add(One(InAsync(shared, () =>
            {
                var text = Compose(compose);
                return TeamsAsync(settings[IntegrationType.Teams], text.Subject, text.Body, Facts(requester, ticket), Actions(ticket), Linked(link, text), author);
            })));
        results.AddRange((await Task.WhenAll(sends)).SelectMany(r => r));
        await KeepAsync(null, link, compose);
        return new NotificationReport { Results = results };
    }

    public async Task<NotificationResultDto> SendToUserAsync(string? email, Func<NotificationText> compose, NotificationLink? link, AppUser author,
        string? hidden = null, string? personId = null)
    {
        var address = email?.Trim() ?? "";
        var smtp = (await LoadAsync())[IntegrationType.Smtp];
        var invalid = IntegrationValidator.Email(address);
        var language = invalid is null ? (await GroupAsync([address]))[0].Language : SharedLanguage();
        // A mail that carries a secret (verification code, arming code, personal link) never goes into the bell through here.
        // A person known by their identifier has their bell even without a verified mail address.
        if (hidden is null && (personId is not null || invalid is null))
            await KeepAsync(address, link, compose, personId);
        return await InAsync(language, async () =>
        {
            var text = Compose(compose);
            var linked = Linked(link, text);
            var journal = NotificationDispatcher.Mask(text.Body, hidden);
            // Mail not attempted: its journal masks the link like that of a mail sent.
            var kept = NotificationDispatcher.Mask(linked, hidden);
            if (invalid is not null)
                return await dispatcher.RecordAsync(NotificationChannel.Email, Shown(address), text.Subject, journal, NotificationStatus.Failed, invalid,
                    kept, author);
            return smtp.IsReady
                ? (await dispatcher.MailAsync(smtp, [address], text.Subject, text.Body, [], null, linked, author, hidden)).Result
                : await dispatcher.RecordAsync(NotificationChannel.Email, address, text.Subject, journal, NotificationStatus.Disabled,
                    Messages.Integration_Disabled_Smtp, kept, author);
        });
    }

    public async Task<NotificationResultDto> NotifyTeamsAsync(Func<NotificationText> compose, NotificationLink? link, AppUser author)
    {
        var teams = (await LoadAsync())[IntegrationType.Teams];
        await KeepAsync(null, link, compose);
        return await InAsync(SharedLanguage(), () =>
        {
            var text = Compose(compose);
            return TeamsAsync(teams, text.Subject, text.Body, [], [], Linked(link, text), author);
        });
    }

    public async Task<NotificationResultDto> SendReportAsync(IReadOnlyList<string> to, Func<ReportMailContent> compose, NotificationLink? link,
        AppUser author)
    {
        var smtp = (await LoadAsync())[IntegrationType.Smtp];
        var recipients = to.Count > 0 ? to : smtp.Options.ItRecipients;
        var shown = Shown(string.Join(", ", recipients));
        var refusal = recipients.Select(IntegrationValidator.Email).FirstOrDefault(e => e is not null) is { } invalid
            ? (NotificationStatus.Failed, invalid)
            : !smtp.IsReady
                ? (NotificationStatus.Disabled, Messages.Integration_Disabled_Smtp)
                : recipients.Count == 0
                    ? (NotificationStatus.Disabled, Messages.Integration_Disabled_NoItRecipients)
                    : ((NotificationStatus, string)?)null;

        NotificationText AsText()
        {
            var mail = ComposeReport(compose);
            return new NotificationText(mail.Subject, mail.Text);
        }

        if (to.Count == 0)
            await KeepAsync(null, link, AsText);
        foreach (var address in to)
            await KeepAsync(address, link, AsText);
        if (refusal is { } refused)
            return await InAsync(SharedLanguage(), async () =>
            {
                var mail = ComposeReport(compose);
                return await dispatcher.RecordAsync(NotificationChannel.Email, shown, mail.Subject, mail.Text, refused.Item1, refused.Item2, link, author);
            });

        var results = await Task.WhenAll((await GroupAsync(recipients)).Select(group => InAsync(group.Language, async () =>
        {
            var mail = ComposeReport(compose);
            return (await dispatcher.MailHtmlAsync(smtp, group.Recipients, mail.Subject, mail.Html, mail.Text, link, author, mail.Images ?? [])).Result;
        })));
        return results.FirstOrDefault(r => r.Status != NotificationStatus.Sent) ?? results[0];
    }

    public async Task<NotificationReport> SendEventAsync(IReadOnlyList<IntegrationType> targets, Func<NotificationText> compose, NotificationLink? link,
        AppUser author)
    {
        var settings = await LoadAsync();
        var shared = SharedLanguage();
        var sends = targets.Distinct().Select(target => target switch
        {
            IntegrationType.Smtp => MailToItAsync(settings[IntegrationType.Smtp], compose, null, null, null, link, author),
            IntegrationType.Teams => One(InAsync(shared, () =>
            {
                var text = Compose(compose);
                return TeamsAsync(settings[IntegrationType.Teams], text.Subject, WithoutTitle(text.Subject, text.Body), [], text.Choices, Linked(link, text), author);
            })),
            _ => One(InAsync(shared, () =>
            {
                var text = Compose(compose);
                return TicketAsync(settings[IntegrationType.Odoo], text.Subject, text.Body, Linked(link, text), author);
            }))
        });
        return new NotificationReport { Results = [.. (await Task.WhenAll(sends)).SelectMany(r => r)] };
    }

    /// <summary>
    ///     Every notification also in the bell: direct send kept for the person (<paramref name="person" />, their address) or for
    ///     the people whose rights open its family on "all"; once per day, object and subject. Never throws.
    /// </summary>
    private async Task KeepAsync(string? person, NotificationLink? link, Func<NotificationText> compose, string? personId = null)
    {
        if (posts is null || BellPosts.Quiet || NotificationRouting.ShownElsewhere(link?.EntityType))
            return;
        try
        {
            string subject;
            using (new LanguageScope(Languages.French))
                subject = Compose(compose).Subject;
            var family = NotificationRouting.FamilyOfLink(link?.EntityType, person is not null || personId is not null);
            var identity = $"{link?.EntityId}|{link?.Url}|{subject}|{posts.Today}";
            await posts.PostAsync(new BellPostDraft(family, link?.EntityType ?? "mail", identity,
                personId is not null ? BellPostScope.User : person is null ? BellPostScope.Capability : BellPostScope.Person,
                personId ?? (person is null ? NotificationRouting.CapabilityOf(family) : person.Trim().ToLowerInvariant()),
                () => (Compose(compose).Subject, null), link?.Url, BellTone.Info, compose, MailedDirectly: personId is not null));
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Cloche : envoi direct non gardé");
        }
    }

    /// <summary>
    ///     Teams card: the title is already at the top of the card, the text does not repeat it when the subject ends with its first line and
    ///     something else remains below.
    /// </summary>
    internal static string WithoutTitle(string subject, string body)
    {
        var cut = body.IndexOf("\n\n", StringComparison.Ordinal);
        return cut > 0 && cut + 2 < body.Length && subject.EndsWith(body[..cut], StringComparison.Ordinal) ? body[(cut + 2)..].TrimStart() : body;
    }

    public async Task<NotificationReport> SendWebhooksAsync(IReadOnlyCollection<string> webhooks, Func<WebhookMessage> compose, NotificationLink? link,
        AppUser author)
    {
        if (webhooks.Count == 0)
            return new NotificationReport();
        IReadOnlyList<WebhookTarget> targets;
        try
        {
            targets = await webhookStore.GetTargetsAsync(CancellationToken.None);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Webhooks illisibles : notification non envoyée");
            return new NotificationReport();
        }

        return await InAsync(SharedLanguage(), async () =>
        {
            var message = compose();
            var outgoing = message with { Title = NotificationFormat.SingleLine(message.Title) };

            async Task<NotificationResultDto> SendAsync(WebhookTarget target) => target.Ready
                ? (await dispatcher.WebhookAsync(target, outgoing, link, author)).Result
                : await dispatcher.RecordAsync(NotificationChannel.Webhook, NotificationDispatcher.WebhookRecipient(target.Webhook), outgoing.Title,
                    outgoing.Text, NotificationStatus.Disabled, F(Messages.Webhook_Disabled, target.Webhook.Name), link,
                    author);

            return new NotificationReport { Results = await Task.WhenAll(targets.Where(t => webhooks.Contains(t.Webhook.Id)).Select(SendAsync)) };
        });
    }

    private async Task<NotificationResultDto> TicketAsync(IntegrationSettings odoo, string subject, string body, NotificationLink? link, AppUser author) =>
        odoo.IsReady
            ? (await dispatcher.TicketAsync(odoo, subject, body, [], null, link, author)).Result
            : await dispatcher.RecordAsync(NotificationChannel.Odoo, Shown(odoo.Url), subject, body, NotificationStatus.Disabled,
                Messages.Integration_Disabled_Odoo, link, author);

    /// <summary>Mail to the mail server recipients: one per language; mail server off or without recipient: a "disabled" line in the log.</summary>
    private async Task<IReadOnlyList<NotificationResultDto>> MailToItAsync(IntegrationSettings smtp, Func<NotificationText> compose,
        NotificationPerson? requester, OdooTicket? ticket, string? replyTo, NotificationLink? link, AppUser author)
    {
        var recipients = smtp.Options.ItRecipients;
        if (!smtp.IsReady || recipients.Count == 0)
            return
            [
                await InAsync(SharedLanguage(), async () =>
                {
                    var text = Compose(compose);
                    return await dispatcher.RecordAsync(NotificationChannel.Email, Shown(string.Join(", ", recipients)), text.Subject, text.Body,
                        NotificationStatus.Disabled, smtp.IsReady ? Messages.Integration_Disabled_NoItRecipients : Messages.Integration_Disabled_Smtp,
                        Linked(link, text), author);
                })
            ];

        return await Task.WhenAll((await GroupAsync(recipients)).Select(group => InAsync(group.Language, async () =>
        {
            var text = Compose(compose);
            return (await dispatcher.MailAsync(smtp, group.Recipients, text.Subject, text.Body, Facts(requester, ticket), replyTo, Linked(link, text), author))
                .Result;
        })));
    }

    private async Task<NotificationResultDto> TeamsAsync(IntegrationSettings teams, string title, string text, IReadOnlyList<NotificationFact> facts,
        IReadOnlyList<TeamsAction> actions, NotificationLink? link, AppUser author) =>
        teams.IsReady
            ? (await dispatcher.TeamsAsync(teams, title, text, facts, actions, link, author)).Result
            : await dispatcher.RecordAsync(NotificationChannel.Teams, Shown(teams.Url), title, text, NotificationStatus.Disabled,
                Messages.Integration_Disabled_Teams, link, author);

    /// <summary>Saved settings; database unreadable: all channels disabled (the notification is not sent, the caller continues).</summary>
    private async Task<IReadOnlyDictionary<IntegrationType, IntegrationSettings>> LoadAsync()
    {
        try
        {
            return await store.GetManyAsync(IntegrationValidator.Managed, CancellationToken.None);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Réglages des intégrations illisibles : notification non envoyée");
            return IntegrationValidator.Managed.ToDictionary(t => t, IntegrationSettings.Default);
        }
    }

    /// <summary>Recipients split by language; languages unreadable (database down): all in the default language, the send continues.</summary>
    private async Task<IReadOnlyList<LanguageGroup>> GroupAsync(IReadOnlyList<string> recipients)
    {
        IReadOnlyDictionary<string, string> chosen;
        try
        {
            chosen = await languages.ForRecipientsAsync(recipients, CancellationToken.None);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Langue des destinataires illisible : envoi dans la langue par défaut");
            chosen = new Dictionary<string, string>();
        }

        return RecipientLanguages.Group(recipients, chosen, SharedLanguage());
    }

    /// <summary>Language of the shared channels and of recipients without an account; setting unreadable: French.</summary>
    private string SharedLanguage()
    {
        try
        {
            return languages.DefaultLanguage;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Langue par défaut illisible : envoi en français");
            return Languages.French;
        }
    }

    /// <summary>
    ///     Send in one language: the message is written and sent in that culture, the caller's does not change (culture specific to
    ///     each asynchronous call, restored at the end).
    /// </summary>
    private static async Task<T> InAsync<T>(string language, Func<Task<T>> send)
    {
        using var _ = new LanguageScope(language);
        return await send();
    }

    private static async Task<IReadOnlyList<NotificationResultDto>> One(Task<NotificationResultDto> send) => [await send];

    private static NotificationText Compose(Func<NotificationText> compose)
    {
        var text = compose();
        return text with { Subject = NotificationFormat.SingleLine(text.Subject) };
    }

    private static ReportMailContent ComposeReport(Func<ReportMailContent> compose)
    {
        var mail = compose();
        return mail with { Subject = NotificationFormat.SingleLine(mail.Subject) };
    }

    /// <summary>The link, with the label written in the message language if it has its own.</summary>
    private static NotificationLink? Linked(NotificationLink? link, NotificationText text) =>
        link is null || text.LinkLabel is null ? link : link with { Label = text.LinkLabel };

    /// <summary>Requester and created ticket, quoted in the mail and in Teams (labels in the current language).</summary>
    private static List<NotificationFact> Facts(NotificationPerson? requester, OdooTicket? ticket)
    {
        var facts = new List<NotificationFact>();
        if (requester is not null)
            facts.Add(new NotificationFact(Messages.Integration_Message_Requester, Describe(requester)));
        if (ticket is not null)
            facts.Add(new NotificationFact(Messages.Integration_Message_TicketLabel,
                F(Messages.Integration_Message_TicketValue, ticket.Id.ToString(CultureInfo.InvariantCulture), ticket.Url)));
        return facts;
    }

    private static List<TeamsAction> Actions(OdooTicket? ticket) => ticket is null
        ? []
        : [new TeamsAction(F(Messages.Integration_Message_Ticket, ticket.Id.ToString(CultureInfo.InvariantCulture)), ticket.Url)];

    private static string Shown(string value) => string.IsNullOrWhiteSpace(value) ? "—" : value;

    private static string Describe(NotificationPerson person) =>
        string.IsNullOrWhiteSpace(person.Email) || person.Email == person.Name ? person.Name : $"{person.Name} <{person.Email}>";
}

/// <summary>Outcome of an attempt: log line, technical details of a failure, created ticket.</summary>
internal sealed record DispatchOutcome(NotificationResultDto Result, string? TechnicalDetails, OdooTicket? Ticket = null);

/// <summary>
///     One attempt on a channel, with given settings (saved, or those of a test): send bounded by the channel timeout, log
///     line, warning in the logs on failure. Never throws.
/// </summary>
internal sealed class NotificationDispatcher(
    IMailSender mail,
    ITeamsNotifier teams,
    IOdooTicketService odoo,
    IWebhookSender webhooks,
    INotificationLog journal,
    Wilco.Api.Services.PublicAddress.IPublicAddress publicAddress,
    ISettingsService settings,
    TimeProvider time,
    ILogger<NotificationDispatcher> logger)
{
    /// <summary>Timeout of each channel ("notifications.delai" setting).</summary>
    public TimeSpan Timeout => TimeSpan.FromSeconds(Math.Max(1, settings.GetInteger(NotificationsSettings.TimeoutSeconds)));

    /// <summary>Link label: its own ("See the request"), otherwise "Open in wilco".</summary>
    private static string OpenLabel(NotificationLink? link) => link?.Label is { Length: > 0 } label ? label : Messages.Integration_Message_Open;

    /// <summary>Absolute link to the object (public address of the interface), or null.</summary>
    public string? AbsoluteLink(NotificationLink? link) => NotificationFormat.AbsoluteLink(publicAddress.Url, link?.Url);

    /// <summary>Text kept in the notification log: <paramref name="hidden" /> (verification code) masked.</summary>
    internal static string Mask(string text, string? hidden) =>
        string.IsNullOrEmpty(hidden) ? text : text.Replace(hidden, "••••••", StringComparison.Ordinal);

    /// <summary>Link kept in the log: the one of the text, masked too.</summary>
    internal static NotificationLink? Mask(NotificationLink? link, string? hidden) =>
        link?.Url is { } url ? link with { Url = Mask(url, hidden) } : link;

    public Task<DispatchOutcome> MailAsync(IntegrationSettings smtp, IReadOnlyList<string> to, string subject, string body,
        IReadOnlyList<NotificationFact> facts, string? replyTo, NotificationLink? link, AppUser author, string? hidden = null)
    {
        var absolute = AbsoluteLink(link);
        var outgoing = new OutgoingMail
        {
            To = to,
            Subject = subject,
            Text = NotificationFormat.Text(body, facts, absolute, OpenLabel(link), Messages.Integration_Message_Footer),
            Html = NotificationFormat.Html(subject, body, facts, absolute, OpenLabel(link), Messages.Integration_Message_Footer),
            ReplyTo = replyTo
        };
        // The link of the log is the one of the text: masked too.
        var kept = Mask(link, hidden);
        return AttemptAsync(NotificationChannel.Email, string.Join(", ", to), subject, Mask(outgoing.Text, hidden), kept, author, async ct =>
        {
            await mail.SendAsync(smtp, outgoing, ct);
            return null;
        });
    }

    /// <summary>Mail already formatted by the caller (HTML template and its plain text).</summary>
    public Task<DispatchOutcome> MailHtmlAsync(IntegrationSettings smtp, IReadOnlyList<string> to, string subject, string html, string text, NotificationLink? link,
        AppUser author, IReadOnlyList<MailImage> images)
    {
        var outgoing = new OutgoingMail { To = to, Subject = subject, Text = text, Html = html, Images = images };
        return AttemptAsync(NotificationChannel.Email, string.Join(", ", to), subject, text, link, author, async ct =>
        {
            await mail.SendAsync(smtp, outgoing, ct);
            return null;
        });
    }

    public Task<DispatchOutcome> TeamsAsync(IntegrationSettings settings, string title, string text, IReadOnlyList<NotificationFact> facts,
        IReadOnlyList<TeamsAction> actions, NotificationLink? link, AppUser author)
    {
        var absolute = AbsoluteLink(link);
        // Reply buttons: their relative address made absolute like the main link.
        actions = [.. actions.Select(a => a.Url.StartsWith('/') ? a with { Url = AbsoluteLink(new NotificationLink(null, null, a.Url)) ?? a.Url } : a)];
        var message = new TeamsMessage
        {
            Title = title, Text = text, Facts = facts,
            Actions = absolute is null ? actions : [new TeamsAction(OpenLabel(link), absolute), .. actions]
        };
        var stored = NotificationFormat.Text(text, facts, absolute, OpenLabel(link), Messages.Integration_Message_Footer);
        return AttemptAsync(NotificationChannel.Teams, TeamsNotifier.Host(settings.Secret ?? ""), title, stored, link, author, async ct =>
        {
            await teams.SendAsync(settings.Secret ?? "", message, ct);
            return null;
        });
    }

    public async Task<DispatchOutcome> TicketAsync(IntegrationSettings settings, string subject, string body, IReadOnlyList<NotificationFact> facts,
        string? requesterEmail, NotificationLink? link, AppUser author)
    {
        var absolute = AbsoluteLink(link);
        var html = NotificationFormat.TicketHtml(body, facts, absolute, OpenLabel(link));
        var stored = NotificationFormat.Text(body, facts, absolute, OpenLabel(link), Messages.Integration_Message_Footer);
        OdooTicket? created = null;
        var outcome = await AttemptAsync(NotificationChannel.Odoo, settings.Url, subject, stored, link, author, async ct =>
        {
            created = await odoo.CreateTicketAsync(settings, new OdooTicketRequest(subject, html, requesterEmail), ct);
            return created;
        });
        return outcome with { Ticket = created };
    }

    /// <summary>
    ///     Outgoing webhook: payload in the webhook format, absolute link to the object, signature; set attempts and pauses
    ///     ("notifications.webhook.*"), the channel bounded by their sum; <paramref name="retry" /> false (manual test): a single attempt. In the
    ///     log: its name and host, never the full address.
    /// </summary>
    public Task<DispatchOutcome> WebhookAsync(WebhookTarget target, WebhookMessage message, NotificationLink? link, AppUser author, bool retry = true, bool personal = false)
    {
        var absolute = AbsoluteLink(link);
        var body = WebhookPayload.Build(target.Webhook.Format, message with { Link = absolute });
        var stored = NotificationFormat.Text(message.Text, [], absolute, Messages.Integration_Message_Open, Messages.Integration_Message_Footer);
        // The reference in the log is the delivery identifier (X-Wilco-Delivery): the receiver and the log speak of the same send.
        var delivery = WebhookPayload.NewDeliveryId();
        return AttemptAsync(NotificationChannel.Webhook, WebhookRecipient(target.Webhook), message.Title, stored, link, author, async ct =>
        {
            await webhooks.SendAsync(target.Url ?? "", target.Secret, message.Event, body, ct, retry, delivery, personal);
            return null;
        }, (retry ? WebhookRetryPolicy.From(settings) : WebhookRetryPolicy.From(settings).Once()).Total, delivery);
    }

    /// <summary>
    ///     Send of a notification to ONE person through their Teams (direct message): log line, attempt bounded by the channel timeout.
    ///     <paramref name="send" />
    ///     receives the absolute link to the object; never throws.
    /// </summary>
    public Task<DispatchOutcome> TeamsDirectAsync(string recipient, string title, string text, NotificationLink? link, AppUser author,
        Func<string?, CancellationToken, Task> send)
    {
        var absolute = AbsoluteLink(link);
        var stored = NotificationFormat.Text(text, [], absolute, OpenLabel(link), Messages.Integration_Message_Footer);
        return AttemptAsync(NotificationChannel.Teams, recipient, title, stored, link, author, async ct =>
        {
            await send(absolute, ct);
            return null;
        });
    }

    /// <summary>Recipient of a webhook in the log: "CI GitLab · gitlab.example.org".</summary>
    public static string WebhookRecipient(WebhookDto webhook) => $"{webhook.Name} · {webhook.Host}";

    /// <summary>Attempt without sending: channel disabled, or request refused in advance (invalid address).</summary>
    public async Task<NotificationResultDto> RecordAsync(NotificationChannel channel, string recipient, string subject, string body,
        NotificationStatus status, string reason, NotificationLink? link, AppUser author)
    {
        var entry = Entry(channel, recipient, subject, body, status, reason, null, link, author, 0);
        return Result(entry, await journal.AddAsync(entry));
    }

    private async Task<DispatchOutcome> AttemptAsync(NotificationChannel channel, string recipient, string subject, string body, NotificationLink? link,
        AppUser author, Func<CancellationToken, Task<OdooTicket?>> send, TimeSpan? limit = null, string? reference = null)
    {
        var timeout = limit ?? Timeout;
        var started = time.GetTimestamp();
        string? error = null;
        string? details = null;
        OdooTicket? ticket = null;
        using (var cts = new CancellationTokenSource(timeout, time))
        {
            try
            {
                ticket = await send(cts.Token);
            }
            catch (Exception ex) when (cts.IsCancellationRequested)
            {
                error = F(Messages.Error_Integration_Timeout, (int)timeout.TotalSeconds);
                details = ex.GetType().Name + " : " + ex.Message;
            }
            catch (IntegrationException ex)
            {
                error = ex.Message;
                details = ex.TechnicalDetails;
            }
            catch (Exception ex)
            {
                error = F(Messages.Error_Integration_Unexpected, ex.Message);
                details = ex.ToString();
            }
        }

        if (error is not null)
            logger.LogWarning("Notification {Channel} vers {Recipient} en échec : {Error} ({Details})", channel, recipient, error, details);
        var entry = Entry(channel, recipient, subject, body, error is null ? NotificationStatus.Sent : NotificationStatus.Failed, error, ticket, link,
            author, (long)time.GetElapsedTime(started).TotalMilliseconds, reference);
        return new DispatchOutcome(Result(entry, await journal.AddAsync(entry)), details);
    }

    private NotificationDto Entry(NotificationChannel channel, string recipient, string subject, string body, NotificationStatus status, string? error,
        OdooTicket? ticket, NotificationLink? link, AppUser author, long durationMs, string? reference = null) => new()
    {
        CreatedAt = time.GetUtcNow(),
        Channel = channel,
        Recipient = recipient,
        Subject = subject,
        Body = body,
        Status = status,
        Error = error,
        Reference = ticket?.Id.ToString(CultureInfo.InvariantCulture) ?? reference,
        ReferenceUrl = ticket?.Url,
        EntityType = link?.EntityType,
        EntityId = link?.EntityId,
        Link = link?.Url,
        AuthorId = author.Id,
        AuthorName = author.Email,
        DurationMs = durationMs
    };

    private static NotificationResultDto Result(NotificationDto entry, long? id) => new()
    {
        Channel = entry.Channel,
        Status = entry.Status,
        Recipient = entry.Recipient,
        Error = entry.Error,
        Reference = entry.Reference,
        ReferenceUrl = entry.ReferenceUrl,
        NotificationId = id
    };
}
