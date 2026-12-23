using Microsoft.Extensions.Options;
using Wilco.Api.Data;
using Wilco.Api.Services;

namespace Wilco.Api.Extensions;

/// <summary>Network report: accesses of the firewalls (IPsec tunnels) and UniFi controllers, read read-only.</summary>
internal static class NetworkAccessServiceCollectionExtensions
{
    extension(IServiceCollection services)
    {
        /// <summary>
        ///     Accesses in the database (secrets encrypted), HTTP client of the boxes (the tests replace its handler), SSH transport (real, or fake
        ///     firewalls of the fake services in demo: Wilco:DemoNetwork:FirewallShellUrl), tunnel and UniFi readers, demo.
        /// </summary>
        public IServiceCollection AddNetworkAccessServices()
        {
            services.AddOptions<NetworkDemoOptions>().BindConfiguration(NetworkDemoOptions.SectionName);
            // A Stormshield session goes in the address of the commands: the HTTP client logs (which write the URL) are cut off.
            AddClient(NetworkApplianceHttp.ClientName, NetworkApplianceHttp.CreateHandler);
            AddClient(NetworkApplianceHttp.GuardedClientName, () => NetworkApplianceHttp.CreateGuardedHandler(false));
            AddClient(NetworkApplianceHttp.GuardedInsecureClientName, () => NetworkApplianceHttp.CreateGuardedHandler(true));
            services.AddSingleton<NetworkApplianceHttp>();
            services.AddSingleton<INetworkAccessStore, NetworkAccessStore>();
            services.AddSingleton<IFirewallShell>(sp => string.IsNullOrWhiteSpace(sp.GetRequiredService<IOptions<NetworkDemoOptions>>().Value.FirewallShellUrl)
                ? new SshFirewallShell()
                : ActivatorUtilities.CreateInstance<SimulatedFirewallShell>(sp));
            services.AddSingleton<IFirewallTunnelReader, FirewallTunnelService>();
            services.AddSingleton<IUnifiReader, UnifiService>();
            services.AddSingleton<INetworkAccessService, NetworkAccessService>();
            return services;

            void AddClient(string name, Func<HttpMessageHandler> handler) =>
                services.AddHttpClient(name, (sp, client) =>
                    {
                        client.DefaultRequestHeaders.UserAgent.ParseAdd(Entities.Constants.Product.Id);
                        OutboundHttp.Bound(sp, client);
                    })
                    .ConfigurePrimaryHttpMessageHandler(handler)
                    .RemoveAllLoggers();
        }
    }
}
