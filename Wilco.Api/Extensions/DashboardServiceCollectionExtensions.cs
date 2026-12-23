using Entities.Services;
using Wilco.Api.Services;

namespace Wilco.Api.Extensions;

/// <summary>Registration of the dashboards: layouts, wall screens, steering (management), daily snapshots, connection badges and availability (SLA).</summary>
internal static class DashboardServiceCollectionExtensions
{
    extension(IServiceCollection services)
    {
        /// <summary>After the Proxmox services and storage: the dashboard demo runs after the people demo.</summary>
        public IServiceCollection AddDashboardServices()
        {
            services.AddSingleton<IDashboardLayoutService, DashboardLayoutService>();
            services.AddSingleton<IWallService, WallService>();
            services.AddSingleton<ITrashService, TrashService>();
            services.AddScoped<IWallLinkService, WallLinkService>();
            services.AddSingleton<WallTvViews>();
            services.AddSingleton<IWallExtrasService, WallExtrasService>();
            services.AddSingleton<WallTracker>();
            services.AddSingleton<PilotageService>();
            services.AddSingleton<IPilotageService>(sp => sp.GetRequiredService<PilotageService>());
            services.AddSingleton<UsageSnapshotService>();
            services.AddHostedService(sp => sp.GetRequiredService<UsageSnapshotService>());
            services.AddSingleton<ConnectivityService>();
            services.AddSingleton<IConnectivityService>(sp => sp.GetRequiredService<ConnectivityService>());
            services.AddHostedService(sp => sp.GetRequiredService<ConnectivityService>());
            return services;
        }
    }
}
