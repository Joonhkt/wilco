using Entities.Constants;
using Entities.Models;
using Entities.Settings;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Services;
using Wilco.Api.Tests.Support;

namespace Wilco.Api.Tests.Services;

/// <summary>
///     A job keeps the rights of the person who launched it for its whole life: once their request is over (context cleared or returned
///     to the server), its reads do not see everything like a background process.
/// </summary>
[TestFixture]
public sealed class JobLauncherAccessTests
{
    private static readonly AppUser _User = new("user:alice", "alice@example.com", [], null, "semaphore-42");
    private const string Own = "dc1";
    private const string Foreign = "dc2";

    private static EffectiveAccessDto Limited() => new()
    {
        PrincipalId = _User.Id, Grants = [new AccessGrant(Capabilities.Infrastructure, ScopeType.Datacenter, Own, null)]
    };

    private static EffectiveAccessDto Admin() => new()
    {
        PrincipalId = _User.Id, Grants = [new AccessGrant(Capabilities.Infrastructure, ScopeType.All, null, null)]
    };

    /// <summary>
    ///     Launches a job within a request (rights <paramref name="launcher" />, null: without a request), ends the request, then lets its
    ///     step read its scope: (launcher's datacenter covered, foreign datacenter covered).
    /// </summary>
    private static async Task<(bool Own, bool Foreign)> ScopeSeenByTheJobAsync(EffectiveAccessDto? launcher, bool dispose)
    {
        var accessor = new LiveHttpContextAccessor();
        var access = new AccessContext(accessor);
        var arming = Substitute.For<IArmingService>();
        arming.IsArmed(Arg.Any<string>(), Arg.Any<DatacenterRecord>()).Returns(true);
        var runner = new JobRunner(Substitute.For<ITaskTracker>(), arming, Substitute.For<ITokenArmingGrants>(), Substitute.For<IAuditService>(),
            Substitute.For<IHubNotifier>(), Substitute.For<IJobRepository>(), Substitute.For<INotificationService>(), Substitute.For<INotificationEvents>(),
            CatalogSettings.With((MaintenanceSettings.RetentionDays, 90)), new ManualTimeProvider(DateTimeOffset.UtcNow),
            new HealthAfterChange(Substitute.For<IServiceProvider>()), NullLogger<JobRunner>.Instance, access: access);
        var requestEnded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var seen = new TaskCompletionSource<(bool, bool)>(TaskCreationOptions.RunContinuationsAsynchronously);
        var step = new JobStep("lire", async _ =>
        {
            await requestEnded.Task;
            var scope = access.Scope(Capabilities.Infrastructure);
            seen.TrySetResult((scope.CoversDatacenter(Own), scope.CoversDatacenter(Foreign)));
            return null;
        });

        var request = new DefaultHttpContext();
        if (launcher is not null)
        {
            request.Items[WilcoClaimsTransformation.AccessItem] = launcher;
            accessor.HttpContext = request;
        }
        await Task.Run(() => runner.StartAsync(ToolIds.Onboot, "Aligner onboot", TestData.Datacenter(), _User, [step], 1));
        if (dispose)
            request.Uninitialize();
        else
            accessor.HttpContext = null;
        requestEnded.SetResult();

        return await seen.Task.WaitAsync(TimeSpan.FromSeconds(10));
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task StartAsync_WhenALimitedUsersRequestHasEnded_ShouldKeepTheLaunchersScopeInTheJob(bool dispose) =>
        Assert.That(await ScopeSeenByTheJobAsync(Limited(), dispose), Is.EqualTo((true, false)));

    [Test]
    public async Task StartAsync_WhenAnAdminLaunchedIt_ShouldStillSeeEverything() =>
        Assert.That(await ScopeSeenByTheJobAsync(Admin(), dispose: true), Is.EqualTo((true, true)));

    // "Fixed, try again" on a subtask: the steps replayed after the request read like those of the start.
    [Test]
    public async Task RetryPhaseAsync_WhenTheRequestHasEnded_ShouldKeepTheLaunchersScope()
    {
        var accessor = new LiveHttpContextAccessor();
        var access = new AccessContext(accessor);
        var arming = Substitute.For<IArmingService>();
        arming.IsArmed(Arg.Any<string>(), Arg.Any<DatacenterRecord>()).Returns(true);
        var runner = new JobRunner(Substitute.For<ITaskTracker>(), arming, Substitute.For<ITokenArmingGrants>(), Substitute.For<IAuditService>(),
            Substitute.For<IHubNotifier>(), Substitute.For<IJobRepository>(), Substitute.For<INotificationService>(), Substitute.For<INotificationEvents>(),
            CatalogSettings.With((MaintenanceSettings.RetentionDays, 90)), new ManualTimeProvider(DateTimeOffset.UtcNow),
            new HealthAfterChange(Substitute.For<IServiceProvider>()), NullLogger<JobRunner>.Instance, access: access);
        var requestEnded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var seen = new TaskCompletionSource<(bool, bool)>(TaskCreationOptions.RunContinuationsAsynchronously);
        var tries = 0;
        var step = new JobStep("read", async _ =>
        {
            if (Interlocked.Increment(ref tries) == 1)
                throw new InvalidOperationException("first try");
            await requestEnded.Task;
            var scope = access.Scope(Capabilities.Infrastructure);
            seen.TrySetResult((scope.CoversDatacenter(Own), scope.CoversDatacenter(Foreign)));
            return null;
        });

        var request = new DefaultHttpContext();
        request.Items[WilcoClaimsTransformation.AccessItem] = Limited();
        accessor.HttpContext = request;
        await Task.Run(async () =>
        {
            var started = await runner.StartPhasesAsync(ToolIds.Maintenance, "Maintenance", TestData.Datacenter(), _User, [JobPhase.Of("Read", [step])]);
            while (runner.Get(started.Id) is not { Phases: [{ AwaitingDecision: true }] })
                await Task.Delay(20);
            await runner.RetryPhaseAsync(started.Id, _User);
        }).WaitAsync(TimeSpan.FromSeconds(10));
        accessor.HttpContext = null;
        requestEnded.SetResult();

        Assert.That(await seen.Task.WaitAsync(TimeSpan.FromSeconds(10)), Is.EqualTo((true, false)));
    }

    // Scheduler, background service: no person, the rule of the background process remains (everything).
    [Test]
    public async Task StartAsync_WhenNoRequestLaunchedIt_ShouldSeeEverythingAsBackgroundWork() =>
        Assert.That(await ScopeSeenByTheJobAsync(null, dispose: false), Is.EqualTo((true, true)));
}
