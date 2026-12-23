using Wilco.Api.Services;

namespace Wilco.Api.Modules.Prometheus;

/// <summary>
///     Prometheus module: optional reading of the fine-grained chart history (<see cref="IPrometheusHistory" />, fallback to Proxmox),
///     token stored in the vault, and <c>/metrics</c> metrics page (<see cref="IMetricsService" />, off by default).
/// </summary>
public sealed class PrometheusModule : IWilcoModule
{
    public static string Name => "Prometheus";

    public static void Register(IServiceCollection services)
    {
        // No redirect: the Prometheus token never goes anywhere but to the configured address; webhook guard on each connection. Timeout: that of the Settings, applied to each call.
        services.AddHttpClient(PrometheusClient.ClientName, (sp, client) =>
        {
            client.Timeout = TimeSpan.FromSeconds(Entities.Settings.PrometheusSettings.TimeoutSeconds.Max ?? 60) + TimeSpan.FromSeconds(10);
            client.DefaultRequestHeaders.UserAgent.ParseAdd(Entities.Constants.Product.Id);
            OutboundHttp.Bound(sp, client);
        }).ConfigurePrimaryHttpMessageHandler(Integrations.WebhookSender.CreateGuardedHandlerWithoutRedirect).RemoveAllLoggers();

        services.AddSingleton<IPrometheusKeyStore, PrometheusKeyStore>();
        services.AddSingleton(sp => new Services.AddressBoundSecret(Entities.Settings.PrometheusSettings.Url, "jeton de Prometheus",
            ct => sp.GetRequiredService<IPrometheusKeyStore>().DeleteAsync(ct)));
        services.AddSingleton<IPrometheusClient, PrometheusClient>();
        services.AddSingleton<IPrometheusHistory, PrometheusHistory>();
        services.AddSingleton<IMetricsService, MetricsService>();
    }
}
