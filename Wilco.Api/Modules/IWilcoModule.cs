namespace Wilco.Api.Modules;

/// <summary>
///     Module of the modular monolith: a domain placed behind its interfaces, registered in a single call
///     (<see cref="WilcoModuleExtensions.AddWilcoModule{TModule}" />). Everything runs in the core by default; the boundary stays ready to split.
///     Adding a module and plugging it into the screens: internal guide <c>docs/internal/modules.md</c>.
/// </summary>
public interface IWilcoModule
{
    /// <summary>Module name, for logs and tests.</summary>
    static abstract string Name { get; }

    /// <summary>Registers the module's services.</summary>
    static abstract void Register(IServiceCollection services);
}

/// <summary>Marker of an already registered module (never twice).</summary>
internal sealed record WilcoModuleMark(Type Module);

internal static class WilcoModuleExtensions
{
    extension(IServiceCollection services)
    {
        public IServiceCollection AddWilcoModule<TModule>() where TModule : IWilcoModule
        {
            if (services.Any(d => d.ServiceType == typeof(WilcoModuleMark) && d.ImplementationInstance is WilcoModuleMark { Module: var m } && m == typeof(TModule)))
                return services;
            services.AddSingleton(new WilcoModuleMark(typeof(TModule)));
            TModule.Register(services);
            return services;
        }

        /// <summary>
        ///     All modules of the assembly not yet registered: a new module has no line to write here. Those already plugged in at
        ///     their place (Reports, Logs…) keep their registration rank.
        /// </summary>
        public IServiceCollection AddWilcoModules()
        {
            var add = typeof(WilcoModuleExtensions).GetMethod(nameof(AddWilcoModule))!;
            foreach (var module in typeof(IWilcoModule).Assembly.GetTypes()
                         .Where(t => t is { IsClass: true, IsAbstract: false } && t.GetInterfaces().Contains(typeof(IWilcoModule)))
                         .OrderBy(t => t.FullName, StringComparer.Ordinal))
                add.MakeGenericMethod(module).Invoke(null, [services]);
            return services;
        }
    }
}
