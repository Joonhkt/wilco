namespace Wilco.Api.Modules.Grafana;

/// <summary>
///     Grafana module (optional): token in the vault (<see cref="IGrafanaTokenStore" />), four provided dashboards pushed into the
///     "Wilco" folder (<see cref="IGrafanaService" />). Named HTTP client "grafana": never Proxmox, address from the Settings, no redirect followed.
/// </summary>
public sealed class GrafanaModule : IWilcoModule
{
    public static string Name => "Grafana";

    public static void Register(IServiceCollection services)
    {
        services.AddHttpClient(GrafanaClient.HttpClientName, (sp, client) =>
        {
            client.DefaultRequestHeaders.UserAgent.ParseAdd(Entities.Constants.Product.Id);
            client.Timeout = TimeSpan.FromMinutes(3);
            Services.OutboundHttp.Bound(sp, client);
            // Webhook guard on each connection: the token never goes to the loopback, a link-local address or metadata.
        }).ConfigurePrimaryHttpMessageHandler(Integrations.WebhookSender.CreateGuardedHandlerWithoutRedirect).RemoveAllLoggers();
        services.AddSingleton<IGrafanaTokenStore, GrafanaTokenStore>();
        services.AddSingleton(sp => new Services.AddressBoundSecret(Entities.Settings.GrafanaSettings.Url, "jeton de Grafana",
            ct => sp.GetRequiredService<IGrafanaTokenStore>().DeleteAsync(ct)));
        services.AddSingleton<IGrafanaClient, GrafanaClient>();
        services.AddSingleton<IGrafanaService, GrafanaService>();
    }
}
