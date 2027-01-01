using System.Net;
using System.Net.Http.Json;
using Entities.Models;

namespace Wilco.Api.Tests.Integration;

/// <summary>What the person saw before the launch is what is done: snapshots deleted before a move, VMs shut down for their local disk.</summary>
public sealed partial class MaintenanceIntegrationTests
{
    [Test]
    public async Task Start_WhenASnapshotWasTakenAfterThePreview_ShouldNotDeleteItNorTheOthersOfThatVm()
    {
        const string first = "pve-node-01";
        var dc = await SetUpAsync();
        foreach (var (name, count) in new[] { ("avant-maj", 2), ("pris-ensuite", 3) })
        {
            _Factory.FakePveState.CreateSnapshot(_Factory.FakePveState.Guest(first, "qemu", 100), name, null, vmState: false);
            var deadline = DateTime.UtcNow.AddSeconds(30);
            while (_Factory.FakePveState.Snapshots(_Factory.FakePveState.Guest(first, "qemu", 100)).Count < count && DateTime.UtcNow < deadline)
                await Task.Delay(100);
        }

        var response = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/maintenance/{first}", new
        {
            Operations = MaintenanceOperations.Evacuate, DeleteSnapshots = true, ArrivalStorages = _CephArrival,
            SnapshotsSeen = new Dictionary<int, string[]> { [100] = ["avant-maj"] }
        }, ApiFactory.Json);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json);
        var texts = body?.Error?.Message ?? "";
        if (body?.Data is { } job)
        {
            var stopped = await WaitAsync(job.Id, j => j.IsFinished || Question(j) is not null || j.Phases.Any(p => p.AwaitingDecision), seconds: 150);
            texts = string.Join(" | ", stopped.Steps.Select(s => $"{s.Message} {s.Manual?.Instruction}"));
        }

        var node = (await GuestsAsync(dc.Id)).Single(g => g.VmId == 100).Node;
        Assert.Multiple(() =>
        {
            Assert.That(_Factory.FakePveState.Snapshots(_Factory.FakePveState.Guest(node, "qemu", 100)).Select(s => s["name"]),
                Is.SupersetOf(new[] { "avant-maj", "pris-ensuite" }), "aucun snapshot supprimé : la VM est mise de côté");
            Assert.That(texts, Does.Contain("pris-ensuite"), "dit");
        });
    }

    [Test]
    public async Task StartCluster_WhenAVmWouldBeShutDownWithoutHavingBeenShown_ShouldRefuseAndNameIt()
    {
        var dc = await SetUpAsync();
        var url = $"/api/datacenters/{dc.Id}/maintenance/cluster";
        var plan = (await GetAsync<ClusterUpdatePreviewDto>($"{url}/preview")).Plan!;
        var guest = plan.LocalDiskGuests.First(g => g.Choice == MaintenanceLocalDisks.Migrate);

        // Shown as migrated, shut down by what is launched.
        var response = await _Client.PostAsJsonAsync(url, new
        {
            ArrivalStorages = _CephEverywhere, LocalDisks = new Dictionary<int, MaintenanceLocalDisks> { [guest.VmId] = MaintenanceLocalDisks.Shutdown },
            LocalDisksSeen = plan.LocalDiskGuests
        }, ApiFactory.Json);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), body?.Error?.Message ?? "lancée");
            Assert.That(body?.Error?.Message, Does.Contain($"{guest.Name} ({guest.VmId})"));
        });
    }
}
