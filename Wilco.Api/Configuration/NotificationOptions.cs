namespace Wilco.Api.Configuration;

/// <summary>Notification settings ("Notifications" section). Nothing mandatory: without them, the messages go out without a link.</summary>
public sealed class NotificationOptions
{
    public const string SectionName = "Notifications";

    /// <summary>
    ///     Public address of the interface (https://wilco.example.com): base of the links to the object in emails, Teams cards and
    ///     tickets. Empty: the messages go out without a link.
    /// </summary>
    public string? PublicUrl { get; set; }

    // The timeout of a send is the setting "notifications.delai" (in the database).
}

/// <summary>
///     Demo (demo/appsettings.Demo.json): integrations pointing to the fake services, saved at startup if their values are
///     filled in and the type has never been set up ("Integrations:Demo" section). Empty in production.
/// </summary>
public sealed class DemoIntegrationOptions
{
    public const string SectionName = "Integrations:Demo";

    public string SmtpHost { get; set; } = "";

    /// <summary>Text (an empty variable in the compose file must not prevent startup).</summary>
    public string SmtpPort { get; set; } = "";

    public string SmtpFrom { get; set; } = "";

    /// <summary>Mail recipients, comma-separated.</summary>
    public string ItRecipients { get; set; } = "";

    public string TeamsWebhook { get; set; } = "";
    public string OdooUrl { get; set; } = "";
    public string OdooDatabase { get; set; } = "";
    public string OdooLogin { get; set; } = "";
    public string OdooKey { get; set; } = "";

    /// <summary>Semaphore: base URL ("http://fake-services:8090/semaphore"), API token, default project (text, like the port).</summary>
    public string SemaphoreUrl { get; set; } = "";

    public string SemaphoreToken { get; set; } = "";

    /// <summary>Semaphore: address opened by the browser (links of the client page), if the URL is a name internal to Docker.</summary>
    public string SemaphorePublicUrl { get; set; } = "";

    public string SemaphoreProjectId { get; set; } = "";

    /// <summary>Guacamole: URL seen by the API, address opened by the browser (optional), service account and password.</summary>
    public string GuacamoleUrl { get; set; } = "";

    public string GuacamolePublicUrl { get; set; } = "";
    public string GuacamoleUser { get; set; } = "";
    public string GuacamolePassword { get; set; } = "";

    /// <summary>Uptime Kuma: base URL and status pages, comma-separated.</summary>
    public string UptimeKumaUrl { get; set; } = "";

    /// <summary>Gatus: base URL of the API (fake Gatus of the demo).</summary>
    public string GatusUrl { get; set; } = "";

    /// <summary>Fake Terrakube of the demo (reading the OpenTofu states of the clients) and its token.</summary>
    public string TerrakubeUrl { get; set; } = "";

    public string TerrakubeToken { get; set; } = "";

    public string UptimeKumaSlugs { get; set; } = "";

    /// <summary>Uptime Kuma: address opened by the browser (links of the client page), if the URL is a name internal to Docker.</summary>
    public string UptimeKumaPublicUrl { get; set; } = "";
}
