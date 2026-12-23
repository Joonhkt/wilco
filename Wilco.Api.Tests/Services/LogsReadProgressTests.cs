using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Modules.Journaux;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>
///     Logs (PO: "for Logs, do like the usage analysis page: put more complete loading indicators"): the read
///     announces its real steps (sources, read of each source, analysis, counting) to the same tracking as the Load report; an unreadable source
///     remains reported on the read step; the page draws them with the same component (LoadingRings), without a copy.
/// </summary>
[TestFixture]
public sealed class LogsReadProgressTests
{
    private readonly AppUser _User = new("u1", "a@b.c", [], null, "request-1");

    [TestCase(false)]
    [TestCase(true)]
    public async Task ReadAsync_WhenReadIdGiven_ShouldReportEveryStepAndKeepAFailedSourceOnTheReadStep(bool sourceFails)
    {
        var progress = new LoadReportProgressStore(TimeProvider.System);
        var service = Service(sourceFails, progress);

        await service.ReadAsync(new LogsQuery { Hours = 24, ReadId = "r-logs" }, _User, CancellationToken.None);

        var snap = progress.Snapshot("r-logs");
        Assert.Multiple(() =>
        {
            Assert.That((snap.Known, snap.Done, snap.Step, snap.Total, snap.Key), Is.EqualTo((true, true, LogReadStepRules.Total, LogReadStepRules.Total, LogReadStepRules.Count)),
                "quatre étapes annoncées, la dernière est le comptage");
            Assert.That(snap.Failed, Is.EqualTo(sourceFails), "une source illisible reste signalée jusqu'à la fin");
            Assert.That(snap.FailedKey, Is.EqualTo(sourceFails ? LogReadStepRules.Read : null), "l'échec est sur l'étape de lecture");
        });
    }

    [Test]
    public async Task ReadAsync_WhenNoReadId_ShouldTrackNothing()
    {
        var progress = new LoadReportProgressStore(TimeProvider.System);

        await Service(false, progress).ReadAsync(new LogsQuery { Hours = 24 }, _User, CancellationToken.None);

        Assert.That(progress.Snapshot("").Known, Is.False);
    }

    [Test]
    public void LogsPage_WhenLoading_ShouldDrawTheSharedRingsWithItsOwnStepsAndARetry()
    {
        var page = ReadSource(Path.Combine(RepositoryRoot(), "Wilco.Web", "Pages", "Logs", "LogsPage.razor"));
        var rings = ReadSource(Path.Combine(RepositoryRoot(), "Wilco.Web", "Pages", "Reports", "LoadingRings.razor"));
        var web = Directory.EnumerateFiles(Path.Combine(RepositoryRoot(), "Wilco.Web", "Pages"), "*.razor", SearchOption.AllDirectories)
            .Where(f => ReadSource(f).Contains("ld-rings", StringComparison.Ordinal)).Select(Path.GetFileName).ToList();

        Assert.Multiple(() =>
        {
            Assert.That(page, Does.Contain("<LoadingRings").And.Contain("GetLogsProgressAsync").And.Contain("OnRetry=\"RefreshAsync\""), "mêmes anneaux, étapes des Journaux, Réessayer");
            Assert.That(page, Does.Contain("readId = _ReadId").And.Contain("ReadId = readId"), "la lecture entière porte l'identifiant que la carte relit");
            foreach (var key in new[] { "LogReadStepRules.Sources", "LogReadStepRules.Read", "LogReadStepRules.Parse", "LogReadStepRules.Count" })
                Assert.That(page, Does.Contain(key), key + " : une étape nommée");
            Assert.That(page, Does.Contain("lg-faded"), "la lecture d'avant reste estompée derrière");
            Assert.That(page, Does.Not.Contain("<LoadingSpinner/>"), "plus de roue seule pour la première lecture");
            Assert.That(rings, Does.Contain("OnRetry.HasDelegate"), "« Réessayer » seulement quand la page le demande");
            Assert.That(web, Is.EqualTo(new[] { "LoadingRings.razor" }), "un seul dessin d'anneaux : pas de copie");
        });
    }

    private static LogsService Service(bool sourceFails, LoadReportProgressStore progress)
    {
        var dc = new DatacenterRecord { Id = "dc1", Name = "Labo", ApiUrl = "https://x", TokenId = "t", TokenSecret = "s" };
        var datacenters = Substitute.For<IDatacenterRepository>();
        datacenters.GetAllAsync(Arg.Any<CancellationToken>()).Returns([dc]);
        var inventory = Substitute.For<IInventoryService>();
        inventory.GetNodesAsync(dc, Arg.Any<CancellationToken>()).Returns([new NodeSummary { DatacenterId = "dc1", DatacenterName = "Labo", Name = "pve1", Status = "online" }]);
        inventory.GetGuestsAsync(dc, Arg.Any<CancellationToken>()).Returns(Array.Empty<GuestSummary>());
        var access = Substitute.For<IAccessContext>();
        access.Scope(Arg.Any<string>()).Returns(AccessScope.Everything);
        var settings = Substitute.For<ISettingsService>();
        settings.GetInteger(Arg.Any<SettingDefinition>()).Returns(c => long.Parse(c.Arg<SettingDefinition>().Default, System.Globalization.CultureInfo.InvariantCulture));
        var store = Substitute.For<ILogStore>();
        store.ReadAsync(Arg.Any<LogSourceDto>(), Arg.Any<DateTimeOffset>(), Arg.Any<AppUser>(), Arg.Any<CancellationToken>(), Arg.Any<LogStoreFilter?>())
            .Returns(sourceFails
                ? new LogStoreRead([], "Droit Sys.Syslog manquant")
                : new LogStoreRead([new LogEntry(DateTimeOffset.UtcNow.AddMinutes(-1), "pve1", LogLineLevel.Error, "disk failed")], null));
        return new LogsService(datacenters, inventory, store, Substitute.For<IDockerService>(), access, Substitute.For<ILogAlertService>(), settings, TimeProvider.System,
            Substitute.For<IHttpContextAccessor>(), new LogReadCache(), progress, new LoadReportEtaStore(settings), NullLogger<LogsService>.Instance);
    }
}
