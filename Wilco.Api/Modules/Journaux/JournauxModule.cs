using Microsoft.Extensions.DependencyInjection.Extensions;
using Wilco.Api.Services;

namespace Wilco.Api.Modules.Journaux;

/// <summary>
///     Logs module: page (<see cref="ILogsService" />), pattern alerts and their background re-reading
///     (<see cref="ILogAlertService" />), kept reads, and the log storage (<see cref="ILogStore" />: nodes from Loki if it is configured, otherwise read at the source).
/// </summary>
public sealed class JournauxModule : IWilcoModule
{
    public static string Name => "Journaux";

    public static void Register(IServiceCollection services)
    {
        services.AddSingleton<ILogAlertService, LogAlertService>();
        // Nodes read from Loki if its address is configured (per-node fallback to direct reading); VMs and containers always at the source.
        services.AddScoped<DirectLogStore>();
        services.AddScoped<ILogStore, LokiLogStore>();
        services.AddSingleton<ILokiCredentialStore, LokiCredentialStore>();
        services.AddSingleton(sp => new Services.AddressBoundSecret(Entities.Settings.LokiSettings.Url, "identifiant de Loki",
            ct => sp.GetRequiredService<ILokiCredentialStore>().DeleteAsync(Auth.AppUser.System, ct)));
        services.AddSingleton<ILokiClient, LokiClient>();
        // Named HTTP client of Loki (never Proxmox): no redirect followed (the authentication header only goes to the configured address);
        // webhook guard on each connection (never the loopback, a link-local address or metadata, DNS rebinding included).
        services.AddHttpClient(LokiClient.HttpClientName, (sp, client) =>
        {
            client.DefaultRequestHeaders.UserAgent.ParseAdd(Entities.Constants.Product.Id);
            // Timeout of each call: that of the Settings (LokiSettings.TimeoutSeconds); the client's one only bounds it.
            client.Timeout = TimeSpan.FromMinutes(2);
        }).ConfigurePrimaryHttpMessageHandler(Integrations.WebhookSender.CreateGuardedHandlerWithoutRedirect).RemoveAllLoggers();
        services.AddScoped<ILogsService, LogsService>();
        services.AddSingleton<LogReadCache>();
        // Steps and expected duration of the read: the same as those of the Load report (the Reports module may be absent).
        services.TryAddSingleton<LoadReportProgressStore>();
        services.TryAddSingleton<LoadReportEtaStore>();
        services.AddHostedService<LogAlertScheduler>();
    }
}
