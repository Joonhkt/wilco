using Entities.Settings;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Wilco.Api.Configuration;
using Wilco.Api.Connectors;
using Wilco.Api.Data;
using Wilco.Api.Integrations;
using Wilco.Api.Services;

namespace Wilco.Api.Extensions;

/// <summary>Registration of the integrations (mail, Teams, Odoo), the notifications and the connectors of the Clients space.</summary>
internal static class IntegrationServiceCollectionExtensions
{
    extension(IServiceCollection services)
    {
        /// <summary>
        ///     Settings, transports (SMTP, Teams webhook, Odoo JSON-RPC), notification log, connectors (Semaphore, Guacamole,
        ///     Uptime Kuma), demo.
        /// </summary>
        public IServiceCollection AddIntegrationServices(IConfiguration configuration)
        {
            services.Configure<NotificationOptions>(configuration.GetSection(NotificationOptions.SectionName));
            services.Configure<DemoIntegrationOptions>(configuration.GetSection(DemoIntegrationOptions.SectionName));

            // Named clients: the tests replace their HTTP handler. The fine-grained timeout is that of each channel ("notifications.delai" setting).
            services.AddHttpClient(TeamsNotifier.HttpClientName, ConfigureClient).ConfigurePrimaryHttpMessageHandler(WebhookSender.CreateGuardedHandler);
            // Odoo: same address guard, and never a redirect (the JSON-RPC body carries the username and the API key).
            services.AddHttpClient(OdooTicketService.HttpClientName, ConfigureClient).ConfigurePrimaryHttpMessageHandler(WebhookSender.CreateGuardedHandlerWithoutRedirect);
            // Outgoing webhooks: timeout of each attempt configured ("notifications.webhook.delai").
            services.AddHttpClient(WebhookSender.HttpClientName, ConfigureWebhookClient).ConfigurePrimaryHttpMessageHandler(WebhookSender.CreateGuardedHandler);
            // Personal webhooks (My account, any signed-in person): no internal address at connection, except the allowed hosts (read again at each connection).
            services.AddHttpClient(WebhookSender.PersonalHttpClientName, ConfigureWebhookClient).ConfigurePrimaryHttpMessageHandler(sp =>
            {
                var settings = sp.GetRequiredService<ISettingsService>();
                return WebhookSender.CreatePersonalHandler(() => settings.GetText(NotificationsSettings.PersonalWebhookInternalHosts));
            });

            // Test inbox (Mailpit, MailHog) of the SMTP server: two GET reads, never a redirect, fine-grained timeout configured ("notifications.boite-essai.delai").
            services.AddHttpClient(TestMailboxProbe.HttpClientName, (sp, client) =>
            {
                client.Timeout = TimeSpan.FromSeconds(35);
                OutboundHttp.Bound(sp, client);
            }).ConfigurePrimaryHttpMessageHandler(TestMailboxProbe.CreateHandler);
            services.AddSingleton<ITestMailboxProbe, TestMailboxProbe>();

            services.AddSingleton<IIntegrationStore, IntegrationStore>();
            services.AddSingleton<INotificationLog, NotificationLog>();
            services.AddSingleton<IMailSender, SmtpMailSender>();
            services.AddSingleton<ITeamsNotifier, TeamsNotifier>();
            services.AddSingleton<IOdooTicketService, OdooTicketService>();
            services.AddSingleton<IWebhookStore, WebhookStore>();
            services.AddSingleton<IWebhookSender, WebhookSender>();
            services.AddSingleton<IWebhookService, WebhookService>();
            services.AddSingleton<NotificationDispatcher>();
            services.AddSingleton<INotificationService, NotificationService>();
            // Every notification also in the bell and by mail to whoever chose it.
            services.AddSingleton<BellPosts>();
            services.AddSingleton<IBellPosts>(sp => sp.GetRequiredService<BellPosts>());
            services.AddSingleton<INotificationChoices, NotificationChoices>();
            // My destinations: my Teams (Entra ID) and my webhook; sends to one person.
            services.AddSingleton<NotificationDestinations>();
            services.AddSingleton<INotificationDestinations>(sp => sp.GetRequiredService<NotificationDestinations>());
            services.AddSingleton<IPersonalTargets>(sp => sp.GetRequiredService<NotificationDestinations>());
            services.TryAddSingleton<IHostAddressResolver, HostAddressResolver>();
            services.AddSingleton<PersonalChannels>();
            services.AddSingleton<IPersonalChannels>(sp => sp.GetRequiredService<PersonalChannels>());
            // Settings › Notifications: where each event goes, own thresholds.
            services.AddSingleton<INotificationRulesService, NotificationRulesService>();
            services.AddSingleton<INotificationPendingService, NotificationPendingService>();
            services.AddSingleton<INotificationEvents, NotificationEvents>();
            services.AddSingleton<LocalLoginNotifier>();
            services.AddSingleton<IIntegrationService, IntegrationService>();
            AddConnectors(services);
            return services;
        }
    }

    /// <summary>
    ///     Connectors of the Clients space (singletons, contracts of <c>Connectors/IConnectors.cs</c>) and their named HTTP clients: the
    ///     fine-grained timeout is the clients.connecteurs.delai setting, applied to each call; the tests replace their handler.
    /// </summary>
    private static void AddConnectors(IServiceCollection services)
    {
        services.AddHttpClient(ConnectorHttp.SemaphoreClient, ConfigureConnectorClient).ConfigurePrimaryHttpMessageHandler(ConnectorHandler);
        services.AddHttpClient(ConnectorHttp.UptimeKumaClient, ConfigureConnectorClient).ConfigurePrimaryHttpMessageHandler(ConnectorHandler);
        services.AddHttpClient(ConnectorHttp.GatusClient, ConfigureConnectorClient).ConfigurePrimaryHttpMessageHandler(ConnectorHandler);
        services.AddHttpClient(ConnectorHttp.TerrakubeClient, ConfigureConnectorClient).ConfigurePrimaryHttpMessageHandler(ConnectorHandler);
        // Test button of the application address: recognised certificate or the one this wilco serves, never a redirect, private addresses allowed.
        services.AddHttpClient(Services.PublicAddress.PublicAddressService.HttpClientName, ConfigureConnectorClient)
            .ConfigurePrimaryHttpMessageHandler(ConnectorHttp.CreatePinnedHandler);
        // The Guacamole token goes in a URL parameter: the HTTP client logs (which write the URL) are cut off.
        services.AddHttpClient(ConnectorHttp.GuacamoleClient, ConfigureConnectorClient).ConfigurePrimaryHttpMessageHandler(ConnectorHandler)
            .RemoveAllLoggers();

        services.AddSingleton<ConnectorHttp>();
        services.AddSingleton<SemaphoreClient>();
        services.AddSingleton<GuacamoleClient>();
        services.AddSingleton<UptimeKumaClient>();
        services.AddSingleton<GatusClient>();
        services.AddSingleton<IGatusClient>(sp => sp.GetRequiredService<GatusClient>());
        services.AddSingleton<IConnectorProbe>(sp => sp.GetRequiredService<GatusClient>());
        services.AddSingleton<TerrakubeClient>();
        services.AddSingleton<ITerrakubeClient>(sp => sp.GetRequiredService<TerrakubeClient>());
        services.AddSingleton<IConnectorProbe>(sp => sp.GetRequiredService<TerrakubeClient>());
        services.AddSingleton<ISondesService, SondesService>();
        services.AddSingleton<ISemaphoreClient>(sp => sp.GetRequiredService<SemaphoreClient>());
        services.AddSingleton<IGuacamoleClient>(sp => sp.GetRequiredService<GuacamoleClient>());
        services.AddSingleton<IUptimeKumaClient>(sp => sp.GetRequiredService<UptimeKumaClient>());
        services.AddSingleton<IConnectorProbe>(sp => sp.GetRequiredService<SemaphoreClient>());
        services.AddSingleton<IConnectorProbe>(sp => sp.GetRequiredService<GuacamoleClient>());
        services.AddSingleton<IConnectorProbe>(sp => sp.GetRequiredService<UptimeKumaClient>());
        // Configuration assistants of the Integrations page (read-only).
        services.AddSingleton<ConnectorReadinessService>();
        services.AddSingleton<IConnectorReadiness>(sp => sp.GetRequiredService<ConnectorReadinessService>());
    }

    private static void ConfigureClient(IServiceProvider services, HttpClient client)
    {
        client.Timeout = ChannelClientTimeout;
        client.DefaultRequestHeaders.UserAgent.ParseAdd(Entities.Constants.Product.Id);
        OutboundHttp.Bound(services, client);
    }

    // Connector connections guarded like a webhook, allowed hosts read again at each connection (Settings › Vulnerabilities).
    private static HttpMessageHandler ConnectorHandler(IServiceProvider services)
    {
        var settings = services.GetRequiredService<ISettingsService>();
        return ConnectorHttp.CreateHandler(() => settings.GetText(FaillesSettings.InternalHosts));
    }

    // Safety net beyond the longest adjustable timeout (120 s): each attempt is bounded by the notifications.webhook.delai setting.
    private static void ConfigureWebhookClient(IServiceProvider services, HttpClient client)
    {
        client.Timeout = WebhookClientTimeout;
        client.DefaultRequestHeaders.UserAgent.ParseAdd(Entities.Constants.Product.Id);
        OutboundHttp.Bound(services, client);
    }

    /// <summary>HTTP client timeout of the channels (Teams, Odoo): beyond the longest adjustable "Sending timeout", which bounds each send.</summary>
    internal static TimeSpan ChannelClientTimeout => TimeSpan.FromSeconds((NotificationsSettings.TimeoutSeconds.Max ?? 120) + 10);

    /// <summary>HTTP client timeout of the webhooks: beyond the longest attempt timeout allowed by the setting.</summary>
    internal static TimeSpan WebhookClientTimeout => TimeSpan.FromSeconds((NotificationsSettings.WebhookTimeoutSeconds.Max ?? 120) + 10);

    // Safety net beyond the longest adjustable timeout: each call is bounded by the clients.connecteurs.delai setting.
    private static void ConfigureConnectorClient(IServiceProvider services, HttpClient client)
    {
        client.Timeout = TimeSpan.FromSeconds((ConnectorsSettings.TimeoutSeconds.Max ?? 120) + 10);
        client.DefaultRequestHeaders.UserAgent.ParseAdd(Entities.Constants.Product.Id);
        OutboundHttp.Bound(services, client);
    }
}
