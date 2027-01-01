using Microsoft.Extensions.DependencyInjection.Extensions;
using Wilco.Api.Services;

namespace Wilco.Api.Extensions;

/// <summary>Docker: hosts connected through SSH, actions, stack files, logs and terminal.</summary>
internal static class DockerServiceCollectionExtensions
{
    extension(IServiceCollection services)
    {
        /// <summary>
        ///     Real SSH transport (the in-memory hosts, Wilco:SimulatedDocker, come from Wilco.Demo: demo and tests); sessions; demo.
        /// </summary>
        public IServiceCollection AddDockerServices()
        {
            services.TryAddSingleton<IDockerShell>(sp => ActivatorUtilities.CreateInstance<SshDockerShell>(sp));
            services.AddSingleton<DockerSessionStore>();
            // Web interface of the published ports: tried over https then http, kept for a few minutes.
            services.AddSingleton<DockerWebProbe>();
            services.AddSingleton(OwnContainer.Read());
            services.AddSingleton<IDockerService, DockerService>();
            // compose.yaml read at an address: never an address that only targets wilco (loopback, link-local), nor the unlisted private
            // network, redirects included.
            services.AddSingleton<IComposeNetwork, ComposeNetwork>();
            services.AddHttpClient(DockerService.ComposeClient).ConfigurePrimaryHttpMessageHandler(sp =>
                DockerService.ComposeHandler(sp.GetRequiredService<ISettingsService>(), sp.GetRequiredService<IComposeNetwork>()));
            services.AddHostedService<DockerScheduler>();
            return services;
        }
    }
}
