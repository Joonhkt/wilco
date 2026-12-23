using Entities.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Data;
using Wilco.Api.Services;
using Wilco.Api.Tests.Support;

namespace Wilco.Api.Tests.Services;

/// <summary>Report history: a lasting write failure keeps the time of the first failure (Health says "not written since").</summary>
[TestFixture]
public sealed class ReportHistoryFailureTests
{
    [Test]
    public async Task EchecRepeteGardeLHeureDuPremierEchec()
    {
        var contexts = Substitute.For<IDbContextFactory<WilcoDbContext>>();
        contexts.CreateDbContextAsync(Arg.Any<CancellationToken>()).Returns<Task<WilcoDbContext>>(_ => throw new InvalidOperationException("base indisponible"));
        var first = new DateTimeOffset(2026, 10, 3, 9, 0, 0, TimeSpan.Zero);
        var time = new ManualTimeProvider(first);
        var service = new ReportHistoryService(contexts, Substitute.For<IDatacenterRepository>(), Substitute.For<ISettingsService>(), time, NullLogger<ReportHistoryService>.Instance);
        var run = new ReportRunWrite(ReportHistoryKind.Updates, "dc1", "Paris", first, first, ReportRunStatus.Ok, new Dictionary<string, int> { ["nodes"] = 1 }, "[]");

        service.RecordRun(run);
        await service.FlushAsync();
        time.Advance(TimeSpan.FromHours(30));
        service.RecordRun(run);
        await service.FlushAsync();

        Assert.Multiple(() =>
        {
            Assert.That(service.LastFailure?.At, Is.EqualTo(first), "l'heure du premier échec, pas celle du dernier");
            Assert.That(service.LastFailure?.Error, Is.EqualTo("base indisponible"), "le message, lui, est celui du dernier");
        });
    }
}
