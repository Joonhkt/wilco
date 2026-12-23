using System.Text.Json.Serialization;
using Entities.Localization;

namespace Entities.Models;

/// <summary>
///     Integrations configured in the application: one settings row per type. Mail, Teams and Odoo are used for notifications;
///     Semaphore, Guacamole and Uptime Kuma are the connectors of the Clients area (read with a service account).
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<IntegrationType>))]
public enum IntegrationType
{
    /// <summary>Mail: SMTP server (emails to the mail recipients and to people).</summary>
    Smtp,

    /// <summary>Microsoft Teams: "Workflows" webhook of a channel (adaptive cards).</summary>
    Teams,

    /// <summary>Odoo: helpdesk tickets (JSON-RPC).</summary>
    Odoo,

    /// <summary>Semaphore (Ansible): templates, environments and tasks of the clients (API token).</summary>
    Semaphore,

    /// <summary>Guacamole: RDP / SSH connections to the client servers (read-only service account).</summary>
    Guacamole,

    /// <summary>Uptime Kuma: monitors of the clients, read from one or more public status pages.</summary>
    UptimeKuma,

    /// <summary>Gatus: monitors of the clients (wilco.yaml file written by {app}), states read through its REST API.</summary>
    Gatus,

    /// <summary>Terrakube: workspaces and OpenTofu state of the clients, read only (API token).</summary>
    Terrakube
}

/// <summary>Encryption of the connection to the SMTP server.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<SmtpSecurity>))]
public enum SmtpSecurity
{
    /// <summary>None: internal relay (port 25), everything travels in clear text.</summary>
    None,

    /// <summary>STARTTLS: clear-text connection then switch to TLS before authentication (port 587).</summary>
    StartTls,

    /// <summary>TLS from the start of the connection (SMTPS, port 465).</summary>
    Ssl
}

/// <summary>Options specific to each type (jsonb column): only those of the configured type are read.</summary>
public sealed record IntegrationOptions
{
    /// <summary>Mail: sender address.</summary>
    public string? FromAddress { get; init; }

    /// <summary>Mail: displayed name of the sender; empty, that of the application.</summary>
    public string? FromName { get; init; }

    public SmtpSecurity Security { get; init; } = SmtpSecurity.StartTls;

    /// <summary>Mail: recipients of the requests addressed to the administrators.</summary>
    public IReadOnlyList<string> ItRecipients { get; init; } = [];

    /// <summary>Odoo: database.</summary>
    public string? Database { get; init; }

    /// <summary>Odoo: ticket model (helpdesk.ticket by default).</summary>
    public string? Model { get; init; }

    /// <summary>Odoo: helpdesk team (team_id), optional.</summary>
    public int? TeamId { get; init; }

    /// <summary>Odoo: ticket field that receives the requester's email (partner_email by default, empty: none).</summary>
    public string? RequesterEmailField { get; init; }

    /// <summary>Semaphore: default project (number visible in the URL "/project/1/…"), optional.</summary>
    public int? ProjectId { get; init; }

    /// <summary>Guacamole: enforced data source (mysql, postgresql, ldap…); empty: the one Guacamole gives at login.</summary>
    public string? DataSource { get; init; }

    /// <summary>
    ///     Semaphore, Guacamole, Uptime Kuma: address opened by people's browsers (links on the client page, RDP), if it
    ///     differs from the one the API uses (proxy, internal name); empty: the connector URL.
    /// </summary>
    public string? PublicUrl { get; init; }

    /// <summary>Uptime Kuma: identifiers (slugs) of the status pages read, as in the URL "/status/clients".</summary>
    public IReadOnlyList<string> StatusPages { get; init; } = [];

    /// <summary>
    ///     Semaphore, Guacamole, Uptime Kuma: do not verify the HTTPS certificate (internal certificate not trusted by the container).
    ///     The connection stays encrypted but is no longer authenticated: keep this for the internal network.
    /// </summary>
    public bool SkipTlsVerification { get; init; }

    /// <summary>Gatus: datacenter of the VM that carries the Docker host where the configuration file is written (optional).</summary>
    public string? GatusDatacenterId { get; init; }

    /// <summary>Gatus: number of the VM of this Docker host (already connected in Docker).</summary>
    public int? GatusVmId { get; init; }

    /// <summary>Gatus: path of the monitors file on this host (e.g. /opt/gatus/config/wilco.yaml); empty: "YAML to copy".</summary>
    public string? GatusConfigPath { get; init; }
}

/// <summary>
///     Settings of an integration as seen by the front end: the secret (SMTP password, Teams webhook URL, Odoo API key, Semaphore
///     token, Guacamole password) never leaves it, only <see cref="HasSecret" /> tells whether it is present.
/// </summary>
public sealed record IntegrationDto
{
    public IntegrationType Type { get; init; }
    public bool Enabled { get; init; }

    /// <summary>
    ///     Mail: SMTP server; Odoo, Semaphore, Guacamole, Uptime Kuma: base URL; Teams: webhook host (the full URL is
    ///     secret).
    /// </summary>
    public string Url { get; init; } = "";

    public int? Port { get; init; }

    /// <summary>
    ///     Mail: SMTP account (empty: relay without authentication); Odoo: login of the technical account; Guacamole: service
    ///     account.
    /// </summary>
    public string Username { get; init; } = "";

    public bool HasSecret { get; init; }

    /// <summary>A secret is stored but can no longer be decrypted (encryption key changed): it must be entered again.</summary>
    public bool SecretUnreadable { get; init; }

    public IntegrationOptions Options { get; init; } = new();

    /// <summary>Enabled and complete: notifications go out through this channel (connector: the Clients area reads it).</summary>
    public bool Configured { get; init; }

    /// <summary>
    ///     Mail, Teams, Odoo: the public address of the application (PUBLIC_URL) is not set, messages go out without a link; the
    ///     form tells the admin so, never a made-up address.
    /// </summary>
    public bool PublicUrlMissing { get; init; }

    /// <summary>
    ///     Mail: the SMTP server is a test mailbox ("Mailpit", "MailHog"): emails stay there, nothing goes out. Null otherwise.
    /// </summary>
    public string? TestMailbox { get; init; }

    /// <summary>Address of the web interface of the test mailbox (new tab); null when it is not a test mailbox.</summary>
    public string? TestMailboxUrl { get; init; }

    /// <summary>Null as long as the settings have never been saved.</summary>
    public DateTimeOffset? UpdatedAt { get; init; }

    public string? UpdatedBy { get; init; }

    /// <summary>Last test of the saved settings (cleared when the connection changes).</summary>
    public DateTimeOffset? LastTestAt { get; init; }

    public bool? LastTestSuccess { get; init; }
    public string? LastTestMessage { get => ResourceTexts.InViewerLanguage(field); init; }
}

/// <summary>Saving (or testing) the settings of an integration.</summary>
public sealed record IntegrationUpsertRequest
{
    public bool Enabled { get; init; }

    /// <summary>
    ///     Mail: SMTP server; Odoo, Semaphore, Guacamole, Uptime Kuma: base URL. Ignored for Teams (the webhook URL is the
    ///     secret).
    /// </summary>
    public string Url { get; init; } = "";

    public int? Port { get; init; }
    public string Username { get; init; } = "";

    /// <summary>
    ///     SMTP password, Teams webhook URL, Odoo API key, Semaphore API token or Guacamole password. Empty = keep the
    ///     stored secret.
    /// </summary>
    public string? Secret { get; init; }

    /// <summary>Removes the stored secret (ignored if a new secret is supplied).</summary>
    public bool ClearSecret { get; init; }

    public IntegrationOptions Options { get; init; } = new();

    /// <summary>
    ///     The secret (password, Teams webhook URL, API key) is never displayed, not even in a log: only its presence. The
    ///     options (addresses, models) do not contain any.
    /// </summary>
    public override string ToString() =>
        $"{nameof(IntegrationUpsertRequest)} {{ Enabled = {Enabled}, Url = {Url}, Port = {Port}, Username = {Username}, " +
        $"Secret = {(string.IsNullOrEmpty(Secret) ? "(vide)" : "***")}, ClearSecret = {ClearSecret} }}";
}

/// <summary>Test of an integration with the form values (empty secret: the stored one).</summary>
public sealed record IntegrationTestRequest
{
    public IntegrationUpsertRequest Settings { get; init; } = new();

    /// <summary>Mail: recipient of the test message (empty: the caller's address).</summary>
    public string? To { get; init; }

    /// <summary>Odoo: also creates a test ticket (otherwise: connection and model only, nothing is created).</summary>
    public bool CreateTicket { get; init; }

    /// <summary>Connector: only checks that the service answers at the address (wizard, Address step), without an account or token.</summary>
    public bool AddressOnly { get; init; }
}

/// <summary>Result of an integration test.</summary>
public sealed record IntegrationTestResult
{
    public bool Success { get; init; }
    public string Message { get; init; } = "";
    public string? TechnicalDetails { get; init; }

    /// <summary>Odoo: number of the test ticket created.</summary>
    public string? Reference { get; init; }

    public string? ReferenceUrl { get; init; }

    /// <summary>Test mailbox: address of the web interface of the mailbox (Mailpit, MailHog) where the test message stayed; null otherwise.</summary>
    public string? MailboxUrl { get; init; }

    /// <summary>Connector: what the test read (projects, figures, badges of the wizard); null for a channel or an address alone.</summary>
    public ConnectorReadinessDto? Readiness { get; init; }
}

/// <summary>Channel of a notification.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<NotificationChannel>))]
public enum NotificationChannel
{
    Email,
    Teams,
    Odoo,

    /// <summary>Outgoing webhook: one per declared webhook, with its name and host as recipient.</summary>
    Webhook
}

/// <summary>Outcome of a notification attempt.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<NotificationStatus>))]
public enum NotificationStatus
{
    /// <summary>Accepted by the server (email handed to SMTP, message accepted by Teams, ticket created).</summary>
    Sent,

    /// <summary>Channel down or settings refused: the error is kept.</summary>
    Failed,

    /// <summary>Channel not configured or disabled: nothing was attempted.</summary>
    Disabled
}

/// <summary>Person behind a request (displayed name and email, if known).</summary>
public sealed record NotificationPerson(string Name, string? Email);

/// <summary>Object concerned by a notification (type and identifier) and its link in the application ("/lab/environments/…").</summary>
public sealed record NotificationLink(string? EntityType, string? EntityId, string? Url, string? Label = null);

/// <summary>Outcome of a channel for a notification.</summary>
public sealed record NotificationResultDto
{
    public NotificationChannel Channel { get; init; }
    public NotificationStatus Status { get; init; }
    public string Recipient { get; init; } = "";
    public string? Error { get; init; }

    /// <summary>Odoo: number of the ticket created.</summary>
    public string? Reference { get; init; }

    public string? ReferenceUrl { get; init; }

    /// <summary>Row of the notification log (null if it could not be written).</summary>
    public long? NotificationId { get; init; }
}

/// <summary>Outcome of each channel for a request to the administrators.</summary>
public sealed record NotificationReport
{
    public IReadOnlyList<NotificationResultDto> Results { get; init; } = [];

    /// <summary>Odoo ticket created, if there is one.</summary>
    public NotificationResultDto? Ticket => Results.FirstOrDefault(r => r is { Channel: NotificationChannel.Odoo, Status: NotificationStatus.Sent });

    /// <summary>At least one channel passed the request on.</summary>
    public bool Delivered => Results.Any(r => r.Status == NotificationStatus.Sent);
}

/// <summary>Row of the notification log.</summary>
public sealed record NotificationDto
{
    public long Id { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public NotificationChannel Channel { get; init; }

    /// <summary>Email addresses, Teams webhook host or Odoo URL.</summary>
    public string Recipient { get; init; } = "";

    public string Subject { get; init; } = "";
    public string Body { get; init; } = "";
    public NotificationStatus Status { get; init; }
    public string? Error { get; init; }
    public string? Reference { get; init; }
    public string? ReferenceUrl { get; init; }
    public string? EntityType { get; init; }
    public string? EntityId { get; init; }

    /// <summary>Link to the object, as supplied (application path or URL).</summary>
    public string? Link { get; init; }

    public string AuthorId { get; init; } = "";
    public string AuthorName { get; init; } = "";
    public long DurationMs { get; init; }
}

/// <summary>Filters of the notification log.</summary>
public sealed record NotificationQuery
{
    /// <summary>One channel. Several: <see cref="Channels" />.</summary>
    public NotificationChannel? Channel { get; init; }

    /// <summary>One status. Several: <see cref="Statuses" />.</summary>
    public NotificationStatus? Status { get; init; }

    /// <summary>Channels (repeated parameter: channels=Email&amp;channels=Teams): any of them, in addition to <see cref="Channel" />.</summary>
    public IReadOnlyList<NotificationChannel>? Channels { get; init; }

    /// <summary>Statuses (repeated parameter: statuses=Failed&amp;statuses=Disabled): any of them, in addition to <see cref="Status" />.</summary>
    public IReadOnlyList<NotificationStatus>? Statuses { get; init; }
    public DateTimeOffset? From { get; init; }
    public DateTimeOffset? To { get; init; }

    /// <summary>Search in the recipient, the subject, the reference and the author.</summary>
    public string? Search { get; init; }

    /// <summary>Cursor: identifier of the last row of the previous page.</summary>
    public long? Before { get; init; }

    public int PageSize { get; init; } = 50;
}

/// <summary>Page of the notification log.</summary>
public sealed record NotificationPage
{
    public IReadOnlyList<NotificationDto> Items { get; init; } = [];

    /// <summary>To pass back in <see cref="NotificationQuery.Before" />; null if there is nothing left.</summary>
    public long? NextCursor { get; init; }

    public bool HasMore => NextCursor.HasValue;
}

/// <summary>Attempts of a channel over the summary period, by outcome.</summary>
public sealed record NotificationChannelCountDto
{
    public NotificationChannel Channel { get; init; }
    public int Sent { get; init; }
    public int Failed { get; init; }
    public int Disabled { get; init; }
}

/// <summary>
///     Summary of the notification log over the last days ("notifications.resume.jours" setting): counters of the
///     Integrations page, per channel (always all three, in enumeration order) and in total.
/// </summary>
public sealed record NotificationSummaryDto
{
    /// <summary>Period covered, in rolling days.</summary>
    public int Days { get; init; }

    /// <summary>Start of the period (UTC).</summary>
    public DateTimeOffset From { get; init; }

    public IReadOnlyList<NotificationChannelCountDto> Channels { get; init; } = [];

    /// <summary>Banner totals: a single rule, what the tiles show (mail, Teams, Odoo); webhooks, which have no figures tile, stay in the log.</summary>
    public int Sent => Tiled.Sum(c => c.Sent);

    public int Failed => Tiled.Sum(c => c.Failed);
    public int Disabled => Tiled.Sum(c => c.Disabled);

    private IEnumerable<NotificationChannelCountDto> Tiled => Channels.Where(c => c.Channel != NotificationChannel.Webhook);

    /// <summary>Counters of a channel (zero if it attempted nothing).</summary>
    public NotificationChannelCountDto For(NotificationChannel channel) =>
        Channels.FirstOrDefault(c => c.Channel == channel) ?? new NotificationChannelCountDto { Channel = channel };
}
