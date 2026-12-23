using Microsoft.Extensions.DependencyInjection.Extensions;
using Wilco.Api.Services;

namespace Wilco.Api.Extensions;

/// <summary>Client management (beta): checks read in the background, VPN reading, DNS resolution.</summary>
internal static class ClientChecksServiceCollectionExtensions
{
    extension(IServiceCollection services)
    {
        /// <summary>Client checks (VPN, services, certificate, firewall, configuration, disks…) and their background reading.</summary>
        public IServiceCollection AddClientChecks()
        {
            services.AddSingleton<ClientCheckTasks>();
            services.AddSingleton<ClientChecksStore>();
            // Reading of the VPN behind an interface: it will be possible to read the tunnels directly on the firewalls.
            services.AddSingleton<IClientVpnReader, SemaphoreVpnReader>();
            services.TryAddSingleton<IHostAddressResolver, HostAddressResolver>();
            // "operator view" page: lock of the client during an operation (running sequences, Semaphore and Proxmox tasks).
            services.AddSingleton<ClientSequenceStore>();
            services.AddSingleton<IClientLocks, ClientLocks>();
            services.AddSingleton<IProbeSourceService, ProbeSourceService>();
            services.AddSingleton<IClientChecksService, ClientChecksService>();
            services.AddHostedService<ClientChecksScheduler>();
            return services;
        }
    }
}
