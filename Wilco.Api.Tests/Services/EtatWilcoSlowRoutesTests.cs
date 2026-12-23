using Entities.Models;
using Entities.Settings;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Diagnostics;
using Wilco.Api.Services;
using Wilco.Api.Tests.Support;

namespace Wilco.Api.Tests.Services;

[TestFixture]
public sealed class EtatWilcoSlowRoutesTests
{
    [Test]
    public void Slowest_WhenSeveralRoutesAreTimed_ShouldListTheTenSlowestByP95WithP50()
    {
        var timings = new RequestTimings();
        for (var route = 1; route <= 12; route++)
            for (var i = 1; i <= 10; i++)
                timings.AddRecent($"api/r{route}", route * 10 * i);
        timings.AddRecent("api/rare", 99999);

        var top = timings.Slowest(10);

        Assert.Multiple(() =>
        {
            Assert.That(top, Has.Count.EqualTo(10));
            Assert.That(top[0].Route, Is.EqualTo("api/r12"));
            Assert.That(top[0].P95, Is.EqualTo(1200), "10 mesures de 120 à 1200 : le rang le plus proche du 95e centile est la dernière");
            Assert.That(top[0].P50, Is.EqualTo(600));
            Assert.That(top.Select(t => t.Route), Does.Not.Contain("api/rare"), "moins de 5 mesures : pas de centile");
            Assert.That(top.Select(t => t.Route), Does.Not.Contain("api/r1").And.Not.Contain("api/r2"));
        });
    }

    [Test]
    public void AddRecent_WhenMoreThanTheRingHolds_ShouldKeepTheLatestDurationsOnly()
    {
        var timings = new RequestTimings();
        for (var i = 0; i < RequestTimings.RecentPerRoute; i++)
            timings.AddRecent("api/x", 5000);
        for (var i = 0; i < RequestTimings.RecentPerRoute; i++)
            timings.AddRecent("api/x", 10);

        var row = timings.Slowest(1).Single();

        Assert.That((row.Count, row.P95), Is.EqualTo((RequestTimings.RecentPerRoute, 10L)));
    }

    [Test]
    public void AddRecent_WhenTooManyRoutes_ShouldStopTrackingNewOnes()
    {
        var timings = new RequestTimings();
        for (var r = 0; r < RequestTimings.RecentRoutes + 20; r++)
            for (var i = 0; i < 5; i++)
                timings.AddRecent($"api/route{r}", 1);

        Assert.That(timings.Slowest(1000), Has.Count.EqualTo(RequestTimings.RecentRoutes));
    }
}

[TestFixture]
public sealed class AuditReadThrottleTests
{
    private static IServiceProvider Services(ISettingsService settings) => new ServiceCollection().AddSingleton(settings).BuildServiceProvider();

    private static readonly DateTimeOffset Start = new(2026, 11, 13, 10, 0, 0, TimeSpan.Zero);

    [Test]
    public void ShouldWrite_WhenTheSameSourceIsReadAgainWithinTheHour_ShouldSkipThenWriteAfterIt()
    {
        var time = new ManualTimeProvider(Start);
        var throttle = new AuditReadThrottle(Services(CatalogSettings.With()), time);
        const string read = "journaux-aaaaaaaaaaaa";
        bool Write(string user, string vm, string correlation = read, bool success = true) =>
            throttle.ShouldWrite(user, correlation, AuditActions.GuestCommand, "vm", vm, "dc1", success);

        Assert.Multiple(() =>
        {
            Assert.That(Write("u1", "101"), Is.True, "première lecture de la VM");
            Assert.That(Write("u1", "101", "journaux-bbbbbbbbbbbb"), Is.False, "relue dans l'heure par la même personne");
            Assert.That(Write("u1", "102"), Is.True, "autre source");
            Assert.That(Write("u2", "101"), Is.True, "autre personne");
            Assert.That(Write("u1", "101", success: false), Is.True, "un échec est toujours écrit");
            Assert.That(Write("u1", "101", "autre-corr"), Is.True, "pas une lecture des Journaux");
        });
        time.Advance(TimeSpan.FromMinutes(61));
        Assert.That(Write("u1", "101"), Is.True, "l'heure est passée");
    }

    [Test]
    public void ShouldWrite_WhenTheSettingIsZero_ShouldWriteEveryRead()
    {
        var throttle = new AuditReadThrottle(Services(CatalogSettings.With((JournauxSettings.AuditReadMinutes, 0))), new ManualTimeProvider(Start));

        Assert.Multiple(() =>
        {
            Assert.That(throttle.ShouldWrite("u1", "journaux-aaaaaaaaaaaa", "a", "vm", "1", null, true), Is.True);
            Assert.That(throttle.ShouldWrite("u1", "journaux-aaaaaaaaaaaa", "a", "vm", "1", null, true), Is.True);
        });
    }

    [Test]
    public async Task RequestTimingMiddleware_WhenTheLogIsOff_ShouldStillKeepTheRouteForTheStatePage()
    {
        var timings = new RequestTimings();
        var settings = CatalogSettings.With((PerformanceSettings.RequestTimingLog, "false"), (PerformanceSettings.SlowReadMilliseconds, "0"));
        var middleware = new RequestTimingMiddleware(_ => Task.CompletedTask, timings, settings, Microsoft.Extensions.Logging.Abstractions.NullLogger<RequestTimingMiddleware>.Instance);
        var context = new DefaultHttpContext { Request = { Method = "GET" } };
        context.SetEndpoint(new RouteEndpoint(_ => Task.CompletedTask, RoutePatternFactory.Parse("api/inventory"), 0, EndpointMetadataCollection.Empty, "inv"));

        for (var i = 0; i < 5; i++)
            await middleware.InvokeAsync(context);

        Assert.That(timings.Slowest(10).Select(r => r.Route), Is.EqualTo(new[] { "api/inventory" }));
    }
}
