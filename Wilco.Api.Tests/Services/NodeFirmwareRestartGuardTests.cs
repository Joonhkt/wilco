using System.Collections.Concurrent;
using System.Net;
using Entities.Interfaces;
using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;
using Wilco.Api.Tests.Support;
using Wilco.Connecteur.Bmc;
using Wilco.Connecteur.Coffre;

namespace Wilco.Api.Tests.Services;

/// <summary>Reboot that closes a firmware update launched alone: reread just before, never sent to a node that is no longer empty.</summary>
[TestFixture]
public sealed class NodeFirmwareRestartGuardTests
{
    private static readonly AppUser _User = new("user:alice", "alice@example.com", [], null, "corr-1");

    [TestCase("des VM y sont en marche (web).", 0)]
    [TestCase(null, 1)]
    public async Task RestartStep_WhenTheNodeIsReReadBeforeTheReset_ShouldSendItOnlyWithoutRefusal(string? refusal, int resets)
    {
        // IRedfishClient is internal (no NSubstitute substitute): hand-made fake that counts the POSTs.
        var redfish = new FakeRedfish();
        var steps = new NodeFirmwareSteps(Substitute.For<IDbContextFactory<WilcoDbContext>>(), Substitute.For<IEncryptionService>(), Substitute.For<IInventoryService>(),
            redfish, Substitute.For<IAuditService>(), CatalogSettings.With(), TimeProvider.System, NullLogger<NodeFirmwareSteps>.Instance);
        var target = new RedfishTarget(TestData.Datacenter(), "pve1", new Uri("https://bmc.test/"), "root", MotDePasseCarte.Saisi("x"));
        var plan = new FirmwarePlan(target, ManagementCardKind.Idrac,
            new RedfishReading(HostPowerState.On, null, null, new RedfishAction("/redfish/v1/Systems/1/Actions/ComputerSystem.Reset", ["GracefulRestart"]), [], null), [], []);
        var pending = new ConcurrentQueue<string>();
        // An update waits for the reboot; its task is already finished when reread.
        pending.Enqueue("/redfish/v1/TaskService/Tasks/1");
        var step = steps.RestartStep(plan, _User, pending, _ => Task.FromResult(refusal));
        var context = new JobStepContext("job1", 0, _ => Task.CompletedTask, _ => Task.CompletedTask);

        ApiException? refused = null;
        try
        {
            await step.Run!(context, CancellationToken.None);
        }
        catch (ApiException ex)
        {
            refused = ex;
        }

        Assert.That(redfish.Posts, Is.EqualTo(resets));
        Assert.That(refused is not null, Is.EqualTo(refusal is not null), refused?.Message);
        if (refusal is not null)
            Assert.That(refused!.Message, Does.Contain(refusal).And.Contain("à la main"));
    }

    /// <summary>A card that misses an answer while it writes an image is read again until the end of the maximum duration.</summary>
    [Test]
    public async Task UpdateStep_WhenTheCardMissesAnAnswer_ShouldKeepFollowingTheTask()
    {
        var redfish = new FakeRedfish { Monitor = "/redfish/v1/TaskService/Tasks/1" };
        redfish.Answers.Enqueue(() => throw new RedfishException("no answer"));
        var (steps, plan) = Updates(redfish);

        var error = await RunAsync(steps.UpdateSteps(plan, _User, new ConcurrentQueue<string>())[0]);

        Assert.That(error, Is.Null, error?.Message);
        Assert.That(redfish.Posts, Is.EqualTo(1));
    }

    /// <summary>End of a writing unknown: no other image is sent and the host is not restarted; a retry follows the same task instead of sending again.</summary>
    [Test]
    public async Task UpdateStep_WhenTheEndOfTheWritingIsUnknown_ShouldBlockTheNextOneAndTheRestartUntilItIsKnown()
    {
        var redfish = new FakeRedfish { Monitor = "/redfish/v1/TaskService/Tasks/1", Running = true };
        var (steps, plan) = Updates(redfish, updateMinutes: 0);
        var pending = new ConcurrentQueue<string>();
        pending.Enqueue("/redfish/v1/TaskService/Tasks/0");
        var updates = steps.UpdateSteps(plan, _User, pending);
        var restart = steps.RestartStep(plan, _User, pending);

        var first = await RunAsync(updates[0]);
        var second = await RunAsync(updates[1]);
        var reset = await RunAsync(restart);
        var postsWhileUnknown = redfish.Posts;
        redfish.Running = false;
        var again = await RunAsync(updates[0]);
        var postsAfterRetry = redfish.Posts;
        var next = await RunAsync(updates[1]);

        Assert.Multiple(() =>
        {
            Assert.That(first, Is.Not.Null, "durée dépassée");
            Assert.That(second?.Message, Does.Contain("BIOS"), "dit ce qui n'est pas fini");
            Assert.That(reset, Is.Not.Null);
            Assert.That(postsWhileUnknown, Is.EqualTo(1));
            Assert.That(again, Is.Null, again?.Message);
            Assert.That(postsAfterRetry, Is.EqualTo(1), "suivie, pas renvoyée");
            Assert.That(next, Is.Null, next?.Message);
            Assert.That(redfish.Posts, Is.EqualTo(2));
        });
    }

    private static (NodeFirmwareSteps Steps, FirmwarePlan Plan) Updates(FakeRedfish redfish, int updateMinutes = 60)
    {
        var steps = new NodeFirmwareSteps(Substitute.For<IDbContextFactory<WilcoDbContext>>(), Substitute.For<IEncryptionService>(), Substitute.For<IInventoryService>(),
            redfish, Substitute.For<IAuditService>(), CatalogSettings.With((MaterielSettings.UpdateMinutes, updateMinutes), (MaterielSettings.TaskPollSeconds, 1)),
            TimeProvider.System, NullLogger<NodeFirmwareSteps>.Instance);
        var target = new RedfishTarget(TestData.Datacenter(), "pve1", new Uri("https://bmc.test/"), "root", MotDePasseCarte.Saisi("x"));
        FirmwareItem[] items = [new("/fw/bios", "BIOS", "1.0", true), new("/fw/perc", "PERC H755", "1.0", true)];
        FirmwareCatalogEntry[] catalog = [new("BIOS", "2.0", "http://depot.test/bios.exe"), new("PERC", "2.0", "http://depot.test/perc.exe")];
        var reading = new RedfishReading(HostPowerState.On, null, null, new RedfishAction("/redfish/v1/Systems/1/Actions/ComputerSystem.Reset", ["GracefulRestart"]),
            items, new RedfishAction("/redfish/v1/UpdateService/Actions/UpdateService.SimpleUpdate", []));
        return (steps, new FirmwarePlan(target, ManagementCardKind.Idrac, reading, catalog, NodeHardwareRules.Rows(items, catalog)));
    }

    private static async Task<ApiException?> RunAsync(JobStep step)
    {
        try
        {
            await step.Run!(new JobStepContext("job1", 0, _ => Task.CompletedTask, _ => Task.CompletedTask), CancellationToken.None);
            return null;
        }
        catch (ApiException ex)
        {
            return ex;
        }
    }

    /// <summary>Card whose every reread task is finished (or <see cref="Running" />); counts the actions (POST) received.</summary>
    private sealed class FakeRedfish : IRedfishClient
    {
        public int Posts { get; private set; }

        /// <summary>Task announced by each POST (null: none).</summary>
        public string? Monitor { get; init; }

        public bool Running { get; set; }

        /// <summary>Answers given first, before the ordinary one.</summary>
        public Queue<Func<System.Text.Json.JsonElement>> Answers { get; } = new();

        public Task<System.Text.Json.JsonElement> GetAsync(RedfishTarget target, string path, CancellationToken ct) =>
            Task.FromResult(Answers.TryDequeue(out var answer)
                ? answer()
                : System.Text.Json.JsonDocument.Parse(Running ? """{"TaskState":"Running","TaskStatus":"OK"}""" : """{"TaskState":"Completed","TaskStatus":"OK"}""")
                    .RootElement.Clone());

        public Task<RedfishReply> PostAsync(RedfishTarget target, string path, object body, AppUser user, CancellationToken ct)
        {
            Posts++;
            return Task.FromResult(new RedfishReply(HttpStatusCode.NoContent, null, Monitor is null ? null : new Uri(Monitor, UriKind.Relative)));
        }
    }
}
