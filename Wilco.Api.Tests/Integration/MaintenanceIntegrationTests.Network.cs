using System.Net;
using System.Net.Http.Json;
using Entities.Models;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Network change prepared on a node and not applied: Proxmox applies it when the node starts, without any automatic rollback. A maintenance
///     that stops the node is refused, at the launch then right before the order.
/// </summary>
public sealed partial class MaintenanceIntegrationTests
{
    [TestCase(MaintenanceOperations.Reboot)]
    [TestCase(MaintenanceOperations.Shutdown)]
    public async Task Start_WhenANetworkChangeIsPendingOnTheNode_ShouldRefuseAndNameTheNode(MaintenanceOperations stop)
    {
        var dc = await SetUpAsync();
        _Factory.FakePveState.AddPendingNetworkForTest(Node);

        var response = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/maintenance/{Node}",
            new MaintenanceRequest { Operations = MaintenanceOperations.Evacuate | stop, Reboot = MaintenanceRebootMode.Always }, ApiFactory.Json);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), body?.Error?.Message ?? "lancée");
            Assert.That(body?.Error?.Message, Does.Contain(Node).And.Contain("réseau"));
            Assert.That(_Factory.FakePveState.HasPendingNetwork(Node), Is.True, "les changements de la personne restent en attente");
        });
    }

    [Test]
    public async Task Preview_WhenANetworkChangeIsPendingButTheNodeIsNotStopped_ShouldNotBlock()
    {
        var dc = await SetUpAsync();
        _Factory.FakePveState.AddPendingNetworkForTest(Node);

        var preview = await GetAsync<MaintenancePreviewDto>($"/api/datacenters/{dc.Id}/maintenance/{Node}/preview?operations={MaintenanceOperations.Evacuate}");

        Assert.That(preview.Checks.Where(c => c.Status == MaintenanceCheckStatus.Blocking).Select(c => c.Message), Is.Empty);
    }

    [Test]
    public async Task Reboot_WhenANetworkChangeIsPreparedAfterTheLaunch_ShouldNotRestartTheNode()
    {
        var dc = await SetUpAsync(o => o);
        var state = _Factory.FakePveState;
        var job = await StartAsync(dc.Id, new MaintenanceRequest
        {
            Operations = MaintenanceOperations.Evacuate | MaintenanceOperations.Reboot, Reboot = MaintenanceRebootMode.Always, ManualOperations = MaintenanceOperations.Reboot
        });
        var gate = Question(await WaitAsync(job.Id, j => j.IsFinished || Question(j) is not null));
        Assert.That(gate?.Manual?.Gate, Is.True, "feu vert du redémarrage");
        var orders = 0;
        state.OnWrite = (_, path) =>
        {
            if (path.Contains($"/nodes/{Node}/status", StringComparison.Ordinal))
                Interlocked.Increment(ref orders);
            return Wilco.FakePve.WriteFault.None;
        };
        try
        {
            state.AddPendingNetworkForTest(Node);
            await ResolveAsync(job.Id, gate!.Index, JobManualResolution.Done);
            var stopped = await WaitAsync(job.Id, j => j.IsFinished || j.Phases.Any(p => p.AwaitingDecision), seconds: 150);

            Assert.Multiple(() =>
            {
                Assert.That(orders, Is.Zero, "aucun ordre envoyé au nœud");
                Assert.That(stopped.Steps.Where(s => s.State == JobState.Error).Select(s => s.Message), Has.Some.Contains(Node).And.Some.Contains("réseau"), Failures(stopped));
                Assert.That(state.HasPendingNetwork(Node), Is.True);
            });
        }
        finally
        {
            state.OnWrite = null;
        }
    }

    [Test]
    public async Task PreviewCluster_WhenANetworkChangeIsPendingOnAServerToRestart_ShouldBlockAndNameItOnlyWhenServersRestart()
    {
        var dc = await SetUpAsync();
        _Factory.FakePveState.AddPendingNetworkForTest(Node);
        var url = $"/api/datacenters/{dc.Id}/maintenance/cluster/preview";

        var restart = await GetAsync<ClusterUpdatePreviewDto>($"{url}?action=Reboot");
        var move = await GetAsync<ClusterUpdatePreviewDto>($"{url}?action=MoveOnly");

        Assert.Multiple(() =>
        {
            Assert.That(restart.Blocked, Does.Contain(Node).And.Contain("réseau"));
            Assert.That(move.Blocked, Is.Null);
        });
    }
}
