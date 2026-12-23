using Entities.Settings;

namespace Wilco.Api.Services;

/// <summary>
///     Background reading of the client checks: all active clients shortly after startup then at the configured interval ("Re-read of
///     client checks"); in between, the reading of a client requested by their page (not read yet) and, at the tracking interval of the
///     client tasks, the end of the checks launched from the application (their client is then read again).
/// </summary>
internal sealed class ClientChecksScheduler(
    IClientChecksService checks,
    ClientChecksStore store,
    ISettingsService settings,
    TimeProvider time,
    ILogger<ClientChecksScheduler> logger) : BackgroundService
{
    /// <summary>Delay before the first reading: lets the application start (and the demo register its clients).</summary>
    private static readonly TimeSpan _StartupDelay = TimeSpan.FromSeconds(20);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var nextFull = time.GetUtcNow() + _StartupDelay;
        while (!stoppingToken.IsCancellationRequested)
        {
            var tick = TimeSpan.FromSeconds(Math.Max(2, settings.GetInteger(ClientsSettings.RunWatchSeconds)));
            using (var wait = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken))
            {
                wait.CancelAfter(tick);
                try
                {
                    // A page that asks for a client has it read without waiting for the end of the delay.
                    while (await store.Requests.WaitToReadAsync(wait.Token))
                    {
                        while (store.Requests.TryRead(out var code))
                            await ServeAsync(code, stoppingToken);
                    }
                }
                catch (OperationCanceledException) when (!stoppingToken.IsCancellationRequested)
                {
                    // End of the wait: tracking pass.
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }

            try
            {
                if (store.Watched.Count > 0)
                    await checks.WatchLaunchedAsync(stoppingToken);
                if (time.GetUtcNow() >= nextFull)
                {
                    var read = await checks.RefreshAllAsync(stoppingToken);
                    logger.LogDebug("Contrôles des clients relus : {Count} client(s)", read);
                    nextFull = time.GetUtcNow() + TimeSpan.FromMinutes(Math.Max(1, settings.GetInteger(ClientChecksSettings.RefreshMinutes)));
                }
            }
            // Timeout exceeded (OperationCanceledException outside shutdown) included: an exception escaping from here would stop the API.
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogError(ex, "Lecture de fond des contrôles des clients en échec");
                nextFull = time.GetUtcNow() + TimeSpan.FromMinutes(1);
            }
        }
    }

    private async Task ServeAsync(string code, CancellationToken ct)
    {
        try
        {
            await checks.RefreshAsync(code, ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Contrôles du client {Client} non lus", code);
        }
        finally
        {
            store.Served(code);
        }
    }
}
