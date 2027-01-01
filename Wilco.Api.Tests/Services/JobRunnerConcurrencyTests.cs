using Entities.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using Wilco.Api.Services;
using Wilco.Api.Tests.Support;

namespace Wilco.Api.Tests.Services;

/// <summary>Job engine when two things happen at the same moment: one resume only, never an older state over a newer one, interrupted jobs read again.</summary>
[TestFixture]
public sealed class JobRunnerConcurrencyTests
{
    private static readonly AppUser _User = new("user:alice", "alice@example.com", [], null, "corr-1");

    private IHubNotifier _Hub = null!;
    private IJobRepository _Store = null!;

    [SetUp]
    public void SetUp()
    {
        _Hub = Substitute.For<IHubNotifier>();
        _Store = Substitute.For<IJobRepository>();
    }

    private JobRunner Runner()
    {
        var arming = Substitute.For<IArmingService>();
        arming.IsArmed(Arg.Any<string>(), Arg.Any<DatacenterRecord>()).Returns(true);
        return new JobRunner(Substitute.For<ITaskTracker>(), arming, Substitute.For<ITokenArmingGrants>(), Substitute.For<IAuditService>(), _Hub, _Store,
            Substitute.For<INotificationService>(), Substitute.For<INotificationEvents>(), CatalogSettings.With(), TimeProvider.System,
            new HealthAfterChange(Substitute.For<IServiceProvider>()), NullLogger<JobRunner>.Instance);
    }

    private static async Task EventuallyAsync(Func<bool> condition)
    {
        var until = DateTime.UtcNow.AddSeconds(10);
        while (!condition() && DateTime.UtcNow < until)
            await Task.Delay(20);
        Assert.That(condition(), Is.True);
    }

    [Test]
    public async Task ResumePhasesAsync_WhenTwoPeopleResumeAtTheSameMoment_ShouldRunTheStepsOnce()
    {
        var runs = 0;
        JobPhase[] phases = [JobPhase.Of("Update", [new JobStep("update", _ =>
        {
            Interlocked.Increment(ref runs);
            return Task.FromResult<string?>(null);
        })])];
        var stored = new JobDto
        {
            Id = "job1", Tool = ToolIds.Maintenance, Title = "Maintenance", DatacenterId = "dc1", DatacenterName = "DC", RequestedBy = _User.Email, RequestedById = _User.Id,
            StartedAt = DateTimeOffset.UtcNow.AddMinutes(-5), EndedAt = DateTimeOffset.UtcNow, State = JobState.Cancelled,
            Phases = [new JobPhaseDto { Index = 0, Label = "Update", State = JobState.Pending }]
        };
        var reading = new TaskCompletionSource<IReadOnlyDictionary<int, IReadOnlyList<JobJournalEvent>>>(TaskCreationOptions.RunContinuationsAsynchronously);
        _Store.GetStepEventsAsync("job1", Arg.Any<CancellationToken>()).Returns(reading.Task);
        var runner = Runner();

        async Task<int> ResumeAsync()
        {
            try
            {
                await runner.ResumePhasesAsync(stored, TestData.Datacenter(), _User, phases);
                return 200;
            }
            catch (ApiException ex)
            {
                return ex.StatusCode;
            }
        }

        Task<int>[] both = [ResumeAsync(), ResumeAsync()];
        reading.SetResult(new Dictionary<int, IReadOnlyList<JobJournalEvent>>());
        var answers = await Task.WhenAll(both);
        await EventuallyAsync(() => runner.Get("job1") is { IsFinished: true });
        await Task.Delay(100);

        Assert.That(answers, Is.EquivalentTo(new[] { 200, 409 }));
        Assert.That(runs, Is.EqualTo(1));
        Assert.That(await ResumeAsync(), Is.EqualTo(409), "read before the resume that just ended: its steps would be done again");
        stored = stored with { EndedAt = runner.Get("job1")!.EndedAt };
        Assert.That(await ResumeAsync(), Is.EqualTo(200), "the place is given back: a later resume is possible");
    }

    [Test]
    public async Task UpdateStepAsync_WhenAnOlderStateIsWrittenLate_ShouldKeepTheEndOfTheStepInTheDatabase()
    {
        var slow = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _Hub.JobUpdatedAsync(Arg.Is<JobDto>(j => j.Steps.Count == 1 && j.Steps[0].HasOutput && j.Steps[0].State == JobState.Running)).Returns(slow.Task);
        var written = new List<JobState>();
        _Store.SaveStepAsync(Arg.Any<string>(), Arg.Any<JobStepDto>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            lock (written)
                written.Add(call.Arg<JobStepDto>().State);
            return Task.CompletedTask;
        });
        var runner = Runner();
        Task output = Task.CompletedTask;

        var job = await runner.StartAsync(ToolIds.Maintenance, "Update", TestData.Datacenter(), _User, [new JobStep("long", (context, _) =>
        {
            output = context.AppendOutputAsync(["a line"]);
            return Task.FromResult<string?>(null);
        })], 1);
        await EventuallyAsync(() => runner.Get(job.Id) is { IsFinished: true });
        slow.SetResult();
        await output;

        Assert.That(written, Has.Count.GreaterThan(1));
        Assert.That(written[^1], Is.EqualTo(JobState.Ok));
    }

    [Test]
    public async Task JobMaintenance_WhenTheDatabaseDoesNotAnswerAtStartup_ShouldReadTheInterruptedJobsAgain()
    {
        var left = new JobDto
        {
            Id = "cut", Tool = ToolIds.Maintenance, Title = "Maintenance", DatacenterId = "dc1", DatacenterName = "DC", RequestedBy = _User.Email,
            StartedAt = DateTimeOffset.UtcNow.AddHours(-1), State = JobState.Running
        };
        var reads = 0;
        _Store.GetUnfinishedAsync(Arg.Any<DateTimeOffset>(), Arg.Any<CancellationToken>()).Returns(_ => ++reads == 1
            ? Task.FromException<IReadOnlyList<JobDto>>(new InvalidOperationException("database starting"))
            : Task.FromResult<IReadOnlyList<JobDto>>([left]));
        _Store.GetRecentAsync(Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns([]);
        var time = new AcceleratedTimeProvider(2000);
        var lifetime = Substitute.For<IHostApplicationLifetime>();
        lifetime.ApplicationStarted.Returns(new CancellationToken(true));
        var ceph = Substitute.For<ICephSetupService>();
        var maintenance = new JobMaintenance(Runner(), Substitute.For<ITrashService>(),
            new HistoryPurge(Substitute.For<IDbContextFactory<WilcoDbContext>>(), CatalogSettings.With(), time, NullLogger<HistoryPurge>.Instance), time, ceph,
            Substitute.For<ICephManageService>(), lifetime, Substitute.For<IGuestStopStore>(),
            new PbsKeylessRestore(Substitute.For<IProxmoxClientFactory>(), Substitute.For<IAuditService>(), NullLogger<PbsKeylessRestore>.Instance),
            Substitute.For<IInventoryService>(), Substitute.For<IArmingService>(), NullLogger<JobMaintenance>.Instance);

        await maintenance.StartAsync(CancellationToken.None);
        await EventuallyAsync(() => ceph.ReceivedCalls().Any());
        await maintenance.StopAsync(CancellationToken.None);

        await _Store.Received(1).SaveAsync(Arg.Is<JobDto>(j => j.Id == "cut" && j.State == JobState.Interrupted), Arg.Any<CancellationToken>());
        await ceph.Received(1).ClearLeftNooutAsync(Arg.Is<IReadOnlyList<JobDto>>(jobs => jobs.Single().Id == "cut"), Arg.Any<CancellationToken>());
    }
}
