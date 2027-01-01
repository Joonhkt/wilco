using Entities.Models;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>"Follow a task": a task already followed by someone else is only returned to whoever has the right to read it.</summary>
[TestFixture]
public sealed class TaskFollowScopeTests
{
    private const string Upid = "UPID:pve1:00000001:00000001:00000001:qmstart:100:root@pam:";
    private static readonly AppUser _User = new("user:bob", "bob@example.com", [], null, null);

    [Test]
    public void FollowAsync_WhenTaskIsKnownButCallerIsOutOfScope_ShouldRefuseInsteadOfLeakingIt()
    {
        var datacenter = new DatacenterRecord { Id = "dc", Name = "DC", ApiUrl = "https://pve:8006", TokenId = "t@pve!x", TokenSecret = "s" };
        var resolver = Substitute.For<IEndpointResolver>();
        resolver.FindAsync("dc", Arg.Any<CancellationToken>()).Returns(datacenter);
        var tracker = Substitute.For<ITaskTracker>();
        tracker.GetRecent().Returns([new TaskDto
        {
            Upid = Upid, DatacenterId = "dc", DatacenterName = "DC", Node = "pve1", Type = "qmstart", TargetId = "100", ProxmoxUser = "root@pam",
            StartedAt = DateTimeOffset.UtcNow, State = TaskState.Running, RequestedById = "user:alice"
        }]);
        var scope = Substitute.For<IInfraScope>();
        scope.IsCallers("user:alice").Returns(false);
        scope.EnsureTaskAsync(Arg.Any<string>(), Arg.Any<DatacenterRecord>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException(ApiException.Forbidden("hors périmètre")));
        var service = new TaskQueryService(Substitute.For<IDatacenterRepository>(), Substitute.For<IPbsServerRepository>(), Substitute.For<IPbsService>(), resolver,
            Substitute.For<IProxmoxClientFactory>(), tracker, Substitute.For<IAuditService>(), Substitute.For<IAuditRepository>(), Substitute.For<IAccessContext>(),
            scope, Substitute.For<IJobRunner>(), Substitute.For<IInventoryService>(), Substitute.For<ISettingsService>(), Substitute.For<ITaskArchiveStore>(),
            Substitute.For<IGuestOperationsService>(), TimeProvider.System, NullLogger<TaskQueryService>.Instance, null!);

        Assert.That(() => service.FollowAsync("dc", Upid, _User, CancellationToken.None), Throws.InstanceOf<ApiException>());
    }

    /// <summary>Security: after 20 slices, the marker of the Tasks page came from a hidden task and showed its UPID.</summary>
    [Test]
    public void Hide_WhenTheCursorIsAHiddenTask_ShouldNeverShowItsUpidAndComeBackAtTheNextRead()
    {
        var cursor = new TaskCursor(1_700_000_000, Upid);

        var hidden = TaskCursorProtection.Hide(cursor);

        Assert.Multiple(() =>
        {
            Assert.That(hidden.Upid, Does.Not.Contain("pve1").And.Not.Contain("qmstart").And.Not.Contain("root@pam"));
            Assert.That(TaskCursorProtection.Reveal(hidden), Is.EqualTo(cursor));
            Assert.That(TaskCursorProtection.Reveal(hidden with { Upid = "~forgé" }), Is.EqualTo(cursor with { Upid = "" }));
            Assert.That(TaskCursorProtection.Reveal(cursor), Is.EqualTo(cursor), "repère d'une tâche vue : inchangé");
        });
    }
}
