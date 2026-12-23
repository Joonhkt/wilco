using Wilco.Api.Services;

namespace Wilco.Api.Extensions;

/// <summary>Hardware of a host through its management card (iDRAC, iLO, Redfish, IPMI): Redfish and IPMI clients, firmware steps, service, demo.</summary>
internal static class NodeHardwareServiceCollectionExtensions
{
    extension(IServiceCollection services)
    {
        /// <summary>
        ///     Named HTTP client of the cards (the tests plug it into the fake Redfish; logs cut off: nothing of the request goes there), Redfish
        ///     client and IPMI client (arming veto of the actions), firmware steps (shared with Maintenance), service, demo
        ///     (Wilco:DemoHardware).
        /// </summary>
        public IServiceCollection AddNodeHardwareServices()
        {
            services.AddOptions<HardwareDemoOptions>().BindConfiguration(HardwareDemoOptions.SectionName);
            services.AddHttpClient(RedfishClient.ClientName, (sp, client) =>
                {
                    client.DefaultRequestHeaders.UserAgent.ParseAdd(Entities.Constants.Product.Id);
                    OutboundHttp.Bound(sp, client);
                })
                // Connection guard of the typed addresses (checked again at each connection; without a guard in demo only).
                .ConfigurePrimaryHttpMessageHandler(sp => Wilco.Connecteur.Bmc.RedfishTransport.CreateHandler(sp.GetRequiredService<EndpointUrlRules>().AllowsLocalAddresses))
                .RemoveAllLoggers();
            services.AddSingleton<IIpmiCertificateStore, IpmiCertificateStore>();
            services.AddSingleton<IRedfishClient, RedfishClient>();
            services.AddSingleton<IIpmiClient, IpmiClient>();
            services.AddSingleton<NodeFirmwareSteps>();
            services.AddSingleton<IManagementCardProbe, ManagementCardProbe>();
            services.AddSingleton<INodeReachability, NodeReachability>();
            services.AddSingleton<JobStepScreens>();
            services.AddSingleton<NodeScreenCapture>();
            services.AddSingleton<INodeHardwareService, NodeHardwareService>();
            services.AddSingleton<IDmiMemoryReader, DmiMemoryReader>();
            services.AddSingleton<INodeSpecsService, NodeSpecsService>();
            services.AddSingleton<INodeSpecsCache>(sp => new NodeSpecsCache(sp.GetRequiredService<INodeSpecsService>(), sp.GetRequiredService<ISettingsService>(), sp.GetRequiredService<TimeProvider>()));
            return services;
        }
    }
}
