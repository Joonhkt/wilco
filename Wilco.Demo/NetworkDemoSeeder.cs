using Entities.Models;
using Microsoft.Extensions.Options;
using Wilco.Api.Auth;
using Wilco.Api.Configuration;
using Wilco.Api.Data;

using Wilco.Api.Services;

namespace Wilco.Demo;

/// <summary>
///     Demo (demo/appsettings.Demo.json, Wilco:DemoNetwork section): at first startup, registers the access of the fake firewalls (pfSense
///     REST, Stormshield, strongSwan over SSH), the fake UniFi controller and a few declared tunnels, if nothing is entered yet; creates the
///     wilco SSH key if a demo firewall is read over simulated SSH (Wilco:SimulatedNodeShell), so that it can be read. Inactive if the
///     section is absent.
/// </summary>
internal sealed class NetworkDemoSeeder(
    IOptions<NetworkDemoOptions> options,
    IOptions<WilcoOptions> wilcoOptions,
    INetworkAccessStore access,
    INetworkStore network,
    INodeSshService ssh,
    ILogger<NetworkDemoSeeder> logger) : IHostedService
{
    private const string By = "démo";

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        var demo = options.Value;
        if ((await access.GetFirewallsAsync(cancellationToken)).Count == 0)
        {
            foreach (var firewall in demo.Firewalls.Where(f => !string.IsNullOrWhiteSpace(f.GatewayIp) && !string.IsNullOrWhiteSpace(f.Address)))
            {
                if (!Enum.TryParse<FirewallKind>(firewall.Kind, true, out var kind) || !Enum.TryParse<FirewallAccessMode>(firewall.Mode, true, out var mode))
                {
                    logger.LogWarning("Démo : pare-feu {Name} ignoré (type {Kind} ou mode {Mode} inconnu)", firewall.Name, firewall.Kind, firewall.Mode);
                    continue;
                }

                await access.SaveFirewallAsync(null, new NetworkFirewallRequest
                {
                    Name = firewall.Name, GatewayIp = firewall.GatewayIp, Kind = kind, Mode = mode, Address = firewall.Address, Username = firewall.Username,
                    Secret = firewall.Secret, SkipTlsVerification = false
                }, By, cancellationToken);
                logger.LogInformation("Démo : pare-feu {Name} enregistré ({Kind}, {Mode})", firewall.Name, kind, mode);
            }
        }

        if (!string.IsNullOrWhiteSpace(demo.UnifiUrl) && (await access.GetUnifiAsync(cancellationToken)).Count == 0)
        {
            await access.SaveUnifiAsync(null, new NetworkUnifiRequest { Name = "UniFi Paris", Url = demo.UnifiUrl, Site = demo.UnifiSite, ApiKey = demo.UnifiKey }, By,
                cancellationToken);
            logger.LogInformation("Démo : contrôleur UniFi enregistré ({Url})", demo.UnifiUrl);
        }

        if (demo.Tunnels.Count > 0 && (await network.GetTunnelsAsync(cancellationToken)).Count == 0)
        {
            foreach (var parts in demo.Tunnels.Select(t => t.Split(';', StringSplitOptions.TrimEntries)).Where(p => p.Length == 5))
            {
                await network.SaveTunnelAsync(null, new NetworkTunnelRequest
                {
                    Name = parts[0], EndpointA = parts[1], NetworksA = parts[2], EndpointB = parts[3], NetworksB = parts[4]
                }, By, cancellationToken);
            }
        }

        if (demo.Devices.Count > 0 && (await network.GetDevicesAsync(cancellationToken)).Count == 0)
        {
            foreach (var parts in demo.Devices.Select(d => d.Split(';', StringSplitOptions.TrimEntries)).Where(p => p.Length == 4))
            {
                if (!Enum.TryParse<NetworkDeviceRole>(parts[2], true, out var role))
                    continue;
                await network.SaveDeviceAsync(null, new NetworkDeviceRequest { Name = parts[0], Ip = parts[1], Role = role, Description = parts[3] }, By,
                    cancellationToken);
            }
        }

        // Firewall read over simulated SSH: the wilco key must exist (in real life, the administrator creates it in Integrations).
        if (NeedsWilcoKey(wilcoOptions.Value.SimulatedNodeShell, demo) && !await ssh.IsReadyAsync(cancellationToken))
        {
            await ssh.CreateKeyAsync(AppUser.System, cancellationToken);
            logger.LogInformation("Démo : clé SSH de wilco créée (pare-feu lus en SSH joué)");
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>The demo reads a firewall over simulated SSH (simulated shell and fake service in place): the wilco SSH key must exist.</summary>
    internal static bool NeedsWilcoKey(bool simulatedShell, NetworkDemoOptions demo) =>
        simulatedShell && !string.IsNullOrWhiteSpace(demo.FirewallShellUrl)
                       && demo.Firewalls.Any(f => string.Equals(f.Mode, nameof(FirewallAccessMode.Ssh), StringComparison.OrdinalIgnoreCase));
}
