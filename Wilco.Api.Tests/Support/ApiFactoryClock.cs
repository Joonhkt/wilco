using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Wilco.Api.Tests.Support;

/// <summary>Replaced API clock (long waits played in a few seconds, without touching production code).</summary>
internal static class ApiFactoryClock
{
    /// <summary>
    ///     Same API (same database, same fake Proxmox, same simulated network) served with <paramref name="time" />: the client and
    ///     <c>Services</c> are taken from the result, never from the original factory (which would start a second server).
    /// </summary>
    public static WebApplicationFactory<Program> WithClock(this WebApplicationFactory<Program> factory, TimeProvider? time) =>
        time is null ? factory : factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services => services.AddSingleton(time)));
}
