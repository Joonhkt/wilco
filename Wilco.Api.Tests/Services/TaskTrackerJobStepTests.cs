using Entities.Models;
using Entities.Settings;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Auth;
using Wilco.Api.Proxmox;
using Wilco.Api.Services;
using Wilco.Api.Tests.Support;

namespace Wilco.Api.Tests.Services;

/// <summary>A task launched by a job step is born attached to its job, its first broadcast never shows it alone.</summary>
[TestFixture]
public sealed class TaskTrackerJobStepTests
{
    private const string Upid = "UPID:pve-node-01:00001234:00001234:6718A000:qmigrate:100:root@pam:";
    private static readonly AppUser _User = new("user:alice", "alice@example.com", [], null, null);

    [Test]
    public async Task TrackAsync_WhenLaunchedByAJobStep_ShouldBroadcastItAlreadyAttachedToTheJob()
    {
        var (tracker, notifier) = Tracker();
        OperationScope.Job = ("j1", "Maintenance de pve-node-01");
        try
        {
            await tracker.TrackAsync(TestData.Datacenter(), Upid, "Migrer web-01", _User);
        }
        finally
        {
            OperationScope.Job = null;
        }

        await notifier.Received(1).TaskUpdatedAsync(Arg.Is<TaskDto>(t => t.JobId == "j1" && t.JobTitle == "Maintenance de pve-node-01"));
        Assert.That(tracker.GetRecent().Single().JobId, Is.EqualTo("j1"));
    }

    [Test]
    public async Task TrackAsync_WhenLaunchedOutsideAJob_ShouldStayStandalone()
    {
        var (tracker, notifier) = Tracker();

        await tracker.TrackAsync(TestData.Datacenter(), Upid, "Migrer web-01", _User);

        await notifier.Received(1).TaskUpdatedAsync(Arg.Is<TaskDto>(t => t.JobId == null));
    }

    [Test]
    public async Task TrackAsync_WhenLaunchedByABulkAction_ShouldAttachItToTheActionThenCloseItWithOneBellSignal()
    {
        var (tracker, notifier) = Tracker();
        tracker.BeginBulk("b1");
        OperationScope.Bulk = ("b1", "Éteindre 2 VM", 2);
        try
        {
            await tracker.TrackAsync(TestData.Datacenter(), Upid, "Éteindre web-01", _User);
        }
        finally
        {
            OperationScope.Bulk = null;
        }

        await notifier.Received(1).TaskUpdatedAsync(Arg.Is<TaskDto>(t => t.BulkId == "b1" && t.BulkOpen && t.BulkSize == 2 && t.JobId == null));
        Assert.That(tracker.GetRecent().Single().BulkOpen, Is.True);

        await tracker.EndBulkAsync("b1");
        await tracker.EndBulkAsync("b1");

        await notifier.Received(1).TaskUpdatedAsync(Arg.Is<TaskDto>(t => t.BulkId == "b1" && !t.BulkOpen));
        await notifier.Received(1).NotificationsChangedAsync();
        Assert.That(tracker.GetRecent().Single().BulkOpen, Is.False);
    }

    private static (TaskTrackerService Tracker, IHubNotifier Notifier) Tracker()
    {
        var settings = Substitute.For<ISettingsService>();
        settings.GetInteger(Arg.Any<SettingDefinition>()).Returns(100);
        var notifier = Substitute.For<IHubNotifier>();
        var tracker = new TaskTrackerService(Substitute.For<IServiceScopeFactory>(), Substitute.For<IProxmoxClientFactory>(), notifier,
            Substitute.For<IInventoryService>(), Substitute.For<IAuditService>(), TimeProvider.System, settings, NullLogger<TaskTrackerService>.Instance);
        return (tracker, notifier);
    }
}
