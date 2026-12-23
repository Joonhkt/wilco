using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Lock of a client: chained run, then Semaphore task (estimated progress), then Proxmox task; consoles ignored.</summary>
[TestFixture]
public sealed class ClientLockRulesTests
{
    private static readonly DateTimeOffset _Now = new(2026, 10, 7, 9, 0, 0, TimeSpan.Zero);

    private static ClientRunDto Run(long id, int template, DateTimeOffset started, DateTimeOffset? ended = null) =>
        new() { Id = id, TemplateId = template, Label = $"op {id}", StartedAt = started, EndedAt = ended, User = "am@example.com" };

    private static TaskDto Task(string upid, string type, TaskState state, DateTimeOffset started) =>
        new() { Upid = upid, DatacenterId = "dc", DatacenterName = "Metz", Node = "pve1", Type = type, State = state, StartedAt = started };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Compute_WhenASemaphoreRunIsOpen_ShouldEstimateItsProgress", Compute_WhenASemaphoreRunIsOpen_ShouldEstimateItsProgress),
            ("Compute_WhenAProxmoxTaskRuns_ShouldNameIt", Compute_WhenAProxmoxTaskRuns_ShouldNameIt),
            ("Step_WhenTheNextVmStarts_ShouldKeepTheShareOfVmsDone", Step_WhenTheNextVmStarts_ShouldKeepTheShareOfVmsDone),
            ("Progress_WhenTheTypicalDurationIsExceeded_ShouldStayBelowTheEnd", Progress_WhenTheTypicalDurationIsExceeded_ShouldStayBelowTheEnd),
            ("Sequence_ShouldGiveTheShareOfVmsDone", Sequence_ShouldGiveTheShareOfVmsDone),
            ("Typical_ShouldBeTheMedianOfTheDurations", Typical_ShouldBeTheMedianOfTheDurations),
            ("Compute_WhenASequenceRuns_ShouldWinOverTheRest", Compute_WhenASequenceRuns_ShouldWinOverTheRest),
            ("Compute_WhenNothingRuns_ShouldBeNull", Compute_WhenNothingRuns_ShouldBeNull),
            ("Compute_WhenOnlyAConsoleIsOpen_ShouldNotLock", Compute_WhenOnlyAConsoleIsOpen_ShouldNotLock));

        void Compute_WhenASemaphoreRunIsOpen_ShouldEstimateItsProgress()
        {
            var typical = new Dictionary<int, TimeSpan> { [7] = TimeSpan.FromMinutes(4) };

            var result = ClientLockRules.Compute(null, [Run(1, 7, _Now.AddMinutes(-1)), Run(2, 9, _Now.AddMinutes(-3))], typical,
                [Task("UPID:1", "vzdump", TaskState.Running, _Now)], _Now);

            Assert.Multiple(() =>
            {
                Assert.That(result?.Source, Is.EqualTo(ClientLockSource.Semaphore));
                Assert.That(result?.RunId, Is.EqualTo(1), "la plus récente");
                Assert.That(result?.Fraction, Is.EqualTo(0.25).Within(1e-9));
                Assert.That(result?.Remaining, Is.EqualTo(TimeSpan.FromMinutes(3)));
            });
        }

        void Compute_WhenAProxmoxTaskRuns_ShouldNameIt()
        {
            var tasks = new[] { Task("UPID:1", "vzdump", TaskState.Running, _Now.AddMinutes(-5)), Task("UPID:2", "qmreboot", TaskState.Running, _Now.AddMinutes(-1)) };

            var result = ClientLockRules.Compute(null, [], new Dictionary<int, TimeSpan>(), tasks, _Now);

            Assert.Multiple(() =>
            {
                Assert.That(result?.Source, Is.EqualTo(ClientLockSource.Proxmox));
                Assert.That(result?.Upid, Is.EqualTo("UPID:2"));
                Assert.That(result?.Title, Is.Not.Empty);
            });
        }

        void Step_WhenTheNextVmStarts_ShouldKeepTheShareOfVmsDone()
        {
            var launched = ClientLockRules.Sequence("Arrêt du client", _Now, 0, 2, null, "dc", "am");

            var second = ClientLockRules.Step(launched, 1, "UPID:2");

            Assert.Multiple(() =>
            {
                Assert.That(second.Fraction, Is.EqualTo(0.5), "une VM sur deux : 50 %, pas le 0 % du lancement");
                Assert.That((second.Done, second.Total, second.Upid), Is.EqualTo(((int?)1, (int?)2, "UPID:2")));
                Assert.That((second.Title, second.StartedAt, second.DatacenterId, second.User), Is.EqualTo(("Arrêt du client", _Now, "dc", "am")));
            });
        }

        void Progress_WhenTheTypicalDurationIsExceeded_ShouldStayBelowTheEnd()
        {
            var (fraction, remaining) = ClientLockRules.Progress(TimeSpan.FromMinutes(10), TimeSpan.FromMinutes(4));

            Assert.Multiple(() =>
            {
                Assert.That(fraction, Is.EqualTo(0.95));
                Assert.That(remaining, Is.Null);
                Assert.That(ClientLockRules.Progress(TimeSpan.FromMinutes(1), TimeSpan.Zero), Is.EqualTo(((double?)null, (TimeSpan?)null)));
            });
        }

        void Sequence_ShouldGiveTheShareOfVmsDone()
        {
            var state = ClientLockRules.Sequence("Arrêt du client", _Now, 2, 4, "UPID:1", "dc", "am");

            Assert.Multiple(() =>
            {
                Assert.That(state.Fraction, Is.EqualTo(0.5));
                Assert.That((state.Done, state.Total, state.Source), Is.EqualTo((2, 4, ClientLockSource.Sequence)));
            });
        }

        void Typical_ShouldBeTheMedianOfTheDurations()
        {
            Assert.Multiple(() =>
            {
                Assert.That(ClientLockRules.Typical([TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(9), TimeSpan.FromMinutes(3)]), Is.EqualTo(TimeSpan.FromMinutes(3)));
                Assert.That(ClientLockRules.Typical([]), Is.Null);
            });
        }

        void Compute_WhenASequenceRuns_ShouldWinOverTheRest()
        {
            var sequence = ClientLockRules.Sequence("Redémarrage du client", _Now.AddMinutes(-1), 1, 3, null, "dc", "am");

            var result = ClientLockRules.Compute(sequence, [Run(1, 7, _Now.AddMinutes(-2))], new Dictionary<int, TimeSpan>(),
                [Task("UPID:1", "qmreboot", TaskState.Running, _Now)], _Now);

            Assert.That(result, Is.SameAs(sequence));
        }

        void Compute_WhenNothingRuns_ShouldBeNull()
        {
            var finished = Run(1, 7, _Now.AddMinutes(-10), _Now.AddMinutes(-9));
            var done = Task("UPID:1", "qmreboot", TaskState.Ok, _Now.AddMinutes(-5));

            Assert.That(ClientLockRules.Compute(null, [finished], new Dictionary<int, TimeSpan>(), [done], _Now), Is.Null);
        }

        void Compute_WhenOnlyAConsoleIsOpen_ShouldNotLock()
        {
            var tasks = new[] { Task("UPID:1", "vncproxy", TaskState.Running, _Now), Task("UPID:2", "termproxy", TaskState.Running, _Now) };

            Assert.That(ClientLockRules.Compute(null, [], new Dictionary<int, TimeSpan>(), tasks, _Now), Is.Null);
        }
    }
}
