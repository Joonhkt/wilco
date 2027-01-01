using System.Net;
using System.Text.Json;
using Entities.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Proxmox;
using Wilco.Api.Services;
using Wilco.Api.Tests.Entities;
using Wilco.Api.Tests.Support;
using Wilco.Connecteur.Proxmox;

namespace Wilco.Api.Tests.Services;

/// <summary>Error text of Proxmox, from its answer to the end of a job.</summary>
[TestFixture]
public sealed class ErrorTextRecordedTests
{
    private const string Upid = "UPID:pve1:00001234:00001234:6718A000:qmigrate:100:root@pam:";
    private const string Cause = "storage 'nvme-b' does not exist";
    private static readonly AppUser _User = new("user:alice", "alice@example.com", [], null, null);

    [TestCase(true)]
    [TestCase(false)]
    public async Task Job_WhenItsTaskFails_ShouldRecordTheCauseOnly(bool logReadable)
    {
        using var proxmox = new ProxmoxClientFactory(Handlers(logReadable), new ArmingService(TimeProvider.System, CatalogSettings.With()), Substitute.For<ITokenArmingGrants>(),
            Substitute.For<IDatacenterRepository>(), Substitute.For<IPbsServerRepository>(), CatalogSettings.With(), TimeProvider.System, NullLoggerFactory.Instance);
        var clients = Substitute.For<IProxmoxClientFactory>();
        clients.CreateReader(Arg.Any<DatacenterRecord>()).Returns(_ => proxmox.CreateReader(TestData.Datacenter()));
        var resolver = Substitute.For<IEndpointResolver>();
        resolver.AllAsync(Arg.Any<CancellationToken>()).Returns([TestData.Datacenter()]);
        await using var services = new ServiceCollection().AddSingleton(resolver).BuildServiceProvider();
        var inventory = Substitute.For<IInventoryService>();
        inventory.GetDatacenterAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(TestData.Datacenter());
        var (audit, notifier, store) = (Substitute.For<IAuditService>(), Substitute.For<IHubNotifier>(), Substitute.For<IJobRepository>());
        var tracker = new TaskTrackerService(services.GetRequiredService<IServiceScopeFactory>(), clients, notifier, inventory, audit, TimeProvider.System, CatalogSettings.With(),
            NullLogger<TaskTrackerService>.Instance);
        var arming = Substitute.For<IArmingService>();
        arming.IsArmed(default!, default!).ReturnsForAnyArgs(true);
        var runner = new JobRunner(tracker, arming, Substitute.For<ITokenArmingGrants>(), audit, notifier, store, Substitute.For<INotificationService>(),
            Substitute.For<INotificationEvents>(), CatalogSettings.With(), TimeProvider.System, new HealthAfterChange(Substitute.For<IServiceProvider>()), NullLogger<JobRunner>.Instance);
        var finished = new TaskCompletionSource<JobDto>(TaskCreationOptions.RunContinuationsAsynchronously);
        runner.Finished += finished.SetResult;

        await runner.StartAsync(ToolIds.Evacuate, "Move web-demo", TestData.Datacenter(), _User, [new JobStep("Move web-demo", async _ =>
        {
            await tracker.TrackAsync(TestData.Datacenter(), Upid, "Move web-demo", _User);
            return Upid;
        })], 1);
        while (!finished.Task.IsCompleted)
        {
            await tracker.PollAsync(CancellationToken.None);
            await Task.WhenAny(finished.Task, Task.Delay(20));
        }

        var step = (await finished.Task).Steps.Single();
        var written = JsonSerializer.Serialize(store.ReceivedCalls().Concat(audit.ReceivedCalls()).Concat(notifier.ReceivedCalls())
            .SelectMany(c => c.GetArguments()).Where(a => a is string or JobDto or TaskDto or JobJournalEvent or IReadOnlyList<string> or AuditContext));
        await audit.Received().CompleteTaskAsync(Upid, TaskState.Error, Arg.Is<string?>(t => t!.EndsWith(Cause, StringComparison.Ordinal) && t.Length < 150));
        Assert.Multiple(() =>
        {
            Assert.That(step.State, Is.EqualTo(JobState.Error));
            Assert.That(step.Message, Does.EndWith(Cause).And.Length.LessThan(150));
            Assert.That(tracker.GetRecent().Single().ExitStatus, Is.EqualTo(step.Message));
            Assert.That(written, Does.Contain("nvme-b").And.Not.Contain("Zq7Made"));
        });
    }

    private static IProxmoxHttpHandlerFactory Handlers(bool logReadable)
    {
        var handlers = Substitute.For<IProxmoxHttpHandlerFactory>();
        handlers.Create(Arg.Any<ProxmoxConnection>(), Arg.Any<CertificateCapture?>()).Returns(_ => new FailedTask(logReadable));
        return handlers;
    }

    /// <summary>Node whose task failed: its state, and its log (or a refusal to read it).</summary>
    private sealed class FailedTask(bool logReadable) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var isLog = request.RequestUri!.AbsolutePath.EndsWith("/log", StringComparison.Ordinal);
            object data = isLog
                ? new[] { new { n = 1, t = "2026-01-05 10:00:01 starting migration" }, new { n = 2, t = $"2026-01-05 10:00:03 ERROR: migration aborted (duration 00:00:02): {ErrorTextTests.Refusal}" }, new { n = 3, t = "TASK ERROR: migration aborted" } }
                : new { status = "stopped", exitstatus = logReadable ? "migration aborted" : ErrorTextTests.Refusal };
            return Task.FromResult(new HttpResponseMessage(isLog && !logReadable ? HttpStatusCode.InternalServerError : HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(new { data })), RequestMessage = request
            });
        }
    }
}
