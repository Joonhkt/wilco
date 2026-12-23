using System.Globalization;
using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Modules.Journaux;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Integration;

/// <summary>Pattern alerts: triggered per datacenter (the muting of one does not hide the other) and tile figure limited to the reader's scope.</summary>
[TestFixture]
public sealed class LogAlertServiceTests
{
    private ApiFactory _Factory = null!;
    private INotificationService _Notifications = null!;
    private INotificationEvents _Events = null!;
    private IAccessContext _Access = null!;
    private ILogAlertService _Service = null!;

    [OneTimeSetUp]
    public void OneTimeSetUp() => _Factory = new ApiFactory();

    [OneTimeTearDown]
    public async Task OneTimeTearDown() => await _Factory.DisposeAsync();

    [SetUp]
    public async Task SetUp()
    {
        await _Factory.ResetAsync();
        _Notifications = Substitute.For<INotificationService>();
        _Events = Substitute.For<INotificationEvents>();
        var rules = Substitute.For<INotificationRulesService>();
        rules.ConfiguredAsync(Arg.Any<CancellationToken>()).Returns([IntegrationType.Smtp]);
        _Access = Substitute.For<IAccessContext>();
        _Access.Scope(Arg.Any<string>()).Returns(AccessScope.Everything);
        var settings = Substitute.For<ISettingsService>();
        settings.GetInteger(Arg.Any<SettingDefinition>()).Returns(c => long.Parse(c.Arg<SettingDefinition>().Default, CultureInfo.InvariantCulture));
        _Service = new LogAlertService(_Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>(), Substitute.For<IAuditService>(), _Notifications, _Events, rules,
            settings, _Access, TimeProvider.System, NullLogger<LogAlertService>.Instance);
    }

    private static LogSourceDto Node(string datacenter, string name) => new()
    {
        Id = LogRules.SourceId(LogSourceKind.Node, "id-" + datacenter, name), Kind = LogSourceKind.Node, DatacenterId = "id-" + datacenter, DatacenterName = datacenter, Name = name
    };

    private static ILogsService Logs(params LogSourceDto[] nodes)
    {
        var logs = Substitute.For<ILogsService>();
        var lines = (IReadOnlyList<LogEntry>)[new LogEntry(DateTimeOffset.UtcNow.AddMinutes(-1), "h", LogLineLevel.Error, "disk failed")];
        logs.ReadNodesAsync(Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<TimeSpan>(), Arg.Any<CancellationToken>())
            .Returns([.. nodes.Select(n => (n, lines))]);
        return logs;
    }

    private Task<LogAlertDto> CreateAsync() =>
        _Service.CreateAsync(new LogAlertRequest { Pattern = "disk", Threshold = 1, Minutes = 10, Systems = [IntegrationType.Smtp] }, AppUser.System, CancellationToken.None);

    [Test]
    public async Task Evaluate_WhenOneDatacenterSilenced_ShouldStillNotifyOther()
    {
        await CreateAsync();
        _Events.IsSilencedAsync("Alpha", Arg.Any<CancellationToken>()).Returns(true);
        _Events.IsSilencedAsync("Bravo", Arg.Any<CancellationToken>()).Returns(false);

        await _Service.EvaluateAsync(Logs(Node("Alpha", "pve-a"), Node("Bravo", "pve-b")), CancellationToken.None);

        var firings = await _Service.RecentAsync(DateTimeOffset.UtcNow.AddHours(-1), CancellationToken.None);
        Assert.Multiple(() =>
        {
            Assert.That(_Notifications.ReceivedCalls().Count(c => c.GetMethodInfo().Name == nameof(INotificationService.SendEventAsync)), Is.EqualTo(1), "seul le datacenter non coupé est notifié");
            Assert.That(firings.Select(f => f.DatacenterId).OrderBy(d => d), Is.EqualTo(new[] { "id-Alpha", "id-Bravo" }), "un déclenchement classé sous chaque datacenter");
            Assert.That(firings.Single(f => f.DatacenterId == "id-Bravo").Sources, Is.EqualTo("pve-b"));
        });
    }

    [Test]
    public async Task CountFired_WhenReaderIsLimited_ShouldCountVisibleAlertsOnly()
    {
        await CreateAsync();
        await _Service.EvaluateAsync(Logs(Node("Alpha", "pve-a")), CancellationToken.None);
        var (from, to) = (DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow.AddHours(1));
        var everything = await _Service.CountFiringsAsync(from, to, CancellationToken.None);
        _Access.Scope(Arg.Any<string>()).Returns(AccessScope.Nothing);

        var limited = await _Service.CountFiringsAsync(from, to, CancellationToken.None);

        Assert.That((everything, limited), Is.EqualTo((1, 0)));
    }
}
