using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>
///     Reports home: the summary serves the last kept read, without ever waiting for
///     a PBS; a PBS never read goes into a background read and arrives at the next pass; the caller's rights checked before serving.
/// </summary>
[TestFixture]
public sealed class ReportsSummarySnapshotTests
{
    /// <summary>The numbers of the tile are those of whole servers: nothing of a server whose person only has a datastore, or nothing at all.</summary>
    [TestCase(ScopeType.PbsServer, "p1", 1)]
    [TestCase(ScopeType.PbsServer, "p2", 0)]
    [TestCase(ScopeType.Datastore, "p1/nas", 0)]
    public async Task GetSummaryAsync_WhenTheCallerOnlySeesAPartOfPbs_ShouldCountItsServersOnly(ScopeType type, string id, int expected)
    {
        var (service, pbs) = Create(true, Task.FromException<PbsUpdatesDto>(new InvalidOperationException("injoignable")),
            reach: PbsReach.Of([new AccessGrant(Capabilities.Pbs, type, id, null)], Capabilities.Pbs, []));

        ReportsSummaryDto? summary = null;
        for (var i = 0; i < 15 && summary?.Updates?.Unread is not > 0; i++)
        {
            await Task.Delay(20);
            summary = await service.GetSummaryAsync(CancellationToken.None);
        }

        Assert.That((summary?.Updates?.Unread ?? 0, pbs.ReceivedCalls().Count()), Is.EqualTo((expected, expected)));
    }

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("GetSummaryAsync_WhenAPbsWasNeverRead_ShouldAnswerAtOnceAndServeItOnTheNextCall", () => GetSummaryAsync_WhenAPbsWasNeverRead_ShouldAnswerAtOnceAndServeItOnTheNextCall().GetAwaiter().GetResult()),
            ("GetSummaryAsync_WhenACallArrivesAsTheFirstReadFails_ShouldNotStartASecondBackgroundRead", () => GetSummaryAsync_WhenACallArrivesAsTheFirstReadFails_ShouldNotStartASecondBackgroundRead().GetAwaiter().GetResult()),
            ("GetSummaryAsync_WhenTheCallerHasNoPbsRight_ShouldNeitherReadNorServeAnyPbs", () => GetSummaryAsync_WhenTheCallerHasNoPbsRight_ShouldNeitherReadNorServeAnyPbs().GetAwaiter().GetResult()));
    }

    private static async Task GetSummaryAsync_WhenAPbsWasNeverRead_ShouldAnswerAtOnceAndServeItOnTheNextCall()
    {
        var reading = new TaskCompletionSource<PbsUpdatesDto>(TaskCreationOptions.RunContinuationsAsynchronously);
        var (service, pbs) = Create(true, reading.Task);

        var first = service.GetSummaryAsync(CancellationToken.None);
        Assert.That(first.Wait(TimeSpan.FromSeconds(5)), Is.True, "le résumé n'attend pas le PBS");
        reading.SetException(new InvalidOperationException("injoignable"));
        ReportsSummaryDto? next = null;
        for (var i = 0; i < 100 && next?.Updates?.Unread is not > 0; i++)
        {
            await Task.Delay(20);
            next = await service.GetSummaryAsync(CancellationToken.None);
        }

        Assert.Multiple(() =>
        {
            Assert.That((first.Result.Updates?.Unread ?? 0, next?.Updates?.Unread), Is.EqualTo((0, 1)), "servi « non lu » dès sa lecture de fond finie, jamais omis ensuite");
            Assert.That(pbs.ReceivedCalls().Count(), Is.EqualTo(1), "une seule lecture de fond, pas une par appel");
        });
    }

    /// <summary>
    ///     Race seen under load (2 reads instead of 1): the failure of the first read was kept after the
    ///     release of its slot; a call arriving between the two launched a background read again. The call is made here at the instant of the
    ///     failure's log, then its background task has time to go off.
    /// </summary>
    private static async Task GetSummaryAsync_WhenACallArrivesAsTheFirstReadFails_ShouldNotStartASecondBackgroundRead()
    {
        var logger = new HookLogger();
        var (service, pbs) = Create(true, Task.FromException<PbsUpdatesDto>(new InvalidOperationException("injoignable")), logger);
        logger.OnLog = () =>
        {
            service.GetSummaryAsync(CancellationToken.None).GetAwaiter().GetResult();
            Thread.Sleep(300);
        };

        await service.GetSummaryAsync(CancellationToken.None);
        ReportsSummaryDto? next = null;
        for (var i = 0; i < 100 && next?.Updates?.Unread is not > 0; i++)
        {
            await Task.Delay(20);
            next = await service.GetSummaryAsync(CancellationToken.None);
        }
        await Task.Delay(300);

        Assert.That((next?.Updates?.Unread, logger.Count, pbs.ReceivedCalls().Count()), Is.EqualTo((1, 1, 1)), "un échec, une seule lecture de fond");
    }

    private static async Task GetSummaryAsync_WhenTheCallerHasNoPbsRight_ShouldNeitherReadNorServeAnyPbs()
    {
        var (service, pbs) = Create(false, Task.FromException<PbsUpdatesDto>(new InvalidOperationException("x")));

        var summary = await service.GetSummaryAsync(CancellationToken.None);

        Assert.That((summary.Updates?.Unread ?? 0, pbs.ReceivedCalls().Count()), Is.EqualTo((0, 0)));
    }

    private static (ReportsService Service, IPbsService Pbs) Create(bool pbsRight, Task<PbsUpdatesDto> read, ILogger<ReportsService>? logger = null, PbsReach? reach = null)
    {
        var scope = Substitute.For<IPbsScope>();
        scope.ReachAsync(Capabilities.Pbs, Arg.Any<CancellationToken>()).Returns(reach ?? PbsReach.Everything);
        var datacenters = Substitute.For<IDatacenterRepository>();
        datacenters.GetAllAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult<IReadOnlyList<DatacenterRecord>>([]));
        var servers = Substitute.For<IPbsServerRepository>();
        servers.GetAllAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult<IReadOnlyList<DatacenterRecord>>(
            [new DatacenterRecord { Id = "p1", Name = "pbs1", ApiUrl = "https://pbs1:8007", TokenId = "t@pbs!x", TokenSecret = "SECRET" }]));
        var pbs = Substitute.For<IPbsService>();
        pbs.GetUpdatesAsync("p1", Arg.Any<CancellationToken>()).Returns(_ => read);
        var access = Substitute.For<IAccessContext>();
        access.Scope(Arg.Any<string>()).Returns(AccessScope.Everything);
        access.Allows(Capabilities.Pbs).Returns(pbsRight);
        var network = Substitute.For<INetworkService>();
        network.GetReportAsync(false, Arg.Any<CancellationToken>()).Returns(Task.FromException<NetworkReportDto>(new InvalidOperationException("pas lu")));
        var decisions = Substitute.For<IHealthDecisionRepository>();
        var settings = Substitute.For<ISettingsService>();
        settings.GetInteger(Arg.Any<SettingDefinition>()).Returns(10);
        settings.GetText(Arg.Any<SettingDefinition>()).Returns("");
        var service = new ReportsService(datacenters, Substitute.For<IToolsService>(), servers, pbs, scope, Substitute.For<IInventoryService>(), Substitute.For<ICephService>(),
            network, access, Substitute.For<IJobRunner>(), settings, decisions, TimeProvider.System, logger ?? NullLogger<ReportsService>.Instance);
        return (service, pbs);
    }

    /// <summary>Log that hands control back to the test at the first line of an unreadable PBS, and counts them.</summary>
    private sealed class HookLogger : ILogger<ReportsService>
    {
        private int _Count;

        public Action? OnLog { get; set; }

        public int Count => _Count;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (formatter(state, exception).Contains("PBS", StringComparison.Ordinal) && Interlocked.Increment(ref _Count) == 1)
                OnLog?.Invoke();
        }
    }
}
