using Entities.Models;
using Entities.Services;
using Microsoft.Extensions.Options;
using Wilco.Api.Auth;
using Wilco.Api.Configuration;
using Wilco.Api.Data;

using Wilco.Api.Services;

namespace Wilco.Demo;

/// <summary>
///     Demo (demo/appsettings.Demo.json, Wilco:DemoReverseProxy section): at first startup, declares the fake Traefik and the fake HAProxy
///     of the fake services if no proxy is entered yet, and creates the wilco SSH key if a HAProxy is read over simulated SSH. Inactive if the
///     section is absent.
/// </summary>
internal sealed class ReverseProxyDemoSeeder(
    IOptions<ReverseProxyDemoOptions> options,
    IOptions<WilcoOptions> wilcoOptions,
    IReverseProxyStore store,
    INodeSshService ssh,
    ILogger<ReverseProxyDemoSeeder> logger) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        var demo = options.Value;
        if (demo.Proxies.Count == 0 || (await store.GetAllAsync(cancellationToken)).Count > 0)
            return;
        foreach (var proxy in demo.Proxies.Where(p => !string.IsNullOrWhiteSpace(p.Name) && !string.IsNullOrWhiteSpace(p.Address)))
        {
            if (!Enum.TryParse<ReverseProxyKind>(proxy.Kind, true, out var kind))
            {
                logger.LogWarning("Démo : proxy {Name} ignoré (type {Kind} inconnu)", proxy.Name, proxy.Kind);
                continue;
            }

            await store.SaveAsync(null, new ReverseProxyRequest
            {
                Name = proxy.Name, Kind = kind, Address = proxy.Address, Note = proxy.Note,
                Username = kind == ReverseProxyKind.HaProxy ? proxy.Username ?? ReverseProxySites.DefaultUser : proxy.Username,
                ConfigPath = kind == ReverseProxyKind.HaProxy ? ReverseProxySites.DefaultConfigPath : null
            }, "démo", cancellationToken);
            logger.LogInformation("Démo : proxy {Name} déclaré ({Kind})", proxy.Name, kind);
        }

        // HAProxy read over simulated SSH: the wilco key must exist (in real life, the administrator creates it in Integrations).
        if (wilcoOptions.Value.SimulatedNodeShell && !string.IsNullOrWhiteSpace(demo.ShellUrl)
                                             && demo.Proxies.Any(p => string.Equals(p.Kind, nameof(ReverseProxyKind.HaProxy), StringComparison.OrdinalIgnoreCase))
                                             && !await ssh.IsReadyAsync(cancellationToken))
        {
            await ssh.CreateKeyAsync(AppUser.System, cancellationToken);
            logger.LogInformation("Démo : clé SSH de wilco créée (HAProxy lus en SSH joué)");
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
