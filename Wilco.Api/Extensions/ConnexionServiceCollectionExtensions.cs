using Wilco.Api.Proxmox;
using Wilco.Api.Services;
using Wilco.Api.Services.Connexion;

namespace Wilco.Api.Extensions;

/// <summary>Sign-in through OpenID Connect and through the directory: methods of Settings › Security, people and linked groups.</summary>
internal static class ConnexionServiceCollectionExtensions
{
    extension(IServiceCollection services)
    {
        public IServiceCollection AddConnexionServices()
        {
            // OpenID provider and Microsoft Graph: addresses checked again at each connection (never the loopback, except in demo). No redirect
            // followed: a 307 would send the form again, secret included, to another address; only the public discovery document follows them.
            foreach (var (name, followRedirects) in new[] { (OidcClient.HttpClientName, false), (OidcClient.DiscoveryClientName, true) })
                services.AddHttpClient(name)
                    .ConfigurePrimaryHttpMessageHandler(sp => Integrations.WebhookSender.CreateEndpointHandler(sp.GetRequiredService<EndpointUrlRules>(), followRedirects));
            services.AddSingleton<SignInMethodStore>();
            services.AddSingleton<ISignInMethodStore>(sp => sp.GetRequiredService<SignInMethodStore>());
            services.AddSingleton<ISignInSecrets>(sp => sp.GetRequiredService<SignInMethodStore>());
            services.AddSingleton<OidcClient>();
            services.AddSingleton<GraphClient>();
            services.AddSingleton<IEntraGroupMembers>(sp => sp.GetRequiredService<GraphClient>());
            services.AddSingleton<IPersonalTeams, GraphPersonalTeams>();
            services.AddSingleton<IDirectoryClient, DirectoryClient>();
            services.AddSingleton<ExternalPeopleService>();
            services.AddSingleton<IExternalPeople>(sp => sp.GetRequiredService<ExternalPeopleService>());
            services.AddSingleton<ExternalPresenceService>();
            services.AddSingleton<IExternalPresence>(sp => sp.GetRequiredService<ExternalPresenceService>());
            services.AddSingleton<ISignInService, SignInService>();
            services.AddSingleton<IDepartedTasks, DepartedTasks>();
            services.AddSingleton<ProxmoxIdentityService>();
            services.AddSingleton<IProxmoxIdentityTrigger>(sp => sp.GetRequiredService<ProxmoxIdentityService>());
            services.AddSingleton<IProxmoxIdentityAdmin>(sp => sp.GetRequiredService<ProxmoxIdentityService>());
            services.AddSingleton<MissingIdentitySignal>();
            services.AddHostedService<ProxmoxIdentityScheduler>();
            // PBS identities: pass after each background Proxmox pass, block of the PBS server page.
            services.AddSingleton<IPbsProvisioningAccessFactory>(sp => (ProxmoxClientFactory)sp.GetRequiredService<IProxmoxClientFactory>());
            services.AddSingleton<IPbsIdentityLinks, PbsIdentityLinks>();
            services.AddSingleton<PbsIdentityService>();
            services.AddSingleton<IPbsIdentityAdmin>(sp => sp.GetRequiredService<PbsIdentityService>());
            services.AddHostedService<PbsIdentityHook>();
            // Linked Entra groups read again in the background: rights given and removed without waiting for the next sign-in.
            services.AddSingleton<LinkedGroupSyncService>();
            services.AddSingleton<ILinkedGroupSync>(sp => sp.GetRequiredService<LinkedGroupSyncService>());
            services.AddHostedService<LinkedGroupSyncScheduler>();
            services.AddSingleton<ILinkedGroupsService, LinkedGroupsService>();
            services.AddSingleton<IBreakGlassService, BreakGlassService>();
            return services;
        }
    }
}
