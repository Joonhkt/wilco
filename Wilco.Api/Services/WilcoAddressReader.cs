using Entities.Services;
using Entities.Settings;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;

namespace Wilco.Api.Services;

/// <summary>Address of the server hosting wilco (links): forced in the Settings, otherwise read in the background on a node with the SSH
/// key.</summary>
internal interface IWilcoAddress
{
    /// <summary>Address shown under "wilco": the forced one, otherwise the last one read; null: none (nothing is shown).</summary>
    string? Current { get; }

    /// <summary>Reads "client-ip" on the first node reached whose script is recent enough; keeps the last address read.</summary>
    Task RefreshAsync(CancellationToken ct);
}

/// <summary>
///     "client-ip" (read: neither arming nor audit) on the nodes reached with the key whose script knows the command, one after the other
///     until a valid answer. No up-to-date node, no key: nothing is read or reported (the key's card already offers to update the
///     script); the previously read address stays kept in memory.
/// </summary>
internal sealed class WilcoAddressReader(
    NodeSshService ssh,
    IDatacenterRepository datacenters,
    IAccessContext access,
    ISettingsService settings,
    ILogger<WilcoAddressReader> logger) : IWilcoAddress
{
    private volatile string? _Read;

    public string? Current => WilcoAddressRules.Choose(settings.GetText(ServicesSettings.LinksWilcoAddress), _Read);

    public async Task RefreshAsync(CancellationToken ct)
    {
        // Address forced in the Settings: nothing to read.
        if (WilcoAddressRules.Normalize(settings.GetText(ServicesSettings.LinksWilcoAddress)) is not null || !await ssh.IsReadyAsync(ct))
            return;
        using var unrestricted = access.Unrestricted();
        var since = NodeSshRules.MinVersion(NodeSshCommand.ClientIp);
        foreach (var datacenter in (await datacenters.GetAllAsync(ct)).OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase))
        {
            var joined = await ssh.JoinedAsync(datacenter.Id, ct);
            foreach (var node in joined.Where(j => j.Value >= since).Select(j => j.Key).Order(StringComparer.Ordinal))
            {
                try
                {
                    var run = await ssh.RunAsync(datacenter, node, NodeSshCommand.ClientIp, AppUser.System, _ => Task.CompletedTask, ct);
                    if (run.Success && WilcoAddressRules.ParseClientIp(run.Output) is { } address)
                    {
                        if (address != _Read)
                            logger.LogInformation("Adresse de l'application lue sur {Node} ({Datacenter}) : {Address}", node, datacenter.Name, address);
                        _Read = address;
                        return;
                    }
                }
                catch (ApiException ex)
                {
                    logger.LogDebug("Adresse de l'application non lue sur {Node} ({Datacenter}) : {Message}", node, datacenter.Name, ex.Message);
                }
            }
        }
    }
}

/// <summary>Background reading of wilco's address: one minute after startup, then at the Settings interval (0: never).</summary>
internal sealed class WilcoAddressScheduler(IWilcoAddress reader, ISettingsService settings, TimeProvider time, ILogger<WilcoAddressScheduler> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            var next = time.GetUtcNow();
            while (!stoppingToken.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromMinutes(1), time, stoppingToken);
                var minutes = settings.GetInteger(ServicesSettings.LinksWilcoMinutes);
                if (minutes <= 0 || time.GetUtcNow() < next)
                    continue;
                try
                {
                    await reader.RefreshAsync(stoppingToken);
                }
                // An exception escaping from here would stop the API: new attempt at the next interval.
                catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
                {
                    logger.LogError(ex, "Liens : lecture de l'adresse de l'application en échec");
                }

                next = time.GetUtcNow() + TimeSpan.FromMinutes(minutes);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // API shutdown.
        }
    }
}
