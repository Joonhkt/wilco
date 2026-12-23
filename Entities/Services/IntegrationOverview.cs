using Entities.Models;
using Entities.Resources;
using Entities.Validation;

namespace Entities.Services;

/// <summary>State of an integration on its tile: color of the state icon and of the frame.</summary>
public enum IntegrationHealth
{
    /// <summary>Enabled, complete, last test successful or never tested: the tile is normal, green check mark.</summary>
    Ok,

    /// <summary>Enabled but incomplete: warning frame and icon.</summary>
    Warning,

    /// <summary>Last test failed or unreadable secret: red frame.</summary>
    Failed,

    /// <summary>Never configured or disabled: dotted frame, gray icon.</summary>
    Off
}

/// <summary>State line of the tile, under the figure (the most important one only).</summary>
public enum IntegrationNote
{
    /// <summary>Never configured.</summary>
    NotConfigured,

    /// <summary>Configured but disabled.</summary>
    Disabled,

    /// <summary>The stored secret can no longer be decrypted: to be typed again.</summary>
    SecretUnreadable,

    /// <summary>Enabled but incomplete.</summary>
    Incomplete,

    /// <summary>Last test failed (message and date).</summary>
    TestFailed,

    /// <summary>Connector configured not to verify the certificate.</summary>
    InsecureTls,

    /// <summary>Last test successful (date).</summary>
    TestSucceeded,

    /// <summary>Configured, never tested.</summary>
    NeverTested
}

/// <summary>Main button of the tile.</summary>
public enum IntegrationPrimaryAction
{
    /// <summary>Test the stored settings.</summary>
    Test,

    /// <summary>Open the settings (never configured, disabled, incomplete, failed).</summary>
    Configure
}

/// <summary>
///     Tiles of the Integrations page: state, state line, main button and figures of each integration, computed from its
///     settings (without secrets), the summary of the notification log and what the connector reads.
/// </summary>
public static class IntegrationOverview
{
    /// <summary>
    ///     Address of the test message of the mail service: the first candidate that is a valid address, in order (Entra
    ///     claim, then address of the local account), otherwise null. The tile, the forms and the sending thus give the same address.
    /// </summary>
    public static string? TestAddress(params string?[] candidates) =>
        candidates.Select(c => c?.Trim()).FirstOrDefault(c => !string.IsNullOrEmpty(c) && IntegrationValidator.Email(c) is null);

    /// <summary>Channel of the notification log of a notification integration (null for a connector).</summary>
    public static NotificationChannel? Channel(IntegrationType type) => type switch
    {
        IntegrationType.Smtp => NotificationChannel.Email,
        IntegrationType.Teams => NotificationChannel.Teams,
        IntegrationType.Odoo => NotificationChannel.Odoo,
        _ => null
    };

    /// <summary>State of the tile: that of the settings and of the last test, failed if the connector read has just failed.</summary>
    public static IntegrationHealth Health(IntegrationDto integration, bool readFailed) =>
        readFailed && Health(integration) == IntegrationHealth.Ok ? IntegrationHealth.Failed : Health(integration);

    public static IntegrationHealth Health(IntegrationDto integration) => integration switch
    {
        { UpdatedAt: null } or { Enabled: false } => IntegrationHealth.Off,
        { SecretUnreadable: true } or { Configured: true, LastTestSuccess: false } => IntegrationHealth.Failed,
        { Configured: false } => IntegrationHealth.Warning,
        _ => IntegrationHealth.Ok
    };

    public static IntegrationNote Note(IntegrationDto integration) => integration switch
    {
        { UpdatedAt: null } => IntegrationNote.NotConfigured,
        { Enabled: false } => IntegrationNote.Disabled,
        { SecretUnreadable: true } => IntegrationNote.SecretUnreadable,
        { Configured: false } => IntegrationNote.Incomplete,
        { LastTestSuccess: false } => IntegrationNote.TestFailed,
        _ when IntegrationValidator.IsConnector(integration.Type) && integration.Options.SkipTlsVerification => IntegrationNote.InsecureTls,
        { LastTestSuccess: true } => IntegrationNote.TestSucceeded,
        _ => IntegrationNote.NeverTested
    };

    /// <summary>Test a ready integration whose last test did not fail; otherwise open its settings.</summary>
    public static IntegrationPrimaryAction PrimaryAction(IntegrationDto integration) =>
        Health(integration) == IntegrationHealth.Ok ? IntegrationPrimaryAction.Test : IntegrationPrimaryAction.Configure;

    /// <summary>
    ///     Stored settings taken as they are for a save or a test from the tile (empty secret: the stored one),
    ///     the activation being <paramref name="enabled" />. Teams: the webhook URL is the secret, the displayed host is not sent back.
    /// </summary>
    public static IntegrationUpsertRequest ToRequest(IntegrationDto integration, bool enabled) => new()
    {
        Enabled = enabled,
        Url = integration.Type == IntegrationType.Teams ? "" : integration.Url,
        Port = integration.Port,
        Username = integration.Username,
        Secret = null,
        ClearSecret = false,
        Options = integration.Options
    };

    /// <summary>
    ///     Figure of a notification channel over the period of the summary: the successful sends when the channel is active, otherwise the
    ///     notifications recorded as "inactive channel" (<c>Inactive</c> true).
    /// </summary>
    public static (int Value, bool Inactive) ChannelFigure(IntegrationDto integration, NotificationChannelCountDto counts) =>
        integration.Configured || counts.Disabled == 0 ? (counts.Sent, false) : (counts.Disabled, true);

    /// <summary>
    ///     "Not sent" of the banner: only the channels without configuration, those whose tile shows this figure (banner = sum of the
    ///     tiles); without the list of integrations, the total of the summary.
    /// </summary>
    public static int DisabledShown(IEnumerable<IntegrationDto>? integrations, NotificationSummaryDto summary) =>
        integrations is null
            ? summary.Disabled
            : integrations.Where(i => Channel(i.Type) is not null && !i.Configured).Sum(i => summary.For(Channel(i.Type)!.Value).Disabled);

    /// <summary>
    ///     Label of the notifications recorded as "inactive channel": "not sent (channel off)", agreeing with the number ("4 not sent
    ///     (channel off)"; "4 inactive channel" could not be understood).
    /// </summary>
    public static string DisabledLabel(int count) => Words.Of(count, Messages.Integrations_Disabled_One, Messages.Integrations_Disabled_Many);

    /// <summary>Guacamole: visible connections and sessions open right now (sum of the active connections).</summary>
    public static (int Connections, int Active) GuacamoleFigures(IEnumerable<GuacamoleConnectionDto> connections)
    {
        var list = connections.ToList();
        return (list.Count, list.Sum(c => Math.Max(0, c.ActiveConnections)));
    }

    /// <summary>Uptime Kuma: probes read and probes down.</summary>
    public static (int Monitors, int Down) UptimeFigures(IEnumerable<UptimeMonitorDto> monitors)
    {
        var list = monitors.ToList();
        return (list.Count, list.Count(m => m.Status == UptimeStatus.Down));
    }

    /// <summary>Host of an address ("odoo.example.local" for "http://odoo.example.local:8090/odoo"); the value as is otherwise.</summary>
    public static string Host(string? value) =>
        Uri.TryCreate(value?.Trim(), UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" ? uri.Host : value?.Trim() ?? "";

    /// <summary>List typed in a text area (recipients, status pages): one value per line, comma or semicolon, without empty ones.</summary>
    public static string[] SplitList(string? value) =>
        (value ?? "").Split(['\n', '\r', ',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>Date of a test or of a change on a card: "11/09/2026 23:32", empty if never.</summary>
    public static string ShortDate(DateTimeOffset? value) => value is { } at ? DisplayFormat.DateMinutes(at) : "";

    /// <summary>Author of a notification: "Automatic" for a send by the background processing (alerts, reminders), otherwise their identifier.</summary>
    public static string Author(string author) => author == SystemAuthor ? Messages.Integration_Author_Automatic : author;

    /// <summary>Author of the sends made by the background processing (technical user of the API).</summary>
    public const string SystemAuthor = "system";
}
