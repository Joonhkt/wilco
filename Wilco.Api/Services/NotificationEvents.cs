using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Wilco.Api.Auth;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>
///     One-off events of Settings › Notifications: backup run, end or stop of a maintenance, extension
///     requested, sign-in refused, token created or revoked. Sent right away to the systems of their rule if "As soon as it happens" is
///     checked (<see cref="NotificationEngineRules.Immediate" />). Events that last go through <see cref="NotificationEngine" />.
/// </summary>
public interface INotificationEvents
{
    /// <summary>Systems where the event would go (none: the rule does not send it).</summary>
    Task<IReadOnlyList<IntegrationType>> TargetsAsync(NotificationOccurrence occurrence, CancellationToken ct);

    /// <summary>
    ///     Systems chosen in the event line if "As soon as it happens" is checked, configured or not (an unconfigured system is noted
    ///     "disabled" in the notification log); none otherwise.
    /// </summary>
    Task<IReadOnlyList<IntegrationType>> ChosenAsync(string eventId, CancellationToken ct);

    /// <summary>
    ///     Notifications silenced for this datacenter ("Silence notifications")? Mail, Teams and webhooks are then skipped, including
    ///     the mail of a backup run; no datacenter (empty name): never silenced.
    /// </summary>
    Task<bool> IsSilencedAsync(string datacenter, CancellationToken ct);

    /// <summary>Would the event go out (systems or outgoing webhooks)?</summary>
    Task<bool> SendsAsync(NotificationOccurrence occurrence, CancellationToken ct);

    /// <summary>
    ///     Sends the event according to its rule (systems and webhooks). <b>Never throws</b>: the action that triggered it continues.
    /// </summary>
    Task RaiseAsync(NotificationOccurrence occurrence);

    /// <summary>
    ///     Like <see cref="RaiseAsync" /> but without waiting: the send (mail server, Teams, retries of a failing webhook) goes to the
    ///     background, the request that triggered the event answers right away. <b>Never throws</b>.
    /// </summary>
    void Post(NotificationOccurrence occurrence) => _ = Task.Run(() => RaiseAsync(occurrence), CancellationToken.None);

    /// <summary>
    ///     Sends the event only to the webhooks of its rule: for those whose other systems go elsewhere (extension
    ///     request, mail of each run). <b>Never throws</b>.
    /// </summary>
    Task RaiseWebhooksAsync(NotificationOccurrence occurrence);
}

internal sealed class NotificationEvents(INotificationRulesService rules, INotificationService notifications, INotificationSilenceService silences,
    TimeProvider time, ILogger<NotificationEvents> logger, IBellPosts? posts = null)
    : INotificationEvents
{
    public async Task<bool> IsSilencedAsync(string datacenter, CancellationToken ct) =>
        datacenter.Length > 0 && (await silences.SilencedNamesAsync(ct)).Contains(datacenter);

    /// <summary>The event is held back by the silence of its datacenter, except a critical event of a silence that lets them through.</summary>
    private async Task<bool> HeldBackAsync(NotificationOccurrence occurrence, CancellationToken ct) =>
        await IsSilencedAsync(occurrence.Datacenter, ct)
        && !(NotificationEngineRules.IsCritical(occurrence.EventId) && (await silences.CriticalPassNamesAsync(ct)).Contains(occurrence.Datacenter));

    public async Task<IReadOnlyList<IntegrationType>> TargetsAsync(NotificationOccurrence occurrence, CancellationToken ct) =>
        await HeldBackAsync(occurrence, ct)
            ? []
            : NotificationEngineRules.Immediate(occurrence, await rules.RulesAsync(ct), rules.Defaults, await rules.ConfiguredAsync(ct));

    // The bell and the chosen channels count too, without a mail server or Teams set up (local sign-in blocked).
    public async Task<bool> SendsAsync(NotificationOccurrence occurrence, CancellationToken ct) =>
        (await TargetsAsync(occurrence, ct)).Count > 0 || (await WebhooksAsync(occurrence, ct)).Count > 0
        || (posts is not null && await BellReachedAsync(occurrence));

    private async Task<IReadOnlyList<string>> WebhooksAsync(NotificationOccurrence occurrence, CancellationToken ct) =>
        await HeldBackAsync(occurrence, ct)
            ? []
            : NotificationEngineRules.ImmediateWebhooks(occurrence, await rules.RulesAsync(ct), rules.Defaults, await rules.ReadyWebhooksAsync(ct));

    public async Task<IReadOnlyList<IntegrationType>> ChosenAsync(string eventId, CancellationToken ct) =>
        (await rules.RulesAsync(ct)).LastOrDefault(r => r.EventId == eventId) is { Immediate: true } rule ? rule.Systems : [];

    public async Task RaiseAsync(NotificationOccurrence occurrence)
    {
        try
        {
            var targets = await TargetsAsync(occurrence, CancellationToken.None);
            var hooks = await WebhooksAsync(occurrence, CancellationToken.None);
            // The bell and the channels chosen by each person do not depend on a configured mail server or Teams; only
            // on the event rule ("As soon as it happens") and on a datacenter not silenced.
            var bell = posts is not null && (targets.Count > 0 || hooks.Count > 0 || await BellReachedAsync(occurrence));
            if (targets.Count == 0 && hooks.Count == 0 && !bell)
                return;
            var link = Link(occurrence);
            if (targets.Count > 0)
                await notifications.SendEventAsync(targets, () => Texts(occurrence), link, AppUser.System);
            if (hooks.Count > 0)
                await notifications.SendWebhooksAsync(hooks, () => Message(occurrence), link, AppUser.System);
            // Every notification also in the bell, for the people whose rights cover it, and by mail to whoever chose it.
            if (bell)
                await posts!.PostEventAsync(occurrence, itMailed: targets.Contains(IntegrationType.Smtp));
        }
        // Database unreadable, channel down: the notification is lost, never the action that triggered it.
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Notification {Event} ({Subject}) non envoyée", occurrence.EventId, occurrence.Subject);
        }
    }

    /// <summary>The bell receives the event: a system chosen by the rule, or "As soon as it happens" alone for an event that allows it.</summary>
    private async Task<bool> BellReachedAsync(NotificationOccurrence occurrence) =>
        (await ReachedAsync(occurrence)).Count > 0
        || (!await HeldBackAsync(occurrence, CancellationToken.None)
            && NotificationEngineRules.ImmediateInBell(occurrence, await rules.RulesAsync(CancellationToken.None), rules.Defaults));

    /// <summary>Systems that the rule chooses for the event (threshold reached, datacenter not silenced), configured or not.</summary>
    private async Task<IReadOnlyList<IntegrationType>> ReachedAsync(NotificationOccurrence occurrence) =>
        await HeldBackAsync(occurrence, CancellationToken.None)
            ? []
            : NotificationEngineRules.Immediate(occurrence, await rules.RulesAsync(CancellationToken.None), rules.Defaults, Enum.GetValues<IntegrationType>());

    public async Task RaiseWebhooksAsync(NotificationOccurrence occurrence)
    {
        try
        {
            var hooks = await WebhooksAsync(occurrence, CancellationToken.None);
            if (hooks.Count == 0)
                return;
            await notifications.SendWebhooksAsync(hooks, () => Message(occurrence), Link(occurrence), AppUser.System);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Webhooks de {Event} ({Subject}) non envoyés", occurrence.EventId, occurrence.Subject);
        }
    }

    /// <summary>Mail subject and text (reused as is by the webhooks), written in the current language; own link label.</summary>
    internal static NotificationText Texts(NotificationOccurrence occurrence)
    {
        var title = occurrence.Title.ToString();
        // Short subject (the detail of a failure stays in the body): never the raw causes of ten VMs in the mail list.
        return new NotificationText(
            NotificationEngineRules.BoundSubject(F(Messages.Notif_Engine_Subject, title)),
            occurrence.Datacenter.Length == 0 ? title : F(Messages.Notif_Engine_Body, title, occurrence.Datacenter),
            occurrence.LinkLabel?.ToString())
        {
            Choices = [.. (occurrence.Choices ?? []).Select(c => new Integrations.TeamsAction(c.Label.ToString(), c.Url))]
        };
    }

    /// <summary>Link to the object of the event (its label is written with the text, in the recipient's language).</summary>
    internal static NotificationLink? Link(NotificationOccurrence occurrence) =>
        occurrence.Link is null ? null : new NotificationLink(occurrence.EventId, NotificationEngineRules.DisplaySubject(occurrence.Subject), occurrence.Link);

    private WebhookMessage Message(NotificationOccurrence occurrence) => ToWebhook(occurrence, time.GetUtcNow());

    /// <summary>Message of a webhook, in the current language: the event title, the mail text, the link (made absolute on send).</summary>
    internal static WebhookMessage ToWebhook(NotificationOccurrence occurrence, DateTimeOffset at) =>
        new(occurrence.EventId, occurrence.Title.ToString(), Texts(occurrence).Body, occurrence.Datacenter, NotificationEngineRules.DisplaySubject(occurrence.Subject), at, occurrence.Link);
}
