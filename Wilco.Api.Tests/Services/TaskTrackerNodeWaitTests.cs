using Wilco.Connecteur.Proxmox;
using Entities.Models;
using Entities.Settings;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Proxmox;
using Wilco.Api.Services;
using Wilco.Api.Tests.Support;
using Wilco.FakePve;

namespace Wilco.Api.Tests.Services;

/// <summary>
///     Task whose node goes down during the follow-up, against the fake Proxmox: the follow-up waits for the node (in yellow on the job
///     step), rereads it on its return with the real outcome of the task; a node that does not come back, or a task not found, ends in a
///     failure that can be retried.
/// </summary>
[TestFixture]
public sealed class TaskTrackerNodeWaitTests
{
    private const string Node = "pve-node-03";
    private const int WaitMaxMinutes = 30;
    private static readonly AppUser _User = new("user:alice", "alice@example.com", [], null, null);

    private WebApplication _Fake = null!;
    private FakePveState _State = null!;
    private ProxmoxClientFactory _Factory = null!;
    private ServiceProvider _Services = null!;
    private ManualTimeProvider _Time = null!;
    private DatacenterRecord _Datacenter = null!;

    [SetUp]
    public async Task SetUp()
    {
        var options = new FakePveOptions
        {
            ClusterName = "pve-test", Seed = 1, NodeCount = 3, TokenId = "manager@pve!test", TokenSecret = "secret", TaskDuration = TimeSpan.FromMilliseconds(400)
        };
        _Fake = FakePveApp.Build(options, configure: builder => builder.WebHost.UseTestServer());
        await _Fake.StartAsync();
        _State = _Fake.Services.GetRequiredService<FakePveState>();
        _Datacenter = TestData.Datacenter(protection: DatacenterProtection.Test);
        var resolver = Substitute.For<IEndpointResolver>();
        resolver.AllAsync(Arg.Any<CancellationToken>()).Returns([_Datacenter]);
        _Services = new ServiceCollection().AddSingleton(resolver).BuildServiceProvider();
        _Time = new ManualTimeProvider(DateTimeOffset.UtcNow);

        var handlers = Substitute.For<IProxmoxHttpHandlerFactory>();
        handlers.Create(Arg.Any<ProxmoxConnection>(), Arg.Any<CertificateCapture?>()).Returns(_ => _Fake.GetTestServer().CreateHandler());
        var settings = Substitute.For<ISettingsService>();
        settings.GetInteger(ProxmoxSettings.CallTimeoutSeconds).Returns(20);
        settings.GetInteger(SecuritySettings.ArmingMinutes).Returns(30);
        _Factory = new ProxmoxClientFactory(handlers, new ArmingService(TimeProvider.System, settings), Substitute.For<ITokenArmingGrants>(),
            Substitute.For<IDatacenterRepository>(), Substitute.For<IPbsServerRepository>(), settings, TimeProvider.System, NullLoggerFactory.Instance);
    }

    [TearDown]
    public async Task TearDown()
    {
        _Factory.Dispose();
        await _Services.DisposeAsync();
        await _Fake.DisposeAsync();
    }

    [Test]
    public async Task PollAsync_WhenTheNodeIsCutOffThenBack_ShouldWaitForItThenFinishWithTheRealOutcome()
    {
        var tracker = Tracker();
        var upid = await StartTaskAsync(tracker);
        var waits = new List<TaskNodeWait?>();
        await tracker.WatchNodeAsync(upid, wait =>
        {
            waits.Add(wait);
            return Task.CompletedTask;
        });

        _State.CutNetwork(Node);
        await tracker.PollAsync(CancellationToken.None);
        var during = tracker.GetRecent().Single();
        // The node is still running: the task finishes during the cut, its outcome is read on return.
        await Task.Delay(600);
        _Time.Advance(TimeSpan.FromMinutes(10));
        await tracker.PollAsync(CancellationToken.None);
        var stillWaiting = tracker.GetRecent().Single();
        _State.CutNetwork(Node, cut: false);
        _Time.Advance(TimeSpan.FromMinutes(1));
        await tracker.PollAsync(CancellationToken.None);
        var after = tracker.GetRecent().Single();

        Assert.Multiple(() =>
        {
            Assert.That(during.State, Is.EqualTo(TaskState.Running), "nœud muet : la tâche est attendue, pas abandonnée");
            Assert.That(waits[0], Is.Not.Null, "l'étape du job passe en jaune");
            Assert.That(waits[0]!.Node, Is.EqualTo(Node));
            Assert.That(waits[0]!.Deadline - waits[0]!.Since, Is.EqualTo(TimeSpan.FromMinutes(WaitMaxMinutes)), "durée maximale des opérations en attente");
            Assert.That(stillWaiting.State, Is.EqualTo(TaskState.Running), "avant l'échéance, l'attente continue");
            Assert.That(waits[^1], Is.Null, "nœud de retour : l'étape quitte le jaune");
            Assert.That(after.State, Is.EqualTo(TaskState.Ok), "vraie issue, relue par l'UPID");
            Assert.That(after.Lost, Is.False);
        });
    }

    [Test]
    public async Task PollAsync_WhenTheNodeIsShutDownThenPoweredOn_ShouldFinishInErrorWithRetryOffered()
    {
        var tracker = Tracker();
        var upid = await StartTaskAsync(tracker);

        _State.NodeCommand(Node, "shutdown");
        await tracker.PollAsync(CancellationToken.None);
        var during = tracker.GetRecent().Single();
        _State.PowerOn(Node);
        _Time.Advance(TimeSpan.FromMinutes(3));
        await tracker.PollAsync(CancellationToken.None);
        var after = tracker.GetRecent().Single(t => t.Upid == upid);

        Assert.Multiple(() =>
        {
            Assert.That(during.State, Is.EqualTo(TaskState.Running), "nœud éteint : attendu");
            Assert.That(after.State, Is.EqualTo(TaskState.Error), "la tâche est morte avec le nœud : son issue réelle");
            Assert.That(after.ExitStatus, Does.Contain("coupée par l'arrêt du nœud").And.Contain("unexpected status"));
            Assert.That(after.Lost, Is.True, "« Relancer la tâche » proposé");
        });
    }

    [Test]
    public async Task PollAsync_WhenTheNodeNeverComesBack_ShouldFinishInErrorAtTheDeadlineWithRetryOffered()
    {
        var tracker = Tracker();
        await StartTaskAsync(tracker);

        _State.NodeCommand(Node, "shutdown");
        await tracker.PollAsync(CancellationToken.None);
        _Time.Advance(TimeSpan.FromMinutes(WaitMaxMinutes - 1));
        await tracker.PollAsync(CancellationToken.None);
        var beforeDeadline = tracker.GetRecent().Single();
        _Time.Advance(TimeSpan.FromMinutes(2));
        await tracker.PollAsync(CancellationToken.None);
        var after = tracker.GetRecent().Single();

        Assert.Multiple(() =>
        {
            Assert.That(beforeDeadline.State, Is.EqualTo(TaskState.Running));
            Assert.That(after.State, Is.EqualTo(TaskState.Error), "jamais comptée réussie");
            Assert.That(after.ExitStatus, Does.Contain(Node).And.Contain("issue inconnue").And.Contain("relancez la tâche"));
            Assert.That(after.Lost, Is.True);
        });
    }

    [Test]
    public async Task PollAsync_WhenTheTaskIsUnknownToItsNode_ShouldFinishInErrorWithRetryOffered()
    {
        var tracker = Tracker();
        await tracker.TrackAsync(_Datacenter, $"UPID:{Node}:00001234:00001234:6718A000:qmstart:100:root@pam:", "Démarrage de web-01", _User);

        await tracker.PollAsync(CancellationToken.None);
        var after = tracker.GetRecent().Single();

        Assert.Multiple(() =>
        {
            Assert.That(after.State, Is.EqualTo(TaskState.Error));
            Assert.That(after.ExitStatus, Does.Contain("introuvable"));
            Assert.That(after.Lost, Is.True);
        });
    }

    /// <summary>Reboot of a VM of the node, followed as from the application.</summary>
    private async Task<string> StartTaskAsync(TaskTrackerService tracker)
    {
        var guest = _State.Resources().First(r => r["type"] is "qemu" && (string?)r["node"] == Node && (string?)r["status"] == "running");
        var vmId = Convert.ToInt32(guest["vmid"], System.Globalization.CultureInfo.InvariantCulture);
        var upid = _State.Power(_State.Guest(Node, "qemu", vmId), "reboot", 60);
        await tracker.TrackAsync(_Datacenter, upid, "Redémarrage", _User);
        return upid;
    }

    private TaskTrackerService Tracker()
    {
        var settings = Substitute.For<ISettingsService>();
        settings.GetInteger(Arg.Any<SettingDefinition>()).Returns(call => call.Arg<SettingDefinition>().Key switch
        {
            var key when key == OperationsSettings.LockWaitMaxMinutes.Key => WaitMaxMinutes,
            var key when key == OperationsSettings.LockWaitPollSeconds.Key => 15,
            var key when key == TasksSettings.TrackerMaxFailures.Key => 3,
            var key when key == TasksSettings.InventoryRefreshSeconds.Key => 0,
            _ => 100
        });
        return new TaskTrackerService(_Services.GetRequiredService<IServiceScopeFactory>(), _Factory, Substitute.For<IHubNotifier>(),
            Substitute.For<IInventoryService>(), Substitute.For<IAuditService>(), _Time, settings, NullLogger<TaskTrackerService>.Instance);
    }
}
