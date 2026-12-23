using System.Text.Json;
using Entities.Localization;

namespace Wilco.Services;

/// <summary>
///     Application name at interface startup, before any sign-in (sign-in page, error page): read once from the API's anonymous
///     <c>/health/live</c> endpoint, retried as long as it does not answer: quickly at first (1 s, then doubling, up to 15 s), so that
///     the sign-in page of a full restart (interface ready before the API) does not keep the default name. After that, each read of the
///     public settings and each save in Settings keep it up to date (<see cref="PublicSettingsState" />).
/// </summary>
internal sealed class AppIdentityLoader(IHttpClientFactory factory, IConfiguration configuration, ILogger<AppIdentityLoader> logger) : BackgroundService
{
    public const string HttpClientName = "identite";

    private static readonly TimeSpan _FirstRetry = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan _Retry = TimeSpan.FromSeconds(15);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // ApiBaseUrl points to "…/api"; the health endpoints are at the server root.
        var live = new Uri(new Uri(ApiBase.Of(configuration) + "/"), "../health/live");
        var delay = _FirstRetry;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var body = await factory.CreateClient(HttpClientName).GetStreamAsync(live, stoppingToken);
                using var json = await JsonDocument.ParseAsync(body, cancellationToken: stoppingToken);
                if (json.RootElement.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String)
                    AppIdentity.Set(name.GetString());
                return;
            }
            // IOException: connection cut while reading the body; it must never stop the interface.
            catch (Exception ex) when (ex is HttpRequestException or JsonException or TaskCanceledException or IOException && !stoppingToken.IsCancellationRequested)
            {
                logger.LogDebug(ex, "Nom de l'application pas encore lu sur l'API, nouvel essai dans {Delay}", delay);
            }

            try
            {
                await Task.Delay(delay, stoppingToken);
                delay = TimeSpan.FromTicks(Math.Min(delay.Ticks * 2, _Retry.Ticks));
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }
}
