using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Services;
using Wilco.Api.Tests.Support;

namespace Wilco.Api.Tests.Services;

/// <summary>Two clusters may give the same task identifier: the person who launched the task of one is not the author of that of the other.</summary>
[TestFixture]
public sealed class TaskAuthorTests
{
    private const string Followed = "UPID:n1:00000001:00000001:6A000001:qmstart:101:wilco@pve:";
    private const string Audited = "UPID:n1:00000002:00000002:6A000002:qmstart:102:wilco@pve:";

    [Test]
    public async Task GetRecentAsync_WhenTwoClustersHaveTheSameTaskIdentifier_ShouldGiveTheAuthorToTheRightOneOnly()
    {
        DatacenterRecord Datacenter(string id) => new() { Id = id, Name = id, ApiUrl = "http://pve.test:8006", TokenId = "wilco@pve!wilco", TokenSecret = "s" };
        var routes = new PveRoutes(new Dictionary<string, string>
        {
            ["cluster/tasks"] = $$"""[{"upid":"{{Followed}}","node":"n1","status":"OK","endtime":1778384900},{"upid":"{{Audited}}","node":"n1","status":"OK","endtime":1778384900}]"""
        });
        var repository = Substitute.For<IDatacenterRepository>();
        repository.GetAllAsync(Arg.Any<CancellationToken>()).Returns([Datacenter("dc1"), Datacenter("dc2")]);
        var access = Substitute.For<IAccessContext>();
        access.Scope(Arg.Any<string>()).Returns(AccessScope.Everything);
        var tracker = Substitute.For<ITaskTracker>();
        tracker.GetRecent().Returns([
            new TaskDto { Upid = Followed, DatacenterId = "dc1", DatacenterName = "dc1", Node = "n1", Type = "qmstart", RequestedBy = "alice@x", RequestedById = "alice", State = TaskState.Ok }
        ]);
        var audit = Substitute.For<IAuditRepository>();
        audit.FindLaunchesByUpidsAsync(Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<CancellationToken>()).Returns(new Dictionary<string, AuditEntryDto>
        {
            [Audited] = new() { UserEmail = "bob@x", UserId = "bob", DatacenterId = "dc1" }
        });
        var scope = Substitute.For<IInfraScope>();
        scope.FilterTasksAsync(Arg.Any<IReadOnlyList<TaskDto>>(), Arg.Any<CancellationToken>()).Returns(call => call.Arg<IReadOnlyList<TaskDto>>());
        scope.ScrubAsync(Arg.Any<IReadOnlyList<TaskDto>>(), Arg.Any<CancellationToken>()).Returns(call => call.Arg<IReadOnlyList<TaskDto>>());
        var jobs = Substitute.For<IJobRunner>();
        jobs.LinkTasksAsync(Arg.Any<IReadOnlyList<TaskDto>>(), Arg.Any<CancellationToken>()).Returns(call => call.Arg<IReadOnlyList<TaskDto>>());
        var archive = Substitute.For<ITaskArchiveStore>();
        archive.PageAsync(Arg.Any<TaskArchiveQuery>(), Arg.Any<CancellationToken>()).Returns([]);
        var pbs = Substitute.For<IPbsServerRepository>();
        pbs.GetAllAsync(Arg.Any<CancellationToken>()).Returns([]);
        var settings = Substitute.For<ISettingsService>();
        settings.GetInteger(Arg.Any<SettingDefinition>()).Returns(50);
        var service = new TaskQueryService(repository, pbs, Substitute.For<IPbsService>(), Substitute.For<IEndpointResolver>(), routes.Factory(), tracker,
            Substitute.For<IAuditService>(), audit, access, scope, jobs, Substitute.For<IInventoryService>(), settings, archive, Substitute.For<IGuestOperationsService>(),
            TimeProvider.System, NullLogger<TaskQueryService>.Instance, null!);

        var tasks = await service.GetRecentAsync(null, CancellationToken.None);

        Assert.That(tasks.Select(t => (t.DatacenterId, t.Upid, t.RequestedBy)), Is.EquivalentTo(new[]
        {
            ("dc1", Followed, "alice@x"), ("dc1", Audited, "bob@x"), ("dc2", Followed, (string?)null), ("dc2", Audited, null)
        }));
    }
}
