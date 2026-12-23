using System.Reflection;
using System.Runtime.ExceptionServices;
using Entities.Settings;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Support;

/// <summary>
///     Settings that the catalog bounds for production and that the fake Proxmox allows to play shorter (wait before the firewall
///     check: 12 s at least, Proxmox applies it in 10 s; the fake Proxmox applies it right away). An out-of-bounds value written in the
///     database is silently refused at read time: the default applies (15 s of real wait at each guarded write). These values
///     therefore go through this wrapper of <see cref="ISettingsService" />, in tests only; the production bounds do not move.
///     Not <c>sealed</c>: <see cref="DispatchProxy" /> derives from it.
/// </summary>
public class TestSettings : DispatchProxy
{
    private ISettingsService _Inner = null!;
    private IReadOnlyDictionary<string, long> _Unbounded = null!;

    /// <summary>Replaces the settings service with the same one, except these integers (catalog key → value) returned as is.</summary>
    public static void Decorate(IServiceCollection services, IReadOnlyDictionary<string, long> unbounded)
    {
        ArgumentNullException.ThrowIfNull(services);
        // Service already replaced by a test (instance or factory): left as is.
        if (services.LastOrDefault(d => d.ServiceType == typeof(ISettingsService)) is not { ImplementationType: { } real } registered)
            return;
        services.Remove(registered);
        // The real service is still created and disposed by the container.
        services.AddSingleton(real);
        services.AddSingleton(provider =>
        {
            var proxy = Create<ISettingsService, TestSettings>();
            var settings = (TestSettings)(object)proxy;
            settings._Inner = (ISettingsService)provider.GetRequiredService(real);
            settings._Unbounded = unbounded;
            return proxy;
        });
    }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        ArgumentNullException.ThrowIfNull(targetMethod);
        if (targetMethod.Name == nameof(ISettingsService.GetInteger) && args is [SettingDefinition definition] && _Unbounded.TryGetValue(definition.Key, out var value))
            return value;
        try
        {
            return targetMethod.Invoke(_Inner, args);
        }
        catch (TargetInvocationException ex) when (ex.InnerException is not null)
        {
            // The real service's error as is (ApiException → its HTTP response), with its stack trace.
            ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
            throw;
        }
    }
}
