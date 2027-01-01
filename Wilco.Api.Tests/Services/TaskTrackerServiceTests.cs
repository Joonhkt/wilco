using Wilco.Connecteur.Proxmox;
using System.Net;
using Entities.Models;
using Entities.Settings;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using Wilco.Api.Services;
using Wilco.Api.Tests.Support;

namespace Wilco.Api.Tests.Services;

/// <summary>Follow-up of Proxmox tasks, without Proxmox: an unexpected error does not break the batch, the audit is up to date when the task is
/// seen finished.</summary>
[TestFixture]
public sealed class TaskTrackerServiceTests
{
    private const string Upid = "UPID:pve1:00000001:00000001:00000001:qmstart:100:root@pam:";
    private static readonly AppUser _User = new("user:alice", "alice@example.com", [], null, null);

    private IAuditService _Audit = null!;
    private IProxmoxClientFactory _Clients = null!;
    private ServiceProvider _Services = null!;
    private readonly List<ProxmoxClientFactory> _Factories = [];

    [SetUp]
    public void SetUp()
    {
        _Audit = Substitute.For<IAuditService>();
        _Clients = Substitute.For<IProxmoxClientFactory>();
        var resolver = Substitute.For<IEndpointResolver>();
        resolver.AllAsync(Arg.Any<CancellationToken>()).Returns([TestData.Datacenter()]);
        _Services = new ServiceCollection().AddSingleton(resolver).BuildServiceProvider();
    }

    [TearDown]
    public void TearDown()
    {
        _Services.Dispose();
        foreach (var factory in _Factories)
            factory.Dispose();
        _Factories.Clear();
    }

    [Test]
    public async Task AllRules()
    {
        await Scenarios.RunEachAsync(
            SetUp,
            TearDown,
            ("PollAsync_WhenTheTaskEnds_ShouldCompleteTheAuditBeforeShowingItFinished", PollAsync_WhenTheTaskEnds_ShouldCompleteTheAuditBeforeShowingItFinished),
            ("PollAsync_WhenTheAuditFailsOnce_ShouldFinishTheTaskAtTheNextPoll", PollAsync_WhenTheAuditFailsOnce_ShouldFinishTheTaskAtTheNextPoll),
            ("PollAsync_WhenTheAuditNeverAnswers_ShouldEndTheTaskAnyway", PollAsync_WhenTheAuditNeverAnswers_ShouldEndTheTaskAnyway),
            ("PollAsync_WhenReadingFailsWithAnUnexpectedError_ShouldGiveUpThatTaskWithoutBreakingThePoll", PollAsync_WhenReadingFailsWithAnUnexpectedError_ShouldGiveUpThatTaskWithoutBreakingThePoll),
            ("ReportLocalAsync_WhenCalledTwiceInsideTheInterval_ShouldPushTheFirstProgressOnly", ReportLocalAsync_WhenCalledTwiceInsideTheInterval_ShouldPushTheFirstProgressOnly),
            ("GetRecent_WhenAFinishedTaskIsTrackedAgain_ShouldListItOnce", GetRecent_WhenAFinishedTaskIsTrackedAgain_ShouldListItOnce),
            ("PollAsync_WhenTheTaskEnds_ShouldTellItsRequesterToReadTheInventoryAgain", PollAsync_WhenTheTaskEnds_ShouldTellItsRequesterToReadTheInventoryAgain),
            ("BeginLocalAsync_WhenATargetIsGiven_ShouldKeepItOnTheLocalTask", BeginLocalAsync_WhenATargetIsGiven_ShouldKeepItOnTheLocalTask),
            ("ReportLocalAsync_WhenTheBarIsClosedOrUnknown_ShouldDoNothing", ReportLocalAsync_WhenTheBarIsClosedOrUnknown_ShouldDoNothing),
            ("PollAsync_WhenADeleteOrConfigTaskEnds_ShouldSendInventoryChangedAtOnce", PollAsync_WhenADeleteOrConfigTaskEnds_ShouldSendInventoryChangedAtOnce),
            ("PollAsync_WhenAPowerTaskEnds_ShouldShowTheNewStateWithoutWaitingForProxmox", PollAsync_WhenAPowerTaskEnds_ShouldShowTheNewStateWithoutWaitingForProxmox),
            ("WaitAsync_WhenTheTaskIsAlreadyOver_ShouldAnswerAndKeepNoWaiter", WaitAsync_WhenTheTaskIsAlreadyOver_ShouldAnswerAndKeepNoWaiter),
            ("WaitAsync_WhenTheTaskWasStopped_ShouldFailForTheWaiterAndStayInterruptedInTheList", WaitAsync_WhenTheTaskWasStopped_ShouldFailForTheWaiterAndStayInterruptedInTheList),
            ("WaitAsync_WhenTheTaskIsUnknown_ShouldRefuseAtOnceAndKeepNoWaiter", WaitAsync_WhenTheTaskIsUnknown_ShouldRefuseAtOnceAndKeepNoWaiter),
            ("WaitAsync_WhenOneOfTwoWaitersIsCancelled_ShouldKeepTheOtherAndForgetTheLast", WaitAsync_WhenOneOfTwoWaitersIsCancelled_ShouldKeepTheOtherAndForgetTheLast),
            ("WaitAsync_WhenTwoServersGiveTheSameUpid_ShouldGiveEachJobItsOwnEnd", WaitAsync_WhenTwoServersGiveTheSameUpid_ShouldGiveEachJobItsOwnEnd),
            ("PollAsync_WhenTheSameUpidComesFromAnotherServerMeanwhile_ShouldNotEndItToo", PollAsync_WhenTheSameUpidComesFromAnotherServerMeanwhile_ShouldNotEndItToo));

        // <summary>Two PBS of the same name, copied from the same image and started together, number their tasks alike.</summary>
        async Task WaitAsync_WhenTwoServersGiveTheSameUpid_ShouldGiveEachJobItsOwnEnd()
        {
            _Clients.CreateReader(Arg.Any<DatacenterRecord>()).Returns(_ => Reader("{\"data\":{\"status\":\"stopped\",\"exitstatus\":\"OK\"}}"));
            var tracker = Tracker(maxFailures: 3, Substitute.For<IHubNotifier>());

            // The first server was removed since, the second is there.
            var removed = await InJobAsync(tracker, "removed", "dc0");
            var kept = await InJobAsync(tracker, "kept", "dc1");
            await tracker.PollAsync(CancellationToken.None);
            var late = await InJobAsync(tracker, "removed", null);

            var recent = tracker.GetRecent().Select(t => (t.DatacenterId, t.JobId, t.State));
            Assert.Multiple(async () =>
            {
                Assert.That((await removed.End.WaitAsync(TimeSpan.FromSeconds(10))).State, Is.EqualTo(TaskState.Error));
                Assert.That((await kept.End.WaitAsync(TimeSpan.FromSeconds(10))).State, Is.EqualTo(TaskState.Ok));
                Assert.That((await late.End.WaitAsync(TimeSpan.FromSeconds(10))).State, Is.EqualTo(TaskState.Error), "asked once both are over");
                Assert.That(recent, Is.EquivalentTo(new[] { ("dc0", (string?)"removed", TaskState.Error), ("dc1", "kept", TaskState.Ok) }));
                Assert.That(tracker.PendingWaiters, Is.Zero);
            });
        }

        async Task PollAsync_WhenTheSameUpidComesFromAnotherServerMeanwhile_ShouldNotEndItToo()
        {
            _Clients.CreateReader(Arg.Any<DatacenterRecord>()).Returns(_ => Reader("{\"data\":{\"status\":\"stopped\",\"exitstatus\":\"OK\"}}"));
            var written = new TaskCompletionSource();
            _Audit.CompleteTaskAsync(Upid, TaskState.Error, Arg.Any<string?>()).Returns(written.Task);
            var tracker = Tracker(maxFailures: 3, Substitute.For<IHubNotifier>());

            await InJobAsync(tracker, "removed", "dc0");
            var ending = tracker.PollAsync(CancellationToken.None);
            var kept = await InJobAsync(tracker, "kept", "dc1");
            written.SetResult();
            await ending;
            await tracker.PollAsync(CancellationToken.None);

            var end = await kept.End.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.That((end.State, end.ExitStatus, end.DatacenterId), Is.EqualTo((TaskState.Ok, "OK", "dc1")));
        }

        // As a step of this job: what it starts on this server (null: nothing more), then its wait.
        static async Task<(Task<TaskDto> End, string Job)> InJobAsync(TaskTrackerService tracker, string job, string? server)
        {
            OperationScope.Job = (job, job);
            if (server is not null)
                await tracker.TrackAsync(TestData.Datacenter(server), Upid, "Vérifier", _User);
            return (tracker.WaitAsync(Upid, CancellationToken.None), job);
        }

        // <summary>A wait on a task never followed stayed in memory and never ended (CancellationToken.None).</summary>
        Task WaitAsync_WhenTheTaskIsUnknown_ShouldRefuseAtOnceAndKeepNoWaiter()
        {
            var tracker = Tracker(maxFailures: 3, Substitute.For<IHubNotifier>());

            var wait = tracker.WaitAsync(Upid, CancellationToken.None);

            Assert.Multiple(() =>
            {
                Assert.That(wait.IsFaulted, Is.True, "refusée tout de suite");
                Assert.That(wait.Exception?.InnerException, Is.TypeOf<ApiException>());
                Assert.That(tracker.PendingWaiters, Is.Zero);
            });
            return Task.CompletedTask;
        }

        // <summary>A cancelled wait (timeout of a step) left its entry until the end of the task, or forever.</summary>
        async Task WaitAsync_WhenOneOfTwoWaitersIsCancelled_ShouldKeepTheOtherAndForgetTheLast()
        {
            _Clients.CreateReader(Arg.Any<DatacenterRecord>()).Returns(_ => Reader("{\"data\":{\"status\":\"running\"}}"));
            var tracker = Tracker(maxFailures: 3, Substitute.For<IHubNotifier>());
            await tracker.TrackAsync(TestData.Datacenter(), Upid, "Démarrer", _User);
            using var first = new CancellationTokenSource();
            using var second = new CancellationTokenSource();
            var a = tracker.WaitAsync(Upid, first.Token);
            var b = tracker.WaitAsync(Upid, second.Token);

            await first.CancelAsync();
            var oneLeft = tracker.PendingWaiters;
            await second.CancelAsync();

            Assert.Multiple(() =>
            {
                Assert.That(a.IsCanceled && b.IsCanceled, Is.True);
                Assert.That(oneLeft, Is.EqualTo(1), "l'autre attente garde l'entrée");
                Assert.That(tracker.PendingWaiters, Is.Zero, "la dernière partie l'oublie");
            });
        }

        // <summary>A stopped copy was taken for a finished one: the original ISO was deleted after it.</summary>
        async Task WaitAsync_WhenTheTaskWasStopped_ShouldFailForTheWaiterAndStayInterruptedInTheList()
        {
            _Clients.CreateReader(Arg.Any<DatacenterRecord>()).Returns(_ => Reader("{\"data\":{\"status\":\"stopped\",\"exitstatus\":\"interrupted by signal\"}}"));
            var tracker = Tracker(maxFailures: 3, Substitute.For<IHubNotifier>());
            await tracker.TrackAsync(TestData.Datacenter(), Upid, "Copie", _User);
            var during = tracker.WaitAsync(Upid, CancellationToken.None);
            await tracker.PollAsync(CancellationToken.None);

            var states = new[] { (await during).State, (await tracker.WaitAsync(Upid, CancellationToken.None)).State, tracker.GetRecent().Single(t => t.Upid == Upid).State };
            Assert.That(states, Is.EqualTo(new[] { TaskState.Error, TaskState.Error, TaskState.Warning }));
        }

        // <summary>A wait requested after the end (maintenance step that rereads a finished task) stayed in memory forever.</summary>
        async Task WaitAsync_WhenTheTaskIsAlreadyOver_ShouldAnswerAndKeepNoWaiter()
        {
            _Clients.CreateReader(Arg.Any<DatacenterRecord>()).Returns(_ => Reader("{\"data\":{\"status\":\"stopped\",\"exitstatus\":\"OK\"}}"));
            var tracker = Tracker(maxFailures: 3, Substitute.For<IHubNotifier>());
            await tracker.TrackAsync(TestData.Datacenter(), Upid, "Démarrer", _User);
            var during = tracker.WaitAsync(Upid, CancellationToken.None);
            await tracker.PollAsync(CancellationToken.None);

            var after = await tracker.WaitAsync(Upid, CancellationToken.None);
            var again = await tracker.WaitAsync(Upid, CancellationToken.None);

            Assert.Multiple(() =>
            {
                Assert.That(during.IsCompletedSuccessfully, Is.True);
                Assert.That(after.State, Is.EqualTo(TaskState.Ok));
                Assert.That(again.Upid, Is.EqualTo(Upid));
                Assert.That(tracker.PendingWaiters, Is.Zero);
            });
        }

        // <summary>Any action that changes the Inventory list (deletion, spec change…) makes it reread as soon as its task ends.</summary>
        async Task PollAsync_WhenADeleteOrConfigTaskEnds_ShouldSendInventoryChangedAtOnce()
        {
            _Clients.CreateReader(Arg.Any<DatacenterRecord>()).Returns(_ => Reader("{\"data\":{\"status\":\"stopped\",\"exitstatus\":\"OK\"}}"));
            foreach (var type in new[] { "qmdestroy", "vzdestroy", "resize", "qmmove", "qmigrate", "qmclone" })
            {
                var notifier = Substitute.For<IHubNotifier>();
                var tracker = Tracker(maxFailures: 3, notifier);
                await tracker.TrackAsync(TestData.Datacenter(), $"UPID:pve1:00000001:00000001:00000001:{type}:100:root@pam:", "Geste", _User);

                await tracker.PollAsync(CancellationToken.None);

                await notifier.Received(1).InventoryChangedAsync(TestData.Datacenter().Id);
            }
        }

        async Task PollAsync_WhenAPowerTaskEnds_ShouldShowTheNewStateWithoutWaitingForProxmox()
        {
            foreach (var (type, exit, expected) in new[]
                     {
                         ("qmstart", "OK", "running"), ("vzstart", "OK", "running"), ("qmshutdown", "OK", "stopped"), ("qmstop", "WARNINGS: 1", "stopped"),
                         ("qmstart", "start failed", null), ("qmdestroy", "OK", null), ("qmreboot", "OK", null)
                     })
            {
                _Clients.CreateReader(Arg.Any<DatacenterRecord>()).Returns(_ => Reader($"{{\"data\":{{\"status\":\"stopped\",\"exitstatus\":\"{exit}\"}}}}"));
                var inventory = Substitute.For<IInventoryService>();
                var tracker = Tracker(maxFailures: 3, inventory: inventory);
                await tracker.TrackAsync(TestData.Datacenter(), $"UPID:pve1:00000001:00000001:00000001:{type}:100:root@pam:", "Geste", _User);

                await tracker.PollAsync(CancellationToken.None);

                if (expected is null)
                    inventory.DidNotReceiveWithAnyArgs().NotePower(default!, default, default!);
                else
                    inventory.Received(1).NotePower(TestData.Datacenter().Id, 100, expected);
            }
        }

        async Task PollAsync_WhenTheTaskEnds_ShouldCompleteTheAuditBeforeShowingItFinished()
        {
            _Clients.CreateReader(Arg.Any<DatacenterRecord>()).Returns(_ => Reader("{\"data\":{\"status\":\"stopped\",\"exitstatus\":\"OK\"}}"));
            var tracker = Tracker(maxFailures: 3);
            TaskState? seenDuringAudit = null;
            _Audit.CompleteTaskAsync(Upid, Arg.Any<TaskState>(), Arg.Any<string?>())
                .Returns(_ =>
                {
                    seenDuringAudit = tracker.GetRecent().Single().State;
                    return Task.CompletedTask;
                });
            await tracker.TrackAsync(TestData.Datacenter(), Upid, "Démarrage de web-01", _User);

            await tracker.PollAsync(CancellationToken.None);

            Assert.Multiple(() =>
            {
                Assert.That(seenDuringAudit, Is.EqualTo(TaskState.Running), "encore « en cours » tant que l'audit n'a pas son issue");
                Assert.That(tracker.GetRecent().Single().State, Is.EqualTo(TaskState.Ok));
            });
            await _Audit.Received(1).CompleteTaskAsync(Upid, TaskState.Ok, "OK");
        }

        async Task PollAsync_WhenTheAuditFailsOnce_ShouldFinishTheTaskAtTheNextPoll()
        {
            // Bug: the failed audit (database unavailable for a moment) left the end "being written": the task stayed running endlessly.
            _Clients.CreateReader(Arg.Any<DatacenterRecord>()).Returns(_ => Reader("{\"data\":{\"status\":\"stopped\",\"exitstatus\":\"OK\"}}"));
            var tracker = Tracker(maxFailures: 5);
            var calls = 0;
            _Audit.CompleteTaskAsync(Upid, Arg.Any<TaskState>(), Arg.Any<string?>())
                .Returns(_ => ++calls == 1 ? Task.FromException(new InvalidOperationException("base indisponible")) : Task.CompletedTask);
            await tracker.TrackAsync(TestData.Datacenter(), Upid, "Démarrage de web-01", _User);

            await tracker.PollAsync(CancellationToken.None);
            var afterFailure = tracker.GetRecent().Single().State;
            await tracker.PollAsync(CancellationToken.None);

            Assert.Multiple(() =>
            {
                Assert.That(afterFailure, Is.EqualTo(TaskState.Running), "fin pas encore écrite");
                Assert.That(tracker.GetRecent().Single().State, Is.EqualTo(TaskState.Ok), "fin écrite au tour suivant");
            });
        }

        async Task PollAsync_WhenTheAuditNeverAnswers_ShouldEndTheTaskAnyway()
        {
            _Clients.CreateReader(Arg.Any<DatacenterRecord>()).Returns(_ => Reader("{\"data\":{\"status\":\"stopped\",\"exitstatus\":\"OK\"}}"));
            var tracker = Tracker(maxFailures: 2);
            _Audit.CompleteTaskAsync(Upid, Arg.Any<TaskState>(), Arg.Any<string?>()).Returns(_ => Task.FromException(new InvalidOperationException("base indisponible")));
            await tracker.TrackAsync(TestData.Datacenter(), Upid, "Démarrage de web-01", _User);

            await tracker.PollAsync(CancellationToken.None);
            var afterFirst = tracker.GetRecent().Single().State;
            await tracker.PollAsync(CancellationToken.None);

            Assert.Multiple(() =>
            {
                Assert.That(afterFirst, Is.EqualTo(TaskState.Running), "nouvel essai d'abord");
                Assert.That(tracker.GetRecent().Single().State, Is.EqualTo(TaskState.Ok), "la tâche n'attend pas l'audit sans fin");
            });
        }

        async Task PollAsync_WhenReadingFailsWithAnUnexpectedError_ShouldGiveUpThatTaskWithoutBreakingThePoll()
        {
            _Clients.CreateReader(Arg.Any<DatacenterRecord>()).Returns(_ => throw new InvalidOperationException("réponse inattendue"));
            var tracker = Tracker(maxFailures: 2);
            await tracker.TrackAsync(TestData.Datacenter(), Upid, "Démarrage de web-01", _User);

            await tracker.PollAsync(CancellationToken.None);
            var afterFirst = tracker.GetRecent().Single();
            await tracker.PollAsync(CancellationToken.None);
            var afterSecond = tracker.GetRecent().Single();

            Assert.Multiple(() =>
            {
                Assert.That(afterFirst.State, Is.EqualTo(TaskState.Running), "un échec isolé : relue au tour suivant");
                // Unknown outcome: never counted as successful (otherwise a warning passed for a success and the job went on).
                Assert.That(afterSecond.State, Is.EqualTo(TaskState.Error), "abandonnée au seuil, pas relue sans fin, sans passer pour réussie");
                Assert.That(afterSecond.ExitStatus, Does.Contain("réponse inattendue").And.Contain("Issue inconnue").And.Contain("Vérifiez dans Proxmox"));
            });
        }

        async Task ReportLocalAsync_WhenCalledTwiceInsideTheInterval_ShouldPushTheFirstProgressOnly()
        {
            var notifier = Substitute.For<IHubNotifier>();
            var tracker = Tracker(maxFailures: 2, notifier);
            var id = await tracker.BeginLocalAsync(TestData.Datacenter(), "Mettre à jour web-01", _User, targetId: "100");
            notifier.ClearReceivedCalls();

            await tracker.ReportLocalAsync(id, 0, 34);
            await tracker.ReportLocalAsync(id, 12, 34);
            var task = tracker.GetRecent().Single(t => t.Upid == id);

            Assert.Multiple(() =>
            {
                Assert.That(notifier.ReceivedCalls().Count(c => c.GetMethodInfo().Name == nameof(IHubNotifier.TaskUpdatedAsync)), Is.EqualTo(1));
                Assert.That((task.ProgressDone, task.ProgressTotal), Is.EqualTo(((int?)0, (int?)34)), "la seconde est trop proche de la première");
            });
        }

        // <summary>A task finished then followed again was twice in the list; the task list crashed (duplicate key).</summary>
        async Task GetRecent_WhenAFinishedTaskIsTrackedAgain_ShouldListItOnce()
        {
            _Clients.CreateReader(Arg.Any<DatacenterRecord>()).Returns(_ => Reader("{\"data\":{\"status\":\"stopped\",\"exitstatus\":\"OK\"}}"));
            var tracker = Tracker(maxFailures: 3);
            await tracker.TrackAsync(TestData.Datacenter(), Upid, "Démarrage de web-01", _User);
            await tracker.PollAsync(CancellationToken.None);

            await tracker.TrackAsync(TestData.Datacenter(), Upid, "Démarrage de web-01", _User);
            var recent = tracker.GetRecent();

            Assert.Multiple(() =>
            {
                Assert.That(recent.Select(t => t.Upid).ToList(), Has.Count.EqualTo(1), "une ligne par UPID");
                Assert.DoesNotThrow(() => recent.ToDictionary(t => t.Upid, StringComparer.Ordinal), "comme TaskQueryService.FinishAsync");
            });
        }

        // <summary>
        // My lab › Shut down: the VM only appears off at the second inventory read; the person who launched
        // the task is notified, even without reading the infrastructure (not in the datacenter groups).
        // </summary>
        async Task PollAsync_WhenTheTaskEnds_ShouldTellItsRequesterToReadTheInventoryAgain()
        {
            _Clients.CreateReader(Arg.Any<DatacenterRecord>()).Returns(_ => Reader("{\"data\":{\"status\":\"stopped\",\"exitstatus\":\"OK\"}}"));
            var notifier = Substitute.For<IHubNotifier>();
            var tracker = Tracker(maxFailures: 3, notifier, refreshSeconds: 1);
            await tracker.TrackAsync(TestData.Datacenter(), Upid, "Arrêt de web-01", _User);

            await tracker.PollAsync(CancellationToken.None);
            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (notifier.ReceivedCalls().Count(c => c.GetMethodInfo().Name == nameof(IHubNotifier.InventoryChangedForAsync)) < 2 && DateTime.UtcNow < deadline)
                await Task.Delay(50);

            await notifier.Received(2).InventoryChangedForAsync(TestData.Datacenter().Id,
                Arg.Is<IReadOnlyCollection<string>>(ids => ids.SequenceEqual(new[] { _User.Id })));
        }

        async Task BeginLocalAsync_WhenATargetIsGiven_ShouldKeepItOnTheLocalTask()
        {
            var tracker = Tracker(maxFailures: 2);

            var id = await tracker.BeginLocalAsync(TestData.Datacenter(), "Mettre à jour web-01", _User, targetId: "100");
            var task = tracker.GetRecent().Single(t => t.Upid == id);

            Assert.Multiple(() =>
            {
                Assert.That(task.IsLocal, Is.True);
                Assert.That(task.TargetId, Is.EqualTo("100"));
                Assert.That((task.ProgressDone, task.ProgressTotal), Is.EqualTo(((int?)null, (int?)null)), "rien d'annoncé au début");
            });
        }

        async Task ReportLocalAsync_WhenTheBarIsClosedOrUnknown_ShouldDoNothing()
        {
            var notifier = Substitute.For<IHubNotifier>();
            var tracker = Tracker(maxFailures: 2, notifier);
            var id = await tracker.BeginLocalAsync(TestData.Datacenter(), "Mettre à jour web-01", _User, targetId: "100");
            await tracker.EndLocalAsync(id, TaskState.Ok);
            notifier.ClearReceivedCalls();

            await tracker.ReportLocalAsync(id, 5, 10);
            await tracker.ReportLocalAsync("LOCAL:inconnue", 5, 10);

            Assert.That(notifier.ReceivedCalls().Count(c => c.GetMethodInfo().Name == nameof(IHubNotifier.TaskUpdatedAsync)), Is.Zero);
        }
    }

    private TaskTrackerService Tracker(int maxFailures, IHubNotifier? notifier = null, int refreshSeconds = 100, IInventoryService? inventory = null)
    {
        var settings = Substitute.For<ISettingsService>();
        settings.GetInteger(Arg.Any<SettingDefinition>()).Returns(call =>
            call.Arg<SettingDefinition>().Key == TasksSettings.TrackerMaxFailures.Key ? maxFailures
            : call.Arg<SettingDefinition>().Key == TasksSettings.InventoryRefreshSeconds.Key ? refreshSeconds : 100);
        return new TaskTrackerService(_Services.GetRequiredService<IServiceScopeFactory>(), _Clients, notifier ?? Substitute.For<IHubNotifier>(),
            inventory ?? Substitute.For<IInventoryService>(), _Audit, TimeProvider.System, settings, NullLogger<TaskTrackerService>.Instance);
    }

    /// <summary>Read client on a fake node that always answers <paramref name="body" />.</summary>
    private ProxmoxClient Reader(string body)
    {
        var handlers = Substitute.For<IProxmoxHttpHandlerFactory>();
        handlers.Create(Arg.Any<ProxmoxConnection>(), Arg.Any<CertificateCapture?>()).Returns(_ => new FixedHandler(body));
        var settings = Substitute.For<ISettingsService>();
        settings.GetInteger(ProxmoxSettings.CallTimeoutSeconds).Returns(20);
        settings.GetInteger(SecuritySettings.ArmingMinutes).Returns(30);
        var factory = new ProxmoxClientFactory(handlers, new ArmingService(TimeProvider.System, settings), Substitute.For<ITokenArmingGrants>(),
            Substitute.For<IDatacenterRepository>(),
            Substitute.For<IPbsServerRepository>(), settings, TimeProvider.System, NullLoggerFactory.Instance);
        _Factories.Add(factory);
        return factory.CreateReader(TestData.Datacenter());
    }

    private sealed class FixedHandler(string body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body), RequestMessage = request });
    }
}
