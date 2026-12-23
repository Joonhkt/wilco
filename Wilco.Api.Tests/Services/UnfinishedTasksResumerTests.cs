using Entities.Models;
using Entities.Settings;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Services;
using Wilco.Api.Tests.Support;

namespace Wilco.Api.Tests.Services;

/// <summary>After a restart, the tasks left "running" are followed again, with their author and their number.</summary>
[TestFixture]
public sealed class UnfinishedTasksResumerTests
{
    [Test]
    public async Task ResumeAsync_WhenATaskWasRunningBeforeTheRestart_ShouldTrackItAgainWithItsAuthorAndNumber()
    {
        var dc = TestData.Datacenter("dc-a");
        var audit = Substitute.For<IAuditRepository>();
        audit.GetUnfinishedTasksAsync(Arg.Any<DateTimeOffset>(), Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(
        [
            new AuditEntryDto
            {
                Id = 1, UserId = "user:cdurand", UserEmail = "chloe.durand@example.com", Action = AuditActions.Restore, EntityName = "compta2", DatacenterId = dc.Id,
                Upid = "UPID:pve1:00001234:00005678:6710F000:qmrestore:104:wilco@pve!app:", OperationNumber = "26A-42"
            },
            new AuditEntryDto { Id = 2, UserEmail = "x@example.com", DatacenterId = "disparu", Upid = "UPID:pve9:1:1:1:qmstart:105:wilco@pve!app:" }
        ]);
        var datacenters = Substitute.For<IDatacenterRepository>();
        datacenters.GetAllAsync(Arg.Any<CancellationToken>()).Returns([dc]);
        var pbs = Substitute.For<IPbsServerRepository>();
        pbs.GetAllAsync(Arg.Any<CancellationToken>()).Returns([]);
        var tracker = Substitute.For<ITaskTracker>();
        tracker.GetRecent().Returns([]);
        var settings = Substitute.For<ISettingsService>();
        settings.GetInteger(TasksSettings.ResumeDays).Returns(2);
        var resumer = new UnfinishedTasksResumer(audit, datacenters, pbs, tracker, settings, new ManualTimeProvider(DateTimeOffset.UtcNow),
            NullLogger<UnfinishedTasksResumer>.Instance);

        var count = await resumer.ResumeAsync(CancellationToken.None);

        Assert.That(count, Is.EqualTo(1), "le datacenter disparu est passé");
        await tracker.Received(1).TrackAsync(dc, "UPID:pve1:00001234:00005678:6710F000:qmrestore:104:wilco@pve!app:", Arg.Is<string>(d => d.Contains("compta2")),
            Arg.Is<AppUser>(u => u.Email == "chloe.durand@example.com"), Arg.Any<HaMigrationFollowUp?>(), "26A-42");
    }
}
