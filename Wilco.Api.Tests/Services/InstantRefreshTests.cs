using Entities.Constants;
using Entities.Models;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Hubs;
using Wilco.Api.Proxmox;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>Bell and Inventory refresh immediately (pushed signal, expected power state).</summary>
[TestFixture]
public sealed class InstantRefreshTests
{
    private static GuestSummary Guest(string status) => new()
    {
        DatacenterId = "dc1", DatacenterName = "Paris", VmId = 100, Name = "web", Node = "pve1", Status = status, Type = GuestType.Qemu
    };

    private static JobDto Job(JobState state) => new()
    {
        Id = "j1", Tool = "t", Title = "Titre", DatacenterId = "dc1", DatacenterName = "Paris", RequestedBy = "alice", State = state
    };

    private static (HubNotifier Notifier, IProxmoxHubClient All) Notifier()
    {
        var all = Substitute.For<IProxmoxHubClient>();
        var clients = Substitute.For<IHubClients<IProxmoxHubClient>>();
        clients.All.Returns(all);
        clients.Groups(Arg.Any<IReadOnlyList<string>>()).Returns(Substitute.For<IProxmoxHubClient>());
        clients.User(Arg.Any<string>()).Returns(Substitute.For<IProxmoxHubClient>());
        var hub = Substitute.For<IHubContext<ProxmoxHub, IProxmoxHubClient>>();
        hub.Clients.Returns(clients);
        return (new HubNotifier(hub, null!, null!, NullLogger<HubNotifier>.Instance), all);
    }

    [Test]
    public async Task TaskUpdatedAsync_WhenTheTaskIsFinished_ShouldTellEveryFrontToReadTheBell()
    {
        var (notifier, all) = Notifier();
        var running = new TaskDto { Upid = "u", DatacenterId = "dc1", DatacenterName = "Paris", Node = "pve1", State = TaskState.Running };

        await notifier.TaskUpdatedAsync(running);
        await all.DidNotReceive().NotificationsChanged();
        await notifier.TaskUpdatedAsync(running with { State = TaskState.Error });

        await all.Received(1).NotificationsChanged();
    }

    [Test]
    public async Task TaskUpdatedAsync_WhenTheFinishedTaskIsAStepOfAJob_ShouldNotTellTheFrontsToReadTheBell()
    {
        // A job step raises nothing, the job does it at its end (JobUpdatedAsync).
        var (notifier, all) = Notifier();
        var step = new TaskDto { Upid = "u", DatacenterId = "dc1", DatacenterName = "Paris", Node = "pve1", State = TaskState.Error, JobId = "j1" };

        await notifier.TaskUpdatedAsync(step);

        await all.DidNotReceive().NotificationsChanged();
    }

    [Test]
    public async Task TaskUpdatedAsync_WhenTheFinishedTaskIsAPartOfABulkAction_ShouldNotTellTheFrontsToReadTheBell()
    {
        var (notifier, all) = Notifier();
        var part = new TaskDto { Upid = "u", DatacenterId = "dc1", DatacenterName = "Paris", Node = "pve1", State = TaskState.Error, BulkId = "b1" };

        await notifier.TaskUpdatedAsync(part);

        await all.DidNotReceive().NotificationsChanged();
    }

    [Test]
    public async Task JobUpdatedAsync_WhenTheJobIsNoLongerRunning_ShouldTellEveryFrontToReadTheBell()
    {
        var (notifier, all) = Notifier();

        await notifier.JobUpdatedAsync(Job(JobState.Running));
        await all.DidNotReceive().NotificationsChanged();
        await notifier.JobUpdatedAsync(Job(JobState.Error));

        await all.Received(1).NotificationsChanged();
    }

    [Test]
    public async Task InfraStatusChangedAsync_ShouldTellEveryFrontToReadTheBell()
    {
        var (notifier, all) = Notifier();

        await notifier.InfraStatusChangedAsync();

        await all.Received(1).InfraStatusChanged();
        await all.Received(1).NotificationsChanged();
    }

    [Test]
    public void Apply_WhenAPowerTaskEndedButProxmoxLags_ShouldShowTheNewStateUntilProxmoxAgrees()
    {
        var names = new KnownGuestNames(TimeProvider.System, () => TimeSpan.FromMinutes(5));
        names.MarkPower("dc1", 100, GuestStatuses.Stopped);

        Assert.Multiple(() =>
        {
            Assert.That(names.Apply([Guest("running")])[0].Status, Is.EqualTo("stopped"), "Proxmox dit encore en marche");
            Assert.That(names.Apply([Guest("stopped")])[0].Status, Is.EqualTo("stopped"), "Proxmox a rattrapé : marque retirée");
            Assert.That(names.Apply([Guest("running")])[0].Status, Is.EqualTo("running"), "marque retirée : redémarrée ailleurs, la liste de Proxmox reprend la main");
        });
    }
}
