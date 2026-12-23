using Microsoft.Extensions.Options;
using Wilco.Api.Data;
using Wilco.Api.Services;

namespace Wilco.Api.Extensions;

/// <summary>Reverse proxy page: declared proxies (encrypted password), reading of Traefik (API) and HAProxy (SSH), demo.</summary>
internal static class ReverseProxyServiceCollectionExtensions
{
    extension(IServiceCollection services)
    {
        /// <summary>
        ///     Proxies in the database, SSH transport of the HAProxy ones (real, or fake HAProxy of the fake services in demo: Wilco:DemoReverseProxy:ShellUrl),
        ///     reading service (HTTP client of the network boxes, which the tests replace), demo. To be called after AddNetworkAccessServices.
        /// </summary>
        public IServiceCollection AddReverseProxyServices()
        {
            services.AddOptions<ReverseProxyDemoOptions>().BindConfiguration(ReverseProxyDemoOptions.SectionName);
            services.AddSingleton<IReverseProxyStore, ReverseProxyStore>();
            services.AddSingleton<IReverseProxyShell>(sp => string.IsNullOrWhiteSpace(sp.GetRequiredService<IOptions<ReverseProxyDemoOptions>>().Value.ShellUrl)
                ? new SshReverseProxyShell(sp.GetRequiredService<EndpointUrlRules>())
                : ActivatorUtilities.CreateInstance<SimulatedReverseProxyShell>(sp));
            services.AddSingleton<IReverseProxyService, ReverseProxyService>();
            services.AddSingleton<IReverseProxyWriteService, ReverseProxyWriteService>();
            services.AddSingleton<IReverseProxyAccountService, ReverseProxyAccountService>();
            return services;
        }
    }
}
