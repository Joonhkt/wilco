using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Entities.Models;
using Entities.Resources;

namespace Entities.Validation;

/// <summary>
///     Rules of the integrations (mail, Teams, Odoo) and of the connectors of the Clients space (Semaphore, Guacamole, Uptime Kuma),
///     shared by the UI and the API (which always revalidates). Formats are always checked; mandatory fields only
///     for an enabled or tested integration.
/// </summary>
public static partial class IntegrationValidator
{
    public const int MaxItRecipients = 20;
    public const int MaxSecretLength = 2000;
    public const string DefaultOdooModel = "helpdesk.ticket";
    public const string DefaultRequesterEmailField = "partner_email";

    /// <summary>Uptime Kuma status pages read at most.</summary>
    public const int MaxStatusPages = 10;

    /// <summary>Semaphore tasks readable at once: Semaphore returns no more ("/tasks/last").</summary>
    public const int MaxSemaphoreTasks = 200;

    /// <summary>Notification channels, in the order of the Integrations page.</summary>
    public static IReadOnlyList<IntegrationType> NotificationTypes { get; } = [IntegrationType.Smtp, IntegrationType.Teams, IntegrationType.Odoo];

    /// <summary>Connectors of the Clients space, in the order of the Integrations page.</summary>
    public static IReadOnlyList<IntegrationType> ConnectorTypes { get; } = [IntegrationType.Semaphore, IntegrationType.Guacamole, IntegrationType.UptimeKuma, IntegrationType.Gatus, IntegrationType.Terrakube];

    /// <summary>Configurable types, in the order of the Integrations page: the notification channels, then the connectors.</summary>
    public static IReadOnlyList<IntegrationType> Managed { get; } = [.. NotificationTypes, .. ConnectorTypes];

    public static bool IsManaged(IntegrationType type) => Managed.Contains(type);

    public static bool IsConnector(IntegrationType type) => ConnectorTypes.Contains(type);

    /// <summary>Usual SMTP port according to encryption (25, 587 or 465).</summary>
    public static int DefaultSmtpPort(SmtpSecurity security) => security switch
    {
        SmtpSecurity.None => 25,
        SmtpSecurity.Ssl => 465,
        _ => 587
    };

    /// <summary>First error message of the settings of a type, or null.</summary>
    /// <param name="type">Integration type.</param>
    /// <param name="request">Entered values.</param>
    /// <param name="hasStoredSecret">A secret is already saved: an empty secret keeps it (unless <see cref="IntegrationUpsertRequest.ClearSecret" />).</param>
    /// <param name="requireComplete">Require the mandatory fields (enabled integration, or test).</param>
    public static string? Settings(IntegrationType type, IntegrationUpsertRequest request, bool hasStoredSecret, bool requireComplete)
    {
        var hasSecret = !string.IsNullOrWhiteSpace(request.Secret) || (hasStoredSecret && !request.ClearSecret);
        return type switch
        {
            IntegrationType.Smtp => Smtp(request, hasSecret, requireComplete),
            IntegrationType.Teams => Teams(request, hasSecret, requireComplete),
            IntegrationType.Odoo => Odoo(request, hasSecret, requireComplete),
            IntegrationType.Semaphore => Semaphore(request, hasSecret, requireComplete),
            IntegrationType.Guacamole => Guacamole(request, hasSecret, requireComplete),
            IntegrationType.UptimeKuma => UptimeKuma(request, requireComplete),
            IntegrationType.Gatus => Gatus(request, requireComplete),
            IntegrationType.Terrakube => Terrakube(request, hasSecret, requireComplete),
            _ => Messages.Validation_Integration_Unsupported
        };
    }

    /// <summary>
    ///     Secret left empty ("keep the saved one") while its destination changes (<see cref="KeepsDestination" />): refused, as
    ///     for datacenters, firewalls and reverse proxies; a saved secret only goes to the saved address and account.
    ///     Teams (the URL is the secret) and Uptime Kuma (no secret) are not concerned.
    /// </summary>
    public static string? SecretDestination(IntegrationType type, IntegrationUpsertRequest request, IntegrationDto? saved)
    {
        ArgumentNullException.ThrowIfNull(request);
        return saved is { HasSecret: true } && string.IsNullOrWhiteSpace(request.Secret) && !request.ClearSecret
                                             && type is not (IntegrationType.Teams or IntegrationType.UptimeKuma or IntegrationType.Gatus) && !KeepsDestination(type, saved, request)
            ? Messages.Validation_Network_SecretNewDestination
            : null;
    }

    /// <summary>
    ///     Does the input keep the destination of the saved secret: address (case and trailing "/" ignored), port, account, SMTP encryption,
    ///     certificate verification of a connector?
    /// </summary>
    public static bool KeepsDestination(IntegrationType type, IntegrationDto saved, IntegrationUpsertRequest request)
    {
        ArgumentNullException.ThrowIfNull(saved);
        ArgumentNullException.ThrowIfNull(request);
        static string Url(string? value) => (value ?? "").Trim().TrimEnd('/');
        return string.Equals(Url(saved.Url), Url(request.Url), StringComparison.OrdinalIgnoreCase)
               && string.Equals(saved.Username.Trim(), (request.Username ?? "").Trim(), StringComparison.Ordinal)
               && (type != IntegrationType.Smtp || (saved.Port == request.Port && saved.Options.Security == request.Options.Security))
               && (!IsConnector(type) || saved.Options.SkipTlsVerification == request.Options.SkipTlsVerification);
    }

    /// <summary>
    ///     "Address" step of a connector assistant: the service URL must be valid, the rest of the form may be missing (but what
    ///     is entered must be valid too). A notification channel has no "Address" step.
    /// </summary>
    public static string? Address(IntegrationType type, IntegrationUpsertRequest request, bool hasStoredSecret) =>
        !IsConnector(type)
            ? Messages.Validation_Integration_Unsupported
            : Settings(type, request, hasStoredSecret, requireComplete: false) ?? (ServiceUrl(request.Url) ? null : type switch
            {
                IntegrationType.Semaphore => Messages.Validation_Connector_SemaphoreUrl,
                IntegrationType.Guacamole => Messages.Validation_Connector_GuacamoleUrl,
                IntegrationType.Gatus => Messages.Validation_Connector_GatusUrl,
                IntegrationType.Terrakube => Messages.Validation_Connector_TerrakubeUrl,
                _ => Messages.Validation_Connector_UptimeKumaUrl
            });

    /// <summary>Gatus: API address (optional as long as the assistant is not finished), Docker host and path together or neither.</summary>
    private static string? Gatus(IntegrationUpsertRequest request, bool requireComplete)
    {
        if ((requireComplete || !string.IsNullOrWhiteSpace(request.Url)) && !ServiceUrl(request.Url))
            return Messages.Validation_Connector_GatusUrl;
        return GatusLocation(request.Options);
    }

    /// <summary>Location of the wilco.yaml file: none, or Docker host (datacenter and VM) and absolute path in .yaml / .yml.</summary>
    public static string? GatusLocation(IntegrationOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var (dc, path) = (options.GatusDatacenterId, options.GatusConfigPath);
        var any = !string.IsNullOrWhiteSpace(dc) || options.GatusVmId is not null || !string.IsNullOrWhiteSpace(path);
        if (!any)
            return null;
        if (string.IsNullOrWhiteSpace(dc) || options.GatusVmId is null or <= 0 || string.IsNullOrWhiteSpace(path))
            return Messages.Validation_Gatus_Location;
        return ProbeValidator.ConfigPath(path);
    }

    /// <summary>Does the channel have everything it needs to send (activation is checked separately)?</summary>
    public static bool IsComplete(IntegrationType type, string? url, string? username, bool hasSecret, IntegrationOptions options) => type switch
    {
        IntegrationType.Smtp => Host(url) is null && Email(options.FromAddress) is null && (string.IsNullOrEmpty(username) || hasSecret),
        IntegrationType.Teams => hasSecret,
        IntegrationType.Odoo => OdooUrl(url) is null && OdooDatabase(options.Database) is null && !string.IsNullOrWhiteSpace(username) && hasSecret,
        IntegrationType.Semaphore => ServiceUrl(url) && hasSecret,
        IntegrationType.Guacamole => ServiceUrl(url) && !string.IsNullOrWhiteSpace(username) && hasSecret,
        IntegrationType.UptimeKuma => ServiceUrl(url) && options.StatusPages.Count > 0 && StatusPages(options.StatusPages) is null,
        IntegrationType.Gatus => ServiceUrl(url) && GatusLocation(options) is null,
        IntegrationType.Terrakube => ServiceUrl(url) && hasSecret,
        _ => false
    };

    /// <summary>Server: host name or IP address, without scheme or port.</summary>
    public static string? Host(string? value) =>
        value is { Length: > 0 and <= 253 } && value.Trim().Length == value.Length
                                            && Uri.CheckHostName(value) is UriHostNameType.Dns or UriHostNameType.IPv4 or UriHostNameType.IPv6
            ? null
            : Messages.Validation_Integration_Host;

    public static string? Port(int? value) => value is null or >= 1 and <= 65535 ? null : Messages.Validation_Integration_Port;

    /// <summary>ASCII e-mail address (the SMTP dialogue does not use SMTPUTF8).</summary>
    public static string? Email(string? value) =>
        value is { Length: <= 254 } && EmailRegex().IsMatch(value) ? null : Messages.Validation_Integration_Email;

    /// <summary>Mail recipients: valid addresses, <see cref="MaxItRecipients" /> at most.</summary>
    public static string? Recipients(IReadOnlyList<string>? values) =>
        values is null || (values.Count <= MaxItRecipients && values.All(v => Email(v) is null))
            ? null
            : string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.Validation_Integration_Recipients, MaxItRecipients);

    /// <summary>Absolute http(s) URL, without credentials; path and parameters allowed (Teams webhook).</summary>
    public static string? WebhookUrl(string? value) =>
        value is { Length: <= MaxSecretLength } && !value.Any(char.IsWhiteSpace) && IsHttpUrl(value, out _) ? null : Messages.Validation_Integration_Webhook;

    /// <summary>Odoo base URL: http(s), without parameters; a path is allowed (Odoo behind a prefix), not /web or /jsonrpc.</summary>
    public static string? OdooUrl(string? value)
    {
        if (value is not { Length: <= 500 } || !IsHttpUrl(value.Trim(), out var uri) || !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment))
            return Messages.Validation_Integration_OdooUrl;
        var path = uri.AbsolutePath.TrimEnd('/');
        return path.EndsWith("/web", StringComparison.OrdinalIgnoreCase) || path.EndsWith("/jsonrpc", StringComparison.OrdinalIgnoreCase)
            ? Messages.Validation_Integration_OdooUrl
            : null;
    }

    public static string? OdooDatabase(string? value) =>
        value is not null && OdooDatabaseRegex().IsMatch(value) ? null : Messages.Validation_Integration_OdooDatabase;

    public static string? OdooModel(string? value) =>
        value is { Length: <= 64 } && OdooModelRegex().IsMatch(value) ? null : Messages.Validation_Integration_OdooModel;

    public static string? OdooField(string? value) =>
        string.IsNullOrEmpty(value) || OdooFieldRegex().IsMatch(value) ? null : Messages.Validation_Integration_OdooField;

    /// <summary>
    ///     Base URL of a connector (Semaphore, Guacamole, Uptime Kuma): http(s), without credentials, parameters or fragment; a path
    ///     is allowed (service behind a prefix, "https://hôte/guacamole"), but not that of the API ("/api"), added by the application.
    /// </summary>
    public static bool ServiceUrl(string? value)
    {
        if (value is not { Length: > 0 and <= 500 } || value.Contains('#', StringComparison.Ordinal) || !IsHttpUrl(value.Trim(), out var uri)
            || !string.IsNullOrEmpty(uri.Query))
            return false;
        var path = uri.AbsolutePath.TrimEnd('/');
        return !path.EndsWith("/api", StringComparison.OrdinalIgnoreCase) && !path.Contains("/api/", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Uptime Kuma status pages: <see cref="MaxStatusPages" /> identifiers at most, letters, digits and hyphens.</summary>
    public static string? StatusPages(IReadOnlyList<string>? values) =>
        values is null || (values.Count <= MaxStatusPages && values.All(v => v is not null && StatusPageRegex().IsMatch(v)))
            ? null
            : string.Format(CultureInfo.CurrentCulture, Messages.Validation_Connector_StatusPages, MaxStatusPages);

    /// <summary>Entered status pages, cleaned: spaces removed, empty and duplicate ones discarded (list absent: none).</summary>
    public static IReadOnlyList<string> StatusPageList(IEnumerable<string?>? values) =>
        values is null ? [] : values.Where(v => !string.IsNullOrWhiteSpace(v)).Select(v => v!.Trim()).Distinct(StringComparer.Ordinal).ToList();

    /// <summary>Imposed Guacamole data source: an extension name (mysql, postgresql, ldap…), or empty.</summary>
    public static string? GuacamoleDataSource(string? value) =>
        string.IsNullOrEmpty(value) || DataSourceRegex().IsMatch(value) ? null : Messages.Validation_Connector_GuacamoleDataSource;

    /// <summary>Number of Semaphore tasks read: from 1 to <see cref="MaxSemaphoreTasks" />.</summary>
    public static string? SemaphoreTaskLimit(int value) =>
        value is >= 1 and <= MaxSemaphoreTasks ? null : string.Format(CultureInfo.CurrentCulture, Messages.Validation_Connector_TaskLimit, MaxSemaphoreTasks);

    /// <summary>Name of a Semaphore environment: mandatory, 255 characters at most, on one line.</summary>
    public static string? SemaphoreEnvironmentName(string? value) =>
        !string.IsNullOrWhiteSpace(value) && value.Length <= 255 && !value.Any(char.IsControl) ? null : Messages.Validation_Connector_EnvironmentName;

    /// <summary>Extra variables of a Semaphore task or environment: empty, or a JSON object ("{"client_code": "acme"}").</summary>
    public static string? SemaphoreVars(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;
        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.ValueKind == JsonValueKind.Object ? null : Messages.Validation_Connector_Vars;
        }
        catch (JsonException)
        {
            return Messages.Validation_Connector_Vars;
        }
    }

    private static string? Smtp(IntegrationUpsertRequest request, bool hasSecret, bool requireComplete)
    {
        var options = request.Options;
        if ((requireComplete || !string.IsNullOrWhiteSpace(request.Url)) && Host(request.Url) is { } host)
            return host;
        if (Port(request.Port) is { } port)
            return port;
        if (request.Username.Length > 200 || request.Username.Trim().Length != request.Username.Length || request.Username.Any(char.IsControl))
            return Messages.Validation_Integration_Username;
        if (!string.IsNullOrEmpty(request.Secret) && (request.Secret.Length > 200 || request.Secret.Any(char.IsControl)))
            return Messages.Validation_Integration_Password;
        if (request.Username.Length == 0 && !string.IsNullOrWhiteSpace(request.Secret))
            return Messages.Validation_Integration_PasswordWithoutUser;
        if (requireComplete && request.Username.Length > 0 && !hasSecret)
            return Messages.Validation_Integration_PasswordRequired;
        if ((requireComplete || !string.IsNullOrWhiteSpace(options.FromAddress)) && Email(options.FromAddress) is not null)
            return Messages.Validation_Integration_From;
        if (options.FromName is { } name && (name.Length > 100 || name.Any(char.IsControl)))
            return Messages.Validation_Integration_FromName;
        if (!Enum.IsDefined(options.Security))
            return Messages.Validation_Integration_Security;
        return Recipients(options.ItRecipients);
    }

    private static string? Teams(IntegrationUpsertRequest request, bool hasSecret, bool requireComplete)
    {
        if (!string.IsNullOrWhiteSpace(request.Secret) && WebhookUrl(request.Secret.Trim()) is { } url)
            return url;
        return requireComplete && !hasSecret ? Messages.Validation_Integration_WebhookRequired : null;
    }

    private static string? Odoo(IntegrationUpsertRequest request, bool hasSecret, bool requireComplete)
    {
        var options = request.Options;
        if ((requireComplete || !string.IsNullOrWhiteSpace(request.Url)) && OdooUrl(request.Url) is { } url)
            return url;
        if ((requireComplete || !string.IsNullOrWhiteSpace(options.Database)) && OdooDatabase(options.Database) is { } database)
            return database;
        if ((requireComplete && string.IsNullOrWhiteSpace(request.Username)) || request.Username.Length > 200 || request.Username.Any(char.IsControl))
            return Messages.Validation_Integration_OdooLogin;
        if (!string.IsNullOrWhiteSpace(request.Secret) && (request.Secret.Trim().Length > 200 || request.Secret.Trim().Any(char.IsWhiteSpace)))
            return Messages.Validation_Integration_OdooKey;
        if (requireComplete && !hasSecret)
            return Messages.Validation_Integration_OdooKeyRequired;
        if (!string.IsNullOrWhiteSpace(options.Model) && OdooModel(options.Model) is { } model)
            return model;
        if (options.TeamId is <= 0)
            return Messages.Validation_Integration_OdooTeam;
        return OdooField(options.RequesterEmailField);
    }

    private static string? Semaphore(IntegrationUpsertRequest request, bool hasSecret, bool requireComplete)
    {
        if ((requireComplete || !string.IsNullOrWhiteSpace(request.Url)) && !ServiceUrl(request.Url))
            return Messages.Validation_Connector_SemaphoreUrl;
        if (!string.IsNullOrWhiteSpace(request.Secret) && (request.Secret.Trim().Length > 200 || request.Secret.Trim().Any(char.IsWhiteSpace)))
            return Messages.Validation_Connector_SemaphoreToken;
        if (requireComplete && !hasSecret)
            return Messages.Validation_Connector_SemaphoreTokenRequired;
        if (!string.IsNullOrWhiteSpace(request.Options.PublicUrl) && !ServiceUrl(request.Options.PublicUrl))
            return Messages.Validation_Connector_PublicUrl;
        return request.Options.ProjectId is <= 0 ? Messages.Validation_Connector_SemaphoreProject : null;
    }

    /// <summary>Terrakube: API address and token (a team or personal token is long: 4,000 characters at most, without spaces).</summary>
    private static string? Terrakube(IntegrationUpsertRequest request, bool hasSecret, bool requireComplete)
    {
        if ((requireComplete || !string.IsNullOrWhiteSpace(request.Url)) && !ServiceUrl(request.Url))
            return Messages.Validation_Connector_TerrakubeUrl;
        if (!string.IsNullOrWhiteSpace(request.Secret) && (request.Secret.Trim().Length > 4000 || request.Secret.Trim().Any(char.IsWhiteSpace)))
            return Messages.Validation_Connector_TerrakubeToken;
        return requireComplete && !hasSecret ? Messages.Validation_Connector_TerrakubeTokenRequired : null;
    }

    private static string? Guacamole(IntegrationUpsertRequest request, bool hasSecret, bool requireComplete)
    {
        var options = request.Options;
        if ((requireComplete || !string.IsNullOrWhiteSpace(request.Url)) && !ServiceUrl(request.Url))
            return Messages.Validation_Connector_GuacamoleUrl;
        if (!string.IsNullOrWhiteSpace(options.PublicUrl) && !ServiceUrl(options.PublicUrl))
            return Messages.Validation_Connector_GuacamolePublicUrl;
        if ((requireComplete && string.IsNullOrWhiteSpace(request.Username)) || request.Username.Length > 200 || request.Username.Any(char.IsControl))
            return Messages.Validation_Connector_GuacamoleUser;
        if (!string.IsNullOrEmpty(request.Secret) && (request.Secret.Length > 200 || request.Secret.Any(char.IsControl)))
            return Messages.Validation_Connector_GuacamolePassword;
        if (requireComplete && !hasSecret)
            return Messages.Validation_Connector_GuacamolePasswordRequired;
        return GuacamoleDataSource(options.DataSource?.Trim());
    }

    private static string? UptimeKuma(IntegrationUpsertRequest request, bool requireComplete)
    {
        var pages = StatusPageList(request.Options.StatusPages);
        // The address of a status page ("…/status/clients") is not the service URL: its identifier goes in "Status pages".
        if ((requireComplete || !string.IsNullOrWhiteSpace(request.Url))
            && (!ServiceUrl(request.Url) || request.Url.Contains("/status/", StringComparison.OrdinalIgnoreCase)))
            return Messages.Validation_Connector_UptimeKumaUrl;
        if (!string.IsNullOrWhiteSpace(request.Options.PublicUrl) && !ServiceUrl(request.Options.PublicUrl))
            return Messages.Validation_Connector_PublicUrl;
        return StatusPages(pages) is { } invalid
            ? invalid
            : requireComplete && pages.Count == 0
                ? string.Format(CultureInfo.CurrentCulture, Messages.Validation_Connector_StatusPages, MaxStatusPages)
                : null;
    }

    private static bool IsHttpUrl(string value, out Uri uri) =>
        Uri.TryCreate(value, UriKind.Absolute, out uri!) && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp)
                                                        && !string.IsNullOrEmpty(uri.Host) && string.IsNullOrEmpty(uri.UserInfo);

    [GeneratedRegex(@"^[A-Za-z0-9.!#$%&'*+/=?^_`{|}~-]+@[A-Za-z0-9](?:[A-Za-z0-9-]{0,61}[A-Za-z0-9])?(?:\.[A-Za-z0-9](?:[A-Za-z0-9-]{0,61}[A-Za-z0-9])?)+\z",
        RegexOptions.CultureInvariant)]
    private static partial Regex EmailRegex();

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9_.-]{0,62}\\z", RegexOptions.CultureInvariant)]
    private static partial Regex OdooDatabaseRegex();

    [GeneratedRegex(@"^[a-z][a-z0-9_]*(?:\.[a-z0-9_]+)+\z", RegexOptions.CultureInvariant)]
    private static partial Regex OdooModelRegex();

    [GeneratedRegex("^[a-z_][a-z0-9_]{0,62}\\z", RegexOptions.CultureInvariant)]
    private static partial Regex OdooFieldRegex();

    // Identifier of an Uptime Kuma status page ("a-z 0-9 -" in its interface).
    [GeneratedRegex("^[A-Za-z0-9-]{1,64}\\z", RegexOptions.CultureInvariant)]
    private static partial Regex StatusPageRegex();

    [GeneratedRegex("^[A-Za-z0-9_-]{1,64}\\z", RegexOptions.CultureInvariant)]
    private static partial Regex DataSourceRegex();
}
