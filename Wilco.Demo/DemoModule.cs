using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Wilco.Api.Configuration;
using Wilco.Api.Services;

namespace Wilco.Demo;

/// <summary>
///     Entry point of the demo, called by reflection (<c>DemoModuleLoader</c>) when <c>Wilco.Demo.dll</c> is next to the API: fake
///     Docker (Wilco:SimulatedDocker) and demo data generators (<see cref="DemoSeeder"/> and the per-feature <c>*DemoSeeder</c>).
/// </summary>
public static class DemoModule
{
    public static void AddDemo(IServiceCollection services)
    {
        services.AddSingleton<SimulatedDockerShell>();
        services.Replace(ServiceDescriptor.Singleton<IDockerShell>(sp => sp.GetRequiredService<IOptions<WilcoOptions>>().Value.SimulatedDocker
            ? sp.GetRequiredService<SimulatedDockerShell>()
            : ActivatorUtilities.CreateInstance<SshDockerShell>(sp)));
        // Before the API (TryAdd of AddClientChecks): client domains resolved to their public IP, without extra_hosts in the compose.
        services.AddSingleton<IHostAddressResolver, DemoHostAddressResolver>();
        services.AddHostedService<DemoSeeder>();
        services.AddHostedService<DashboardDemoSeeder>();
        services.AddHostedService<ReverseProxyDemoSeeder>();
        services.AddHostedService<HardwareDemoSeeder>();
        services.AddHostedService<DockerDemoSeeder>();
        services.AddHostedService<IntegrationsDemoSeeder>();
        services.AddHostedService<NetworkDemoSeeder>();
        services.AddHostedService<VulnerabilityDemoSeeder>();
        // After the demo people and groups: fake OpenID provider and fake directory configured.
        services.AddHostedService<SignInDemoSeeder>();
    }
}
