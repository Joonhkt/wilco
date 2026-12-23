using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Auth;
using Wilco.Api.Modules.Prometheus;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Prometheus;

[TestFixture]
public sealed class MetricsScopeTests
{
    private static readonly DateTimeOffset _Now = new(2026, 11, 3, 10, 0, 0, TimeSpan.Zero);

    /// <summary>A token limited to one datacenter does not read the backup failures of the others.</summary>
    [Test]
    public async Task Render_WhenTokenOwnerSeesDatacenterAOnly_ShouldOmitBackupFailuresOfB()
    {
        var health = Substitute.For<IHealthService>();
        health.GetLastAsync(Arg.Any<AppUser>(), Arg.Any<CancellationToken>()).Returns(new HealthReportDto { CheckedAt = _Now });
        var backups = Substitute.For<IPbsWriterService>();
        backups.GetVzdumpFailuresAsync(false, Arg.Any<CancellationToken>()).Returns(
        [
            new PbsBackupFailureDto { DatacenterId = "dcA", DatacenterName = "alpha", VmId = 1, Message = "x", Time = DateTimeOffset.UtcNow },
            new PbsBackupFailureDto { DatacenterId = "dcB", DatacenterName = "bravo", VmId = 2, Message = "x", Time = DateTimeOffset.UtcNow }
        ]);
        var load = Substitute.For<ILoadReportService>();
        load.GetAsync(null, null, "day", "MAX", Arg.Any<CancellationToken>()).Returns(new LoadReportDto { Datacenters = [] });
        var state = Substitute.For<IEtatWilcoService>();
        state.GetAsync(Arg.Any<CancellationToken>()).Returns(new EtatWilcoDto { At = _Now, Alerts = [], Pieces = [] });
        var settings = Substitute.For<ISettingsService>();
        settings.GetInteger(PrometheusSettings.MetricsCacheSeconds).Returns(0);
        var access = Substitute.For<IAccessContext>();
        access.Scope(Arg.Any<string>()).Returns(AccessScope.Of([new AccessGrant(Capabilities.Infrastructure, ScopeType.Datacenter, "dcA", null)], Capabilities.Infrastructure));
        var service = new MetricsService(health, backups, load, state, settings, TimeProvider.System, Microsoft.Extensions.Logging.Abstractions.NullLogger<MetricsService>.Instance, access);

        var text = await service.RenderAsync(AppUser.System, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(text, Does.Contain("wilco_backups_failed_24h{datacenter=\"alpha\"} 1"));
            Assert.That(text, Does.Not.Contain("bravo"));
            Assert.That(text, Does.Contain("wilco_backups_failed_24h_total 1"));
        });
    }

    /// <summary>Without an access context, no scope is assumed: the backup failures of no datacenter come out.</summary>
    [Test]
    public async Task Render_WhenNoAccessContext_ShouldShowNoBackupFailure()
    {
        var health = Substitute.For<IHealthService>();
        health.GetLastAsync(Arg.Any<AppUser>(), Arg.Any<CancellationToken>()).Returns(new HealthReportDto { CheckedAt = _Now });
        var backups = Substitute.For<IPbsWriterService>();
        backups.GetVzdumpFailuresAsync(false, Arg.Any<CancellationToken>()).Returns(
        [
            new PbsBackupFailureDto { DatacenterId = "dcA", DatacenterName = "alpha", VmId = 1, Message = "x", Time = DateTimeOffset.UtcNow }
        ]);
        var load = Substitute.For<ILoadReportService>();
        load.GetAsync(null, null, "day", "MAX", Arg.Any<CancellationToken>()).Returns(new LoadReportDto { Datacenters = [] });
        var state = Substitute.For<IEtatWilcoService>();
        state.GetAsync(Arg.Any<CancellationToken>()).Returns(new EtatWilcoDto { At = _Now, Alerts = [], Pieces = [] });
        var settings = Substitute.For<ISettingsService>();
        settings.GetInteger(PrometheusSettings.MetricsCacheSeconds).Returns(0);
        var service = new MetricsService(health, backups, load, state, settings, TimeProvider.System, Microsoft.Extensions.Logging.Abstractions.NullLogger<MetricsService>.Instance);

        var text = await service.RenderAsync(AppUser.System, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(text, Does.Not.Contain("alpha"));
            Assert.That(text, Does.Contain("wilco_backups_failed_24h_total 0"));
        });
    }
}
