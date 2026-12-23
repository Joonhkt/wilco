using System.Text.Json.Serialization;

namespace Entities.Models;

/// <summary>Payload format of an outgoing webhook (Integrations).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<WebhookFormat>))]
public enum WebhookFormat
{
    /// <summary>Generic JSON: event, title, text, datacenter, object, time, link.</summary>
    Json,

    /// <summary>Slack incoming webhook: a text (mrkdwn) with the link.</summary>
    Slack,

    /// <summary>Mattermost incoming webhook: a text (Markdown) with the link.</summary>
    Mattermost,

    /// <summary>GitLab pipeline trigger: WILCO_* variables (token and branch in the address: ?token=…&amp;ref=main).</summary>
    GitLabTrigger
}

/// <summary>
///     Outgoing webhook as seen by the front end: the address (which often carries a token) and the signing secret never leave it, only
///     the host and whether they are present.
/// </summary>
public sealed record WebhookDto
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public WebhookFormat Format { get; init; }

    /// <summary>Host of the address ("hooks.slack.com"), for display.</summary>
    public string Host { get; init; } = "";

    public bool Enabled { get; init; } = true;

    /// <summary>A signing secret (HMAC) is stored, encrypted.</summary>
    public bool HasSecret { get; init; }

    /// <summary>The address or the secret can no longer be decrypted (master key changed): to be entered again.</summary>
    public bool SecretUnreadable { get; init; }

    public DateTimeOffset UpdatedAt { get; init; }
    public string UpdatedBy { get; init; } = "";
    public DateTimeOffset? LastTestAt { get; init; }
    public bool? LastTestSuccess { get; init; }
    public string? LastTestMessage { get; init; }
}

/// <summary>Creation or edit of a webhook; empty address or secret: the stored ones are kept.</summary>
public sealed record WebhookRequest
{
    public string Name { get; init; } = "";
    public WebhookFormat Format { get; init; }

    /// <summary>Full address (https://…), required at creation; empty: the stored one.</summary>
    public string? Url { get; init; }

    /// <summary>Secret of the X-Wilco-Signature signature; empty: the stored one.</summary>
    public string? Secret { get; init; }

    /// <summary>Removes the stored secret (no more signature).</summary>
    public bool ClearSecret { get; init; }

    public bool Enabled { get; init; } = true;

    /// <summary>The address and the secret are never displayed, even in a log: only their presence.</summary>
    public override string ToString() =>
        $"{nameof(WebhookRequest)} {{ Name = {Name}, Format = {Format}, Url = {(string.IsNullOrEmpty(Url) ? "(vide)" : "***")}, " +
        $"Secret = {(string.IsNullOrEmpty(Secret) ? "(vide)" : "***")}, ClearSecret = {ClearSecret}, Enabled = {Enabled} }}";
}

/// <summary>Webhook offered in "To" of Parameters › Notifications: one badge per webhook.</summary>
public sealed record NotificationWebhookRef(string Id, string Name, bool Ready);

/// <summary>Message of a webhook: the same text as the mail, and the link to the page of the object.</summary>
/// <param name="Event">Event identifier ("backup-failed").</param>
/// <param name="Title">Title (mail subject).</param>
/// <param name="Text">Text (mail body).</param>
/// <param name="Datacenter">Datacenter concerned, empty outside a datacenter.</param>
/// <param name="Subject">Object concerned (VM, node, run), if known.</param>
/// <param name="At">Time of the event.</param>
/// <param name="Link">Absolute link to the page of the object, if known.</param>
public sealed record WebhookMessage(string Event, string Title, string Text, string Datacenter, string? Subject, DateTimeOffset At, string? Link);
