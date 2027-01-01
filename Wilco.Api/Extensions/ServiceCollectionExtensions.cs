using Entities.Settings;
using Microsoft.Extensions.Options;
using Wilco.Connecteur.Zone.Passkeys;
﻿using Entities.Interfaces;
using Wilco.Connecteur.Proxmox;
using Entities.Services;
using Microsoft.AspNetCore.SignalR;
using Wilco.Api.Auth;
using Wilco.Api.Configuration;
using Wilco.Api.Data;
using Wilco.Api.LinkedModules;
using Wilco.Api.Modules;
using Wilco.Api.Modules.Journaux;
using Wilco.Api.Modules.Rapports;
using Wilco.Api.Portail;
using Wilco.Api.Proxmox;
using Wilco.Api.Services;

namespace Wilco.Api.Extensions;

/// <summary>Service registration, one group per domain.</summary>
internal static class ServiceCollectionExtensions
{
    extension(IServiceCollection services)
    {
        /// <summary>Configuration, chiffrement, utilisateur courant, horloge.</summary>
        public IServiceCollection AddCoreServices(IConfiguration configuration)
        {
            services.Configure<WilcoOptions>(configuration.GetSection(WilcoOptions.SectionName));
            services.Configure<AuthenticationModeOptions>(configuration.GetSection(AuthenticationModeOptions.SectionName));
            services.AddSingleton(TimeProvider.System);
            services.AddSingleton<IEncryptionService, EncryptionService>();
            // Context of a finished request (returned to the server) never served to a job started by it: read as "no request".
            services.AddSingleton<IHttpContextAccessor, LiveHttpContextAccessor>();
            services.AddSingleton<ICurrentUserAccessor, CurrentUserAccessor>();
            return services;
        }

        /// <summary>PostgreSQL persistence (access points, audit, evacuations, job history), migrations applied at startup.</summary>
        public IServiceCollection AddStorageServices(IConfiguration configuration)
        {
            // Separate accounts: the application and the audit each have their own account; the owner only serves migrations and the database.
            var accounts = DatabaseAccounts.FromConfiguration(configuration);
            services.AddSingleton(accounts);
            // One connection always open: a core that starts sees this one, even idle (CoreLock).
            var app = new Npgsql.NpgsqlConnectionStringBuilder(accounts.App) { MinPoolSize = 1 }.ConnectionString;
            services.AddPooledDbContextFactory<WilcoDbContext>(options => WilcoDbContextOptions.Configure(options, app));
            services.AddPooledDbContextFactory<AuditDbContext>(options => AuditDbContext.Configure(options, accounts.Audit));
            services.AddSingleton<DatabaseInitializer>();
            services.AddSingleton<CoreLock>();
            services.AddHostedService(sp => sp.GetRequiredService<CoreLock>());
            // Vault of the zone secrets: in the connector volume, key outside the core database.
            services.AddSingleton<Wilco.Connecteur.Coffre.ICoffreSecrets>(sp => new Wilco.Connecteur.Coffre.CoffreFichier(
                sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<WilcoOptions>>().Value.VaultPath,
                sp.GetRequiredService<ILoggerFactory>().CreateLogger<Wilco.Connecteur.Coffre.CoffreFichier>()));
            services.AddSingleton<CoffreTransfert>();
            services.AddSingleton<ICoffreSecours, CoffreSecoursService>();
            services.AddHostedService<CoffreSecoursGardien>();
            services.AddSingleton<SecretsIntegrations>();
            services.AddSingleton<IDatacenterRepository, DatacenterRepository>();
            services.AddSingleton<IPbsServerRepository, PbsServerRepository>();
            services.AddSingleton<IEndpointResolver, EndpointResolver>();
            services.AddSingleton<IEvacuationRepository, EvacuationRepository>();
            services.AddSingleton<IMaintenanceShutdownStore, MaintenanceShutdownStore>();
            services.AddSingleton<IGuestStopStore, GuestStopStore>();
            services.AddSingleton<ISignOutStore, SignOutStore>();
            services.AddSingleton<IHaPutBackStore, HaPutBackStore>();
            services.AddSingleton<IQemuDiskAwayStore, QemuDiskAwayStore>();
            services.AddSingleton<IRamReclaimInflationStore, RamReclaimInflationStore>();
            services.AddSingleton<IPasskeyJobScopeStore, PasskeyJobScopeStore>();
            services.AddSingleton<IPasskeyRemoteRevocationStore, PasskeyRemoteRevocationStore>();
            services.AddSingleton<IModuleStore, ModuleStore>();
            services.AddHostedService<HaPutBackResume>();
            services.AddSingleton<IGuestServicePortRepository, GuestServicePortRepository>();
            services.AddSingleton<IGuestLinkRepository, GuestLinkRepository>();
            services.AddSingleton<ICloudInitKeyService, CloudInitKeyService>();
            // HMAC key and heads of the audit chain: in the vault, outside the database.
            services.AddSingleton(sp => AuditChainVault.ChargerOuCreer(sp.GetService<Wilco.Connecteur.Coffre.ICoffreSecrets>()));
            services.AddHostedService<AuditHeadKeeper>();
            services.AddSingleton<IAuditRepository, AuditRepository>();
            services.AddSingleton<AuditReadThrottle>();
            services.AddSingleton<IAuditService, AuditService>();
            services.AddSingleton<RefusalAuditThrottle>();
            services.AddSingleton<ViewAsAuditThrottle>();
            services.AddSingleton<Microsoft.AspNetCore.Authorization.IAuthorizationMiddlewareResultHandler, ApiAuthorizationResultHandler>();
            services.AddSingleton<ProductionPasskeyGuard>();
            services.AddSingleton<ISettingsService, SettingsService>();
            services.AddSingleton<Wilco.Connecteur.IConnecteurSettings>(sp => sp.GetRequiredService<ISettingsService>());
            services.AddHostedService<SettingsLoader>();
            services.AddHostedService<SettingsChangeBroadcaster>();
            services.AddSingleton<IJobRepository, JobRepository>();
            services.AddMemoryCache();
            // AI: "Explain" an alert (Claude API, key encrypted in the database or ANTHROPIC_API_KEY; simulated answers in demo without a key).
            services.AddSingleton<ICephRestartLog, CephRestartLog>();
            services.AddSingleton<IAiKeyStore, AiKeyStore>();
            services.AddSingleton<IAiClient, AnthropicAiClient>();
            services.AddSingleton<IAiKnownNames, AiKnownNames>();
            services.AddSingleton<IAiConversationStore, AiConversationStore>();
            services.AddSingleton<IAiExplainService, AiExplainService>();
            services.AddSingleton<IAiCommandService, AiCommandService>();
            // Permissions: roles (built-in ones created at startup), effective rights, function checked against the scope of each action.
            services.AddSingleton<IRoleCatalog, RoleCatalog>();
            services.AddHostedService<RolesSeeder>();
            services.AddSingleton<FunctionGuard>();
            services.AddSingleton<QueuedRight>();
            services.AddSingleton<FunctionFilter>();
            services.Configure<Microsoft.AspNetCore.Mvc.MvcOptions>(options => options.Filters.AddService<FunctionFilter>());
            // Audit that cannot be written: every action that writes is refused, except disarming, revoking and signing out.
            services.AddSingleton<AuditWritableFilter>();
            services.Configure<Microsoft.AspNetCore.Mvc.MvcOptions>(options => options.Filters.AddService<AuditWritableFilter>());
            // Rights of a restricted API token: before any other check.
            services.AddSingleton<ApiTokenScopeFilter>();
            services.Configure<Microsoft.AspNetCore.Mvc.MvcOptions>(options =>
                options.Filters.Insert(0, new Microsoft.AspNetCore.Mvc.ServiceFilterAttribute(typeof(ApiTokenScopeFilter))));
            services.AddSingleton<IAccessResolver, AccessResolver>();
            services.AddSingleton<AdminAlertService>();
            services.AddSingleton<AccessRequestCodes>();
            services.AddSingleton<IRightsService, RightsService>();
            // Access requests: a linked group that would make an arriving person admin waits for another admin.
            services.AddSingleton<IAccessRequests>(sp => (RightsService)sp.GetRequiredService<IRightsService>());
            // "What … is entitled to" and suggestions of the assistant: object groups read from the database.
            services.AddSingleton<IObjectGroupSource, ObjectGroupSource>();
            services.AddSingleton<IAccessExplainService, AccessExplainService>();
            // Object groups (Permissions › Objects) and inventory objects for their picker.
            services.AddSingleton<IObjectInventory, ObjectInventory>();
            services.AddSingleton<IObjectGroupService, ObjectGroupService>();
            services.AddSingleton<PoolChangeWatcher>();
            // "New administrator": admin role received, logged and notified (Permissions, re-reading of Entra groups, sign-in).
            services.AddSingleton<IAdminGrantNotifier, AdminGrantNotifier>();
            services.AddSingleton<IAccountService, AccountService>();
            // Verification code of the address (My account): by mail; another means gets added here.
            services.AddSingleton<IVerificationCodeSender, MailVerificationCodeSender>();
            services.AddSingleton<IAccessContext, AccessContext>();
            services.AddSingleton<Microsoft.AspNetCore.Authentication.IClaimsTransformation, WilcoClaimsTransformation>();
            // Demo: package data imported into an empty database (demo image), then the demo code if present (Wilco.Demo).
            services.AddHostedService<DemoPackageLoader>();
            DemoModuleLoader.AddDemoModule(services);
            // Demo "with login page": fake OpenID provider and fake directory configured, after the people and groups of the demo.
            services.AddOptions<SignInDemoOptions>().BindConfiguration(SignInDemoOptions.SectionName);
            return services;
        }

        /// <summary>Proxmox access: clients per datacenter, arming, inventory, operations, tasks.</summary>
        public IServiceCollection AddProxmoxServices()
        {
            services.AddProxmoxAccessServices();
            services.AddInfraOperationServices();
            services.AddPersonServices();
            services.AddGuestServices();
            services.AddLaboServices();
            services.AddClientsServices();
            services.AddTaskServices();
            return services;
        }

        /// <summary>Proxmox access: clients, arming, inventory, datacenters and PBS.</summary>
        private IServiceCollection AddProxmoxAccessServices()
        {
            // Registered Proxmox and PBS clients: the guard of the typed addresses at each connection (without a guard in demo only).
            services.AddSingleton<IProxmoxHttpHandlerFactory>(sp => new ProxmoxHttpHandlerFactory(sp.GetRequiredService<Wilco.Connecteur.IConnecteurSettings>(),
                sp.GetRequiredService<EndpointUrlRules>().ConnectGuard));
            // Passkeys: signed scopes in the connector memory, 2 min challenges, public keys in the data folder;
            // simulated passkey on the demo only (development authentication), never in production.
            services.AddSingleton<RegistrePortees>();
            services.AddSingleton<DefisPasskey>();
            services.AddSingleton<IStockPasskeys>(sp =>
                new StockPasskeysFichier(Path.Combine(Path.GetFullPath(sp.GetRequiredService<IOptions<WilcoOptions>>().Value.DataDirectory), "passkeys.json")));
            services.AddSingleton<IVerificateurPasskey>(sp =>
                sp.GetRequiredService<IConfiguration>().GetSection(AuthenticationModeOptions.SectionName).Get<AuthenticationModeOptions>() is { IsDev: true }
                    ? new VerificateurSimule()
                    : new VerificateurFido2(() => sp.GetRequiredService<ISettingsService>().GetText(ZoneSettings.PasskeyOrigin),
                        sp.GetRequiredService<ILoggerFactory>().CreateLogger<VerificateurFido2>()));
            // Executions of the job scopes counted on the connector side (data folder), never from the core's count.
            services.AddSingleton<ICompteurPortees>(sp => new CompteurPorteesFichier(
                Path.Combine(Path.GetFullPath(sp.GetRequiredService<IOptions<WilcoOptions>>().Value.DataDirectory), "portees-jobs.json"),
                sp.GetRequiredService<TimeProvider>()));
            services.AddSingleton(sp => new ServicePasskeys("local", sp.GetRequiredService<IStockPasskeys>(), sp.GetRequiredService<IVerificateurPasskey>(),
                sp.GetRequiredService<DefisPasskey>(), sp.GetRequiredService<RegistrePortees>(), sp.GetRequiredService<TimeProvider>(),
                sp.GetRequiredService<ILoggerFactory>().CreateLogger<ServicePasskeys>(), sp.GetRequiredService<ICompteurPortees>()));
            services.AddSingleton<IPasskeyService, PasskeyService>();
            services.AddSingleton<IPasskeyTokenScopes, PasskeyTokenScopes>();
            services.AddSingleton<IArmingService, ArmingService>();
            services.AddSingleton<SignedChanges>();
            services.AddSingleton<ModulePasskeys>();
            services.AddSingleton<ModulePlaces>();
            services.AddSingleton<TakeBackCommand>();
            services.AddSingleton<PlaceClasses>();
            services.AddSingleton<RecordKeepers>();
            services.AddSingleton<ArmingProofs>();
            services.AddHostedService(sp => sp.GetRequiredService<ArmingProofs>());
            services.AddSingleton<ModuleService>();
            services.AddSingleton<ModuleOrders>();
            services.AddSingleton<DockerModules>();
            services.AddSingleton<DockerWorkOutput>();
            services.AddSingleton<PbsModules>();
            services.AddSingleton<ProxyModules>();
            services.AddSingleton<ModuleServers>();
            services.AddSingleton<PlaceTrials>();
            services.AddSingleton<PlaceLinks>();
            services.AddSingleton<ProductServers>();
            services.AddSingleton<FirstConnectorLink>();
            services.AddSingleton<FirstLinksRefused>();
            services.AddHostedService<FirstLinks>();
            services.AddHostedService<PasskeysToModules>();
            services.AddSingleton<PasskeyJobRevocations>();
            services.AddHostedService(sp => sp.GetRequiredService<PasskeyJobRevocations>());
            services.AddHostedService<KeyApprovalRevocations>();
            // Arming requested by an API token, approved through a link: grants read by the veto, due requests lapsed in the background.
            services.AddSingleton<ITokenArmingGrants, TokenArmingGrants>();
            services.AddSingleton<TokenArmingService>();
            services.AddSingleton<ITokenArmingService>(sp => sp.GetRequiredService<TokenArmingService>());
            services.AddHostedService<TokenArmingExpiry>();
            // Key mandates: read by the veto (token grants) and the MCP server; lapse and reminder in the background.
            services.AddSingleton<IApiTokenMandates, ApiTokenMandateService>();
            services.AddHostedService<ApiTokenMandateWatch>();
            services.AddSingleton<IProxmoxClientFactory, ProxmoxClientFactory>();
            services.AddSingleton<Wilco.Api.Services.Connexion.IProvisioningAccessFactory>(sp => (ProxmoxClientFactory)sp.GetRequiredService<IProxmoxClientFactory>());
            services.AddSingleton<IInventoryService, InventoryService>();
            // Read-ahead of the next click (performance): kept readings, bounds per datacenter, service per request (scope).
            services.AddSingleton<Wilco.Api.Services.Prefetch.PrefetchStore>();
            services.AddSingleton<Wilco.Api.Services.Prefetch.PrefetchGates>();
            services.AddScoped<Wilco.Api.Services.Prefetch.IPrefetchService, Wilco.Api.Services.Prefetch.PrefetchService>();
            // Duration of each request in the log and summary per route (measurement in production).
            services.AddSingleton<Wilco.Api.Diagnostics.RequestTimings>();
            services.AddHostedService<Wilco.Api.Diagnostics.RequestTimingSummary>();
            // Pause watch: delay of a timer, garbage collector and threads in the log.
            services.AddHostedService<Wilco.Api.Diagnostics.PauseSampler>();
            // Since when each node has been seen offline ("Remove from the cluster…" window), from the inventory readings.
            services.AddSingleton<NodeDownClock>();
            // Inventory: list checked again in the background, the page only told if it changes (or at the figures interval).
            services.AddHostedService<InventoryScheduler>();
            // Client portal: the core pushes the filtered view and checks the requests again; inactive without Portail:Adresse.
            services.AddSingleton<IExecuteurGestesPortail, Wilco.Api.Portail.ExecuteurGestesPortail>();
            // Client directory of the portal (Entra External ID): created by wilco; operator tokens in the memory of this service only.
            services.AddHttpClient(Wilco.Api.Portail.Annuaire.ClientDirectoryProvisioner.HttpClientName, c =>
            {
                c.Timeout = TimeSpan.FromSeconds(60);
                c.DefaultRequestHeaders.UserAgent.ParseAdd(Entities.Constants.Product.Id);
            });
            // Groups of the client directory linked to a client or a partner (Permissions › Linked groups): pushed to the portal.
            services.AddSingleton<Wilco.Api.Portail.Annuaire.IClientDirectoryGroups, Wilco.Api.Portail.Annuaire.ClientDirectoryGroups>();
            services.AddSingleton<Wilco.Api.Portail.Annuaire.IClientDirectoryProvisioner, Wilco.Api.Portail.Annuaire.ClientDirectoryProvisioner>();
            // Portal account of a client ("client-<nom>" group): Graph actions with the directory operator's token.
            services.AddSingleton<Wilco.Api.Portail.Annuaire.IClientDirectoryToken>(sp =>
                (Wilco.Api.Portail.Annuaire.ClientDirectoryProvisioner)sp.GetRequiredService<Wilco.Api.Portail.Annuaire.IClientDirectoryProvisioner>());
            services.AddSingleton<Wilco.Api.Portail.Annuaire.IClientDirectoryGraph, Wilco.Api.Portail.Annuaire.ClientDirectoryGraph>();
            services.AddSingleton<Wilco.Api.Portail.Annuaire.IClientPortalAccounts, Wilco.Api.Portail.Annuaire.ClientPortalAccounts>();
            // Entra ID sign-in of the team (Integrations): application created by wilco; operator token in the memory of this service only.
            services.AddSingleton<Wilco.Api.Services.Connexion.IEntraTransport>(sp => sp.GetRequiredService<Wilco.Api.Services.Connexion.GraphClient>());
            services.AddSingleton<Wilco.Api.Services.Connexion.IEntraAppStateStore, Wilco.Api.Services.Connexion.EntraAppStateStore>();
            services.AddSingleton<Wilco.Api.Services.Connexion.IEntraAppProvisioner, Wilco.Api.Services.Connexion.EntraAppProvisioner>();
            services.AddSingleton<Wilco.Api.Services.Connexion.IEntraAppDisconnect, Wilco.Api.Services.Connexion.EntraAppDisconnect>();
            services.AddSingleton<Wilco.Api.Services.Connexion.ITeamsAppService, Wilco.Api.Services.Connexion.TeamsAppService>();
            services.AddSingleton<Wilco.Api.Portail.CoeurSync>();
            services.AddSingleton<Wilco.Api.Portail.EtatLienPortail>();
            // wilco status: hub connections counted, measurements gathered for the page and Health.
            services.AddSingleton<Wilco.Api.Hubs.ConnexionsActives>();
            services.AddSingleton<IEtatWilcoService, EtatWilcoService>();
            // Application address: setting, otherwise PUBLIC_URL; the only reading for every {app}.
            services.AddSingleton<Services.PublicAddress.IPublicAddress, Services.PublicAddress.PublicAddressReader>();
            services.AddSingleton<Services.PublicAddress.IPublicAddressService, Services.PublicAddress.PublicAddressService>();
            // Link certificates: issued by the internal CA before the link opens (registered just before it, started before it).
            services.AddSingleton(sp => Wilco.Api.Portail.OptionsPkiPortail.Lire(sp.GetRequiredService<IConfiguration>()));
            services.AddHostedService<Wilco.Api.Portail.ServicePkiLienPortail>();
            services.AddSingleton<Wilco.Api.Portail.IThemePortailSource, Wilco.Api.Portail.ThemePortailSource>();
            services.AddHostedService<Wilco.Api.Portail.SynchroPortail>();
            // Maxima ("max 24 h"): Proxmox histories read again in the background, at startup then at the configured interval; the inventory reads them from memory.
            services.AddSingleton<UsagePeakCache>();
            services.AddSingleton<Proxmox.GuestCreationCache>();
            services.AddSingleton<BackupListCache>();
            services.AddSingleton<UsagePeakRefresher>();
            services.AddHostedService(sp => sp.GetRequiredService<UsagePeakRefresher>());
            // Pending config changes (at the next reboot): read again in the background for the inventory, the page reads again when opened.
            services.AddSingleton<PendingConfigStore>();
            services.AddHostedService<PendingConfigWatcher>();
            // Ended VMs (number taken by a new VM): what wilco kept per number is forgotten by each keeper.
            services.AddSingleton<GuestLives>();
            services.AddSingleton<IGuestStateKeeper>(sp => sp.GetRequiredService<UsagePeakCache>());
            services.AddSingleton<IGuestStateKeeper>(sp => sp.GetRequiredService<Proxmox.GuestCreationCache>());
            services.AddSingleton<IGuestStateKeeper>(sp => sp.GetRequiredService<PendingConfigStore>());
            // Addresses of the VM page: those read for the former VM of the number are not served to the new one.
            services.AddSingleton(sp => sp.GetRequiredService<IGuestOperationsService>() as IGuestStateKeeper ?? GuestLives.Nothing);
            services.AddSingleton(sp => sp.GetRequiredService<IGuestSoftwareStore>() as IGuestStateKeeper ?? GuestLives.Nothing);
            services.AddSingleton(sp => sp.GetRequiredService<IGuestPackageStore>() as IGuestStateKeeper ?? GuestLives.Nothing);
            services.AddSingleton<IGuestStateKeeper>(sp => sp.GetRequiredService<IFirewallProfileStore>());
            // Environment and role, open vulnerabilities, service ports, Docker connection, compose and images of the former VM of the number.
            services.AddSingleton<IGuestStateKeeper, GuestRowsKeeper>();
            // Security: the rights given on an ended VM do not go to the next VM of the number.
            services.AddSingleton<IGuestStateKeeper, EndedRights>();
            // Security: a schedule does not keep the number of an ended VM (its action would run on the new VM of the number).
            services.AddSingleton<IGuestStateKeeper, ActionScheduleGuests>();
            // Security: a relocation does not keep the number of an ended kept VM ("Delete the kept VM" would destroy the new VM of the number).
            services.AddSingleton(sp => sp.GetRequiredService<IRelocationStore>() as IGuestStateKeeper ?? GuestLives.Nothing);
            services.AddSingleton<IInfraScope, InfraScope>();
            // Member node: its maintenance without the names of the VMs they do not see (job, log, progress, mails).
            services.AddSingleton<IMaintenanceViews, MaintenanceViews>();
            services.AddSingleton<IResourceScope, ResourceScope>();
            services.AddSingleton(sp => new EndpointUrlRules(sp.GetRequiredService<NetworkApplianceHttp>().AllowsLocalAddresses));
            services.AddSingleton<IClusterIdentityGuard, ClusterIdentityGuard>();
            services.AddSingleton<OtherWilco>();
            services.AddSingleton<IDatacenterService, DatacenterService>();
            services.AddSingleton<IDatacenterTokenBootstrap, DatacenterTokenBootstrapService>();
            services.AddSingleton<IPbsServerService, PbsServerService>();
            services.AddSingleton<ITokenRightsService, TokenRightsService>();
            services.AddSingleton<IHostRightsService, HostRightsService>();
            // Web links: generated when a datacenter or PBS server is added, caught up in the background for those that do not have any yet.
            services.AddSingleton<IWebLinksStore, WebLinksStore>();
            services.AddSingleton<IWebLinksService, WebLinksService>();
            services.AddHostedService<WebLinksBackfill>();
            // PBS pages: read in the background at startup then at the interval of Settings (PbsScheduler).
            services.AddSingleton<IPbsService, PbsService>();
            services.AddSingleton<IPbsHostService, PbsHostService>();
            services.AddSingleton<IPbsMuteService, PbsMuteService>();
            services.AddSingleton<IHealthGestures2Service, HealthGestures2Service>();
            services.AddHostedService<PbsScheduler>();
            services.AddSingleton<IPbsWriterService, PbsWriterService>();
            services.AddSingleton<IPbsScope, PbsScope>();
            services.AddSingleton<IPbsRestoreService, PbsRestoreService>();
            services.AddSingleton<PbsKeylessRestore>();
            services.AddSingleton<IPbsRestoreTestService, PbsRestoreTestService>();
            services.AddHostedService<PbsRestoreTestRecovery>();
            return services;
        }

        /// <summary>Jobs, maintenance, nodes through the SSH key, health, Ceph, SDN, storages and hardware.</summary>
        private IServiceCollection AddInfraOperationServices()
        {
            // Jobs: history in the database, picked up (interrupted jobs) and purged by JobMaintenance.
            services.AddSingleton<HealthAfterChange>();
            // Health, "Set up" actions: each concrete IHealthFix of the assembly is registered by default (a family = its files, no line here),
            // then registry, service, safe actions done on their own.
            foreach (var fix in typeof(IHealthFix).Assembly.GetTypes().Where(t => t is { IsClass: true, IsAbstract: false } && typeof(IHealthFix).IsAssignableFrom(t)))
                services.AddSingleton(typeof(IHealthFix), fix);
            // Module checks: each concrete IHealthContribution of the assembly, registered by default.
            foreach (var contribution in typeof(IHealthContribution).Assembly.GetTypes().Where(t => t is { IsClass: true, IsAbstract: false } && typeof(IHealthContribution).IsAssignableFrom(t)))
                services.AddSingleton(typeof(IHealthContribution), contribution);
            services.AddSingleton<HealthFixRegistry>();
            services.AddSingleton<IHealthFixService, HealthFixService>();
            services.AddHostedService<HealthSafeFixer>();
            services.AddSingleton<JobRunner>();
            services.AddSingleton<IJobRunner>(sp => sp.GetRequiredService<JobRunner>());
            services.AddSingleton<HistoryPurge>();
            services.AddHostedService<JobMaintenance>();
            // Running node maintenances: only one node at a time per cluster, never an evacuation target.
            services.AddSingleton<MaintenanceRegistry>();
            services.AddSingleton<EntryAvoidance>();
            // VM moves without duplicates (migration driven by HA awaited): maintenance assistant, Evacuate and Return tools.
            services.AddSingleton<JobWaiter>();
            services.AddSingleton<GuestMoveSteps>();
            services.AddSingleton<ToolsService>();
            services.AddSingleton<IToolsService>(sp => sp.GetRequiredService<ToolsService>());
            services.AddSingleton<IClusterPlanReader>(sp => sp.GetRequiredService<ToolsService>());
            // Health: checks at startup then at the interval (HealthScheduler), last result kept in the database.
            services.AddSingleton<IHealthRunRepository, HealthRunRepository>();
            // "Ignore" decisions on Health alerts (running, then history).
            services.AddSingleton<IHealthDecisionRepository, HealthDecisionRepository>();
            // Maintenance of a node (job with subtasks) and update through Semaphore or through the Proxmox console.
            services.AddSingleton<NodeUpgradeRunner>();
            // Maintenance SSH key of the nodes: real SSH, or fake Proxmox in demo (Wilco:SimulatedNodeShell).
            services.AddSingleton<INodeShell>(sp => sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<Configuration.WilcoOptions>>().Value.SimulatedNodeShell
                ? ActivatorUtilities.CreateInstance<SimulatedNodeShell>(sp)
                : new ConnecteurNodeShell(sp.GetRequiredService<IProxmoxClientFactory>()));
            services.AddSingleton<NodeSshService>();
            services.AddSingleton<INodeSshService>(sp => sp.GetRequiredService<NodeSshService>());
            // Server scripts updated at startup, only if the docker compose asks for it (WILCO_SCRIPTS_AUTO).
            services.AddSingleton<ScriptsAutoService>();
            services.AddHostedService<ScriptsAutoScheduler>();
            // Optimisations of the nodes and PBS through the SSH key (CPU governor, subscription banner): tools, Health, maintenance.
            services.AddSingleton<NodeTuningService>();
            services.AddSingleton<INodeTuningService>(sp => sp.GetRequiredService<NodeTuningService>());
            services.AddSingleton<IDiskEncryptionService, DiskEncryptionService>();
            services.AddSingleton<ICephStopReader, CephStopReader>();
            // Boot and kernels of the nodes: Health, purge of old kernels.
            services.AddSingleton<INodeBootService, NodeBootService>();
            // Backup of the host configuration to the PBS through the SSH key (node page, and every night).
            services.AddSingleton<IHostBackupService, HostBackupService>();
            services.AddSingleton<MaintenanceHostBackupStep>();
            services.AddHostedService<HostBackupScheduler>();
            // Removing a dead node from the cluster (node page): pvecm delnode through the SSH key, from another node, as one job.
            services.AddSingleton<NodeOffProbe>();
            services.AddSingleton<INodeRemovalService, NodeRemovalService>();
            // Adding a node (pvecm add through the SSH key on the new node); ordered full shutdown of the cluster and restart.
            services.AddSingleton<INodeJoinService, NodeJoinService>();
            services.AddSingleton<INodeOnboardingService, NodeOnboardingService>();
            services.AddSingleton<IClusterPowerService, ClusterPowerService>();
            services.AddSingleton<ICorosyncLinksService, CorosyncLinksService>();
            services.AddSingleton<INodeNetworkEditService, NodeNetworkEditService>();
            services.AddSingleton<INodeDevicesService, NodeDevicesService>();
            // Datacenter page: datacenter firewall, certificates and SSH script on all nodes (jobs).
            services.AddSingleton<FirewallGuardService>();
            services.AddSingleton<OwnVmFirewall>();
            services.AddSingleton<IClusterFirewallService, ClusterFirewallService>();
            // Firewall profiles (Tools): in the database, applied to VMs, nodes and datacenters as a job.
            services.AddSingleton<IFirewallProfileStore, FirewallProfileStore>();
            services.AddSingleton<IFirewallProfileService, FirewallProfileService>();
            services.AddSingleton<IClusterNodeOpsService, ClusterNodeOpsService>();
            services.AddSingleton<ICertificatesService, CertificatesService>();
            services.AddSingleton<IMaintenanceService, MaintenanceService>();
            // Scheduled maintenances and evacuations: started at the due time, in the name of whoever scheduled them.
            services.AddSingleton<IMaintenanceScheduleService, MaintenanceScheduleService>();
            services.AddHostedService<MaintenanceScheduler>();
            services.AddSingleton<IDatacenterActionsService, DatacenterActionsService>();
            services.AddSingleton<ScheduleSeals>();
            services.AddSingleton<ScheduleNotices>();
            services.AddSingleton<ScheduleUpgrade>();
            services.AddSingleton<ISchedulePasskeys, SchedulePasskeys>();
            services.AddSingleton<IActionPlanRunner, ActionPlanRunner>();
            services.AddSingleton<IActionPlannerService, ActionPlannerService>();
            services.AddHostedService<ActionPlannerScheduler>();
            services.AddSingleton<IHealthService, HealthService>();
            services.AddHostedService<HealthScheduler>();
            // Size quota of the Ceph pools: read through the SSH key, kept 2 minutes.
            services.AddSingleton<CephPoolQuotaReader>();
            services.AddSingleton<ICephPauseMarks, CephPauseMarks>();
            services.AddSingleton<ICephService, CephService>();
            // OSD latencies: readings in the background (Proxmox only gives the instant value), p95 of the Load report.
            services.AddSingleton<CephLatencyCache>();
            services.AddHostedService<CephLatencySampler>();
            // SDN page: zones, VNets, subnets; Apply and New VNet as jobs.
            services.AddSingleton<ISdnService, SdnService>();
            services.AddSingleton<INetworkAlignmentService, NetworkAlignmentService>();
            // Node that answered for the Ceph status (inventory, Ceph page, node page): queried first at the next reading.
            services.AddSingleton<CephNodeMemory>();
            // Configure Ceph (tool) and actions on an OSD (Ceph page): jobs; installation through the Proxmox terminal (termproxy).
            services.AddSingleton<CephInstallRunner>();
            services.AddSingleton<ICephSetupService, CephSetupService>();
            // Adding a storage (NFS or PBS) to the whole cluster, access checked on each node: one job.
            services.AddSingleton<StorageKeptKeys>();
            services.AddHostedService(sp => sp.GetRequiredService<StorageKeptKeys>());
            services.AddSingleton<IStorageAddService, StorageAddService>();
            services.AddSingleton<IStorageEditService, StorageEditService>();
            services.AddSingleton<IStoragePurgeService, StoragePurgeService>();
            services.AddSingleton<ICephManageService, CephManageService>();
            // Proxmox alerts through the host relay (Settings › Notifications).
            services.AddSingleton<IProxmoxAlertsService, ProxmoxAlertsService>();
            // Hardware console of the nodes (node page), offered by the maintenance when a node does not come back.
            services.AddSingleton<INodeConsoleStore, NodeConsoleStore>();
            // Hardware of a host through its management card (iDRAC, iLO, Redfish): firmwares, starting a powered-off host.
            services.AddNodeHardwareServices();
            // HTTPS certificate of the interface, sent by the interface itself ("Self-signed interface" health item).
            services.AddSingleton<IWebCertificateStore, WebCertificateStore>();
            return services;
        }

        /// <summary>Each person's language, bulk action bar, live windows and themes.</summary>
        private IServiceCollection AddPersonServices()
        {
            // Each person's language (My account), for the interface and the mails they receive.
            services.AddSingleton<IUserLanguageStore, UserLanguageStore>();
            services.AddSingleton<ILanguageService, LanguageService>();
            services.AddSingleton<IBulkBarService, BulkBarService>();
            services.AddSingleton<IDisplayScaleService, DisplayScaleService>();
            services.AddSingleton<ITileStyleService, TileStyleService>();
            services.AddSingleton<IHiddenOperationsService, HiddenOperationsService>();
            services.AddSingleton<ISnapshotBeforeUpdateService, SnapshotBeforeUpdateService>();
            // Header bell: lines of each source, readings and followed families of each person.
            services.AddSingleton<IBellService, BellService>();
            services.AddSingleton<ILiveWindowService, LiveWindowService>();
            // Themes: base wilco, those added as .zip; mail colours taken from the default theme, read again at startup.
            services.AddSingleton<IThemeService, ThemeService>();
            services.AddHostedService<ThemeMailPaletteLoader>();
            // Shipped themes: brought up to date in the database at startup, before reading the themes folder (which has the last word).
            services.AddHostedService<ShippedThemeService>();
            // Themes folder: read at startup, then on the "Reread the folder" button; no periodic re-reading.
            services.AddSingleton<ThemeFolderService>();
            services.AddSingleton<IThemeFolderService>(sp => sp.GetRequiredService<ThemeFolderService>());
            services.AddHostedService(sp => sp.GetRequiredService<ThemeFolderService>());
            return services;
        }

        /// <summary>VMs and network: deletion, relocation, network, services, vulnerabilities, links, reports, operations, creation, ISO and shell.</summary>
        private IServiceCollection AddGuestServices()
        {
            // Deleting VMs (VM page, Inventory) and, optionally, their PBS backups: one job.
            services.AddSingleton<IGuestDeleteService, GuestDeleteService>();
            // Relocating: VM to another datacenter (direct link or shared PBS), VMs kept stopped and their reminder.
            services.AddSingleton<IRelocationStore, RelocationStore>();
            services.AddSingleton<IRelocationService, RelocationService>();
            services.AddHostedService<RelocationReminderScheduler>();
            services.AddSingleton<IGuestRemainsService, GuestRemainsService>();
            services.AddSingleton<INetworkRouteReader, NetworkRouteService>();
            services.AddNetworkAccessServices();
            // Reverse proxy page: Traefik (API) and HAProxy (SSH, wilco's key) read read-only.
            services.AddReverseProxyServices();
            services.AddDockerServices();
            // Load, Availability, Vulnerabilities, Services, Network and Installed reports: one module.
            services.AddWilcoModule<RapportsModule>();
            // Software of the VMs (Installed, vulnerabilities, package updates, inventory), read with the services and kept in the database.
            services.AddSingleton<IGuestSoftwareStore, GuestSoftwareStore>();
            // Package updates in the VMs: pending ones read with the software, jobs through the SSH key.
            services.AddSingleton<IGuestPackageStore, GuestPackageStore>();
            services.AddSingleton<IGuestPendingReader, GuestPendingReader>();
            services.AddSingleton<IGuestPackagesService, GuestPackagesService>();
            services.AddSingleton<IDefenderShell, DefenderShell>();
            services.AddSingleton<IGuestDefenderService, GuestDefenderService>();
            // Free user-data of a VM: file written by the nodes' script, "cicustom: user=" set by the configuration.
            services.AddSingleton<ICloudInitUserDataShell, CloudInitUserDataShell>();
            services.AddSingleton<ICloudInitUserDataService, CloudInitUserDataService>();
            services.AddSingleton<IGuestCommandShell, GuestCommandShell>();
            services.AddSingleton<IGuestCommandService, GuestCommandService>();
            // Application templates: written by the admin, run as a job through the QEMU agent.
            services.AddSingleton<AppInstallPlans>();
            services.AddSingleton<AppTemplateService>();
            services.AddSingleton<IAppTemplateService>(sp => sp.GetRequiredService<AppTemplateService>());
            services.AddHostedService<AppUploadLeftovers>();
            // Logs: reading on demand, pattern alerts and their background re-reading.
            services.AddWilcoModule<JournauxModule>();
            // Prometheus: fine-grained history of the graphs (fallback to Proxmox) and /metrics measurements page.
            services.AddWilcoModule<Modules.Prometheus.PrometheusModule>();
            services.AddWilcoModule<Modules.Grafana.GrafanaModule>();
            // Modules added since (Wilco.Api/Modules/<Nom>): discovered, without a line here.
            services.AddWilcoModules();
            // Automatic deletion of the pre-update snapshot: rows in the database, started at the due time (SnapshotExpiryScheduler).
            services.AddSingleton<ISnapshotExpiryService, SnapshotExpiryService>();
            services.AddHostedService<SnapshotExpiryScheduler>();
            // Links between services: seen in the VMs and Docker (reading of the services), and by the firewalls (in the background).
            services.AddSingleton<ILinkAddressBook, LinkAddressBook>();
            services.AddSingleton<IFirewallLinkReader, FirewallLinkReader>();
            services.AddHostedService<FirewallLinkScheduler>();
            // Address of the wilco server ("wilco" of the links): forced, otherwise read in the background on a node through the SSH key ("client-ip").
            services.AddSingleton<IWilcoAddress, WilcoAddressReader>();
            services.AddHostedService<WilcoAddressScheduler>();
            services.AddSingleton<IGuestLinksService, GuestLinksService>();
            // Capacity, Updates and Ceph reports: read in the background at startup then at the interval of Settings (ReportsScheduler).
            services.AddSingleton<IReportsService, ReportsService>();
            services.AddSingleton<IBackupsReportService, BackupsReportService>();
            services.AddHostedService<ReportsScheduler>();
            services.AddSingleton<INodeService, NodeService>();
            // Cards of the Datacenters page: read at startup then read again in the background (snapshot served right away).
            services.AddHostedService<DatacentersWarmer>();
            // Restore queue: only one at a time per target storage and per node (Proxmox storage lock).
            services.AddSingleton<IRestoreLine, RestoreLineService>();
            services.AddSingleton<IGuestOperationsService, GuestOperationsService>();
            services.AddSingleton<IBackupFilesService, BackupFilesService>();
            // Locked VM: the requested operation waits for its release (job, estimated time) instead of being refused.
            services.AddSingleton<IGuestLockWaiter, GuestLockWaiter>();
            // Progress of the background readings (Docker, web ports), shown in the tasks banner.
            services.AddSingleton<IReadProgress, ReadProgressRegistry>();
            // "New VM…" of the inventory: clone of a template, number taken from the IP chosen in a VNet.
            services.AddSingleton<INewVmService, NewVmService>();
            // CPU type of a VM: the best one common to the hosts of the datacenter (processors read again at most at the interval of Settings).
            services.AddSingleton<ICpuTypeService, CpuTypeService>();
            services.AddSingleton<ICpuBulkService, CpuBulkService>();
            services.AddSingleton<RamReclaimProgressStore>();
            services.AddSingleton<IRamReclaimService, RamReclaimService>();
            // New LXC through a Helper-Scripts script: catalogue read again in the background (configured address, or fake Proxmox in demo), kept in the database.
            services.AddHttpClient(HttpHelperScriptSource.ClientName, (sp, client) =>
            {
                client.DefaultRequestHeaders.UserAgent.ParseAdd(Entities.Constants.Product.Id);
                OutboundHttp.Bound(sp, client);
            }).ConfigurePrimaryHttpMessageHandler(Integrations.WebhookSender.CreateGuardedHandler);
            services.AddSingleton<IHelperScriptSource>(sp => sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<Configuration.WilcoOptions>>().Value.SimulatedNodeShell
                ? ActivatorUtilities.CreateInstance<SimulatedHelperScriptSource>(sp)
                : ActivatorUtilities.CreateInstance<HttpHelperScriptSource>(sp));
            services.AddSingleton<HelperScriptCatalogService>();
            services.AddHostedService<HelperScriptScheduler>();
            services.AddSingleton<CloudTemplateService>();
            services.AddSingleton<ICloudTemplateService>(sp => sp.GetRequiredService<CloudTemplateService>());
            // Cloud-init templates (ISOs and images › Templates): date of the images read on the official site (demo: simulated dates), refreshed on their own.
            services.AddSingleton<ICloudModelService>(sp => sp.GetRequiredService<CloudTemplateService>());
            services.AddHttpClient(HttpCloudImageFeed.HttpClientName).ConfigurePrimaryHttpMessageHandler(Integrations.WebhookSender.CreateGuardedHandler);
            services.AddSingleton<ICloudImageFeed>(sp =>
                string.Equals(sp.GetRequiredService<IConfiguration>()["Ui:Edition"], AiExplainService.DemoEdition, StringComparison.Ordinal)
                    ? new DemoCloudImageFeed(sp.GetRequiredService<TimeProvider>())
                    : ActivatorUtilities.CreateInstance<HttpCloudImageFeed>(sp));
            services.AddHostedService<CloudModelScheduler>();
            // Ready-to-use templates: image versions read on the official sites (demo: simulated).
            services.AddSingleton<IReadyImageIndex>(sp =>
                string.Equals(sp.GetRequiredService<IConfiguration>()["Ui:Edition"], AiExplainService.DemoEdition, StringComparison.Ordinal)
                    ? ActivatorUtilities.CreateInstance<DemoReadyImageIndex>(sp)
                    : ActivatorUtilities.CreateInstance<ReadyImageIndex>(sp));
            services.AddSingleton<IReadyTemplateService, ReadyTemplateService>();
            services.AddHostedService<ReadyAnswerPurgeService>();
            // ISO page (upload, download, deletion) and CD drive of the VMs.
            services.AddSingleton<IIsoRenameShell, IsoRenameShell>();
            services.AddSingleton<IIsoService, IsoService>();
            services.AddSingleton<INotificationSilenceService, NotificationSilenceService>();
            services.AddSingleton<IIsoEjectService, IsoEjectService>();
            services.AddSingleton<IIsoMoveShell, IsoMoveShell>();
            services.AddSingleton<IIsoMoveService, IsoMoveService>();
            services.AddSingleton<IConsoleSessionStore, ConsoleSessionStore>();
            // Shell of a node in wilco (termproxy, single-use sessions).
            services.AddSingleton<INodeShellService, NodeShellService>();
            return services;
        }

        /// <summary>Lab: environments and their planner.</summary>
        private IServiceCollection AddLaboServices()
        {
            services.AddSingleton<ILaboService, LaboService>();
            services.AddHostedService<LaboScheduler>();
            return services;
        }

        /// <summary>Clients space, scheduled backups, notifications and report mail.</summary>
        private IServiceCollection AddClientsServices()
        {
            // Clients space: register, shared readings (backups, Semaphore tasks), wilco, page and operations.
            services.AddSingleton<IClientRegistry, ClientRegistryService>();
            services.AddSingleton<IClientEnvironmentService, ClientEnvironmentService>();
            services.AddSingleton<IClientNetworkDeployService, ClientNetworkDeployService>();
            // Application packages: downloaded for the checksum and the record, never run by wilco.
            services.AddSingleton<IAppPackageService, AppPackageService>();
            // Partners and server classification (environment, role), data of wilco only; capacity pushed to the portal.
            services.AddSingleton<IPartnersService, PartnersService>();
            services.AddSingleton<Wilco.Api.Portail.CapaciteServeurs>();
            services.AddSingleton<Wilco.Api.Portail.CreationsServeurs>();
            services.AddSingleton<Wilco.Api.Portail.OriginesSauvegardes>();
            services.AddSingleton<IHealthClientTagger, HealthClientTagger>();
            services.AddSingleton<IBackupInventoryReader, BackupInventoryReader>();
            services.AddSingleton<IClientState, ClientState>();
            // Datacenter page: last backup and last vzdump failure of each VM (shared readings above and PBS).
            services.AddSingleton<IDatacenterBackupsService, DatacenterBackupsService>();
            services.AddSingleton<PrunedBackups>();
            services.AddSingleton<IClusterConfigService, ClusterConfigService>();
            services.AddSingleton<IPoolsService, PoolsService>();
            // Fleecing of a scheduled backup: host folders read through the SSH key of the nodes (read-only).
            services.AddSingleton<IFleecingService, FleecingService>();
            services.AddSingleton<BackupPlannerService>();
            services.AddSingleton<IBackupPlannerService>(sp => sp.GetRequiredService<BackupPlannerService>());
            services.AddSingleton<IBackupRunReports>(sp => sp.GetRequiredService<BackupPlannerService>());
            // Mail of backup runs: one mail per run finished or not started, using the template of Settings.
            services.AddHostedService<BackupMailService>();
            // Settings › Notifications: sending of the events ticked "As soon as it happens", only once as long as they last.
            services.AddHostedService<NotificationEngine>();
            // Report mail: figures read again in the background, scheduled send once per time slot.
            services.AddSingleton<ReportDataCollector>();
            services.AddSingleton<IReportMailService, ReportMailService>();
            services.AddHostedService<ReportMailScheduler>();
            services.AddSingleton<IBackupPlannerInvalidation, BackupPlannerInvalidation>();
            services.AddSingleton<IClientCatalog, ClientCatalogService>();
            services.AddSingleton<ClientsService>();
            services.AddSingleton<IClientsService>(sp => sp.GetRequiredService<ClientsService>());
            services.AddSingleton<IClientOperationsService>(sp => sp.GetRequiredService<ClientsService>());
            services.AddSingleton<IClientActionsService>(sp => sp.GetRequiredService<ClientsService>());
            services.AddSingleton<IClientsSupportService, ClientsSupportService>();
            // End of the Semaphore tasks started for the clients: logged even if nobody follows the page.
            services.AddHostedService<ClientRunWatcher>();
            // Client management (beta): checks read in the background (VPN, services, certificate, firewall, configuration, disks).
            services.AddClientChecks();
            return services;
        }

        /// <summary>Proxmox tasks: reading, archive, follow-up and resume after a restart.</summary>
        private IServiceCollection AddTaskServices()
        {
            services.AddSingleton<ITaskQueryService, TaskQueryService>();
            // Task archive: finished tasks of each node and each PBS kept in the database, collected in the background.
            services.AddSingleton<ITaskArchiveStore, TaskArchiveStore>();
            services.AddSingleton<ITaskArchiveCollector, TaskArchiveCollector>();
            services.AddHostedService<TaskArchiveScheduler>();

            services.AddSingleton<TaskTrackerService>();
            services.AddSingleton<ITaskTracker>(sp => sp.GetRequiredService<TaskTrackerService>());
            services.AddHostedService(sp => sp.GetRequiredService<TaskTrackerService>());
            services.AddHostedService<OutsideTaskWatcher>();
            // Tasks left "running" before a restart: followed again, with their author and number.
            services.AddSingleton<UnfinishedTasksResumer>();
            services.AddHostedService(sp => sp.GetRequiredService<UnfinishedTasksResumer>());
            return services;
        }

        /// <summary>Temps reel (SignalR).</summary>
        public IServiceCollection AddRealTimeServices()
        {
            services.AddSignalR();
            services.AddSingleton<IUserIdProvider, ObjectIdUserIdProvider>();
            services.AddSingleton<Hubs.HubPerimeters>();
            services.AddSingleton<IHubNotifier, HubNotifier>();
            // Live: one reading per watched datacenter, shared between the sessions.
            services.AddSingleton<IStorageIoReader, StorageIoReader>();
            services.AddSingleton<ILiveFeed, LiveFeed>();
            return services;
        }
    }
}
