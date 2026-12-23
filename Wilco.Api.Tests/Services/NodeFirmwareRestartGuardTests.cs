using System.Collections.Concurrent;
using System.Net;
using Entities.Interfaces;
using Entities.Models;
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

    /// <summary>Card whose every reread task is finished; counts the actions (POST) received.</summary>
    private sealed class FakeRedfish : IRedfishClient
    {
        public int Posts { get; private set; }

        public Task<System.Text.Json.JsonElement> GetAsync(RedfishTarget target, string path, CancellationToken ct) =>
            Task.FromResult(System.Text.Json.JsonDocument.Parse("""{"TaskState":"Completed","TaskStatus":"OK"}""").RootElement.Clone());

        public Task<RedfishReply> PostAsync(RedfishTarget target, string path, object body, AppUser user, CancellationToken ct)
        {
            Posts++;
            return Task.FromResult(new RedfishReply(HttpStatusCode.NoContent, null, null));
        }
    }
}
