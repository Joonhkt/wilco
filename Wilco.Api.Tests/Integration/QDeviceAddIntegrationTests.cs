using System.Net.Http.Json;
using Entities.Models;
using Entities.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Data;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Health, "Add a QDevice" through the API on the fake 2-node Proxmox: a PBS reached by the key offered as host of the
///     qnetd, refused without arming in Production, then the three steps once armed (qnetd, corosync-qdevice, pvecm qdevice setup).
/// </summary>
[TestFixture]
[NonParallelizable]
public sealed class QDeviceAddIntegrationTests
{
    private const string QnetdAddress = "10.0.100.50";

    [Test]
    public async Task QDeviceAdd_WhenAPbsIsJoined_ShouldRefuseUnarmedThenRunTheThreeStepsArmed()
    {
        await using var factory = new ApiFactory(settings: new Dictionary<string, string> { ["Wilco:SimulatedNodeShell"] = "true" });
        await factory.InitializeFakePveAsync(o => o with { NodeCount = 2 });
        using var client = factory.CreateClient();
        var dc = await ApiFactory.CreateDatacenterAsync(client, DatacenterProtection.Production);
        var pbsResponse = await client.PostAsJsonAsync("/api/pbs", ApiFactory.FakePbsServer("PBS QDevice"));
        var pbs = (await pbsResponse.Content.ReadFromJsonAsync<ApiResponse<DatacenterDto>>(ApiFactory.Json))!.Data!;
        Assert.That((await client.PostAsync("/api/node-ssh/key", null)).IsSuccessStatusCode, Is.True);
        foreach (var node in new[] { "pve-node-01", "pve-node-02", $"{NodeSshRules.PbsNode}" })
            await client.PostAsync($"/api/node-ssh/test/{(node == NodeSshRules.PbsNode ? pbs.Id : dc.Id)}/{node}", null);
        // The fake PBS answers under a name: its retained address becomes an IPv4, like a PBS reached by its IP.
        await using (var db = await factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync())
            await db.NodeSshHosts.Where(h => h.DatacenterId == pbs.Id).ExecuteUpdateAsync(s => s.SetProperty(h => h.Address, QnetdAddress));
        Assert.That((await client.PostAsync("/api/health/refresh", null)).IsSuccessStatusCode, Is.True);
        var url = $"/api/health/fix/quorum-two-nodes/-?target={dc.Id}";
        var fix = (await client.GetFromJsonAsync<ApiResponse<HealthFixDto>>(url, ApiFactory.Json))!.Data!;

        var refused = await client.PostAsJsonAsync(url, new { Shown = "autre-hote" }, ApiFactory.Json);
        var locked = await client.PostAsJsonAsync(url, new { fix.Shown }, ApiFactory.Json);
        await client.ArmAsync(dc.Id);
        var done = await client.PostAsJsonAsync(url, new { fix.Shown }, ApiFactory.Json);
        var body = await done.Content.ReadFromJsonAsync<ApiResponse<OperationResult>>(ApiFactory.Json);
        var finished = body?.Data?.Job is { } job ? await WaitAsync(client, job.Id) : null;
        var commands = factory.FakePveState.HealthCommands;

        Assert.Multiple(() =>
        {
            Assert.That(fix.QDevice?.Hosts.Single(h => h.Id == pbs.Id).Blocker, Is.Null, "PBS joint par la clé, adresse IPv4 : proposé");
            Assert.That(fix.Shown, Is.EqualTo(pbs.Id), "premier hôte proposé choisi d'office");
            Assert.That(fix.Blocker, Is.Null);
            Assert.That(refused.IsSuccessStatusCode, Is.False, "hôte hors de la liste : refusé");
            Assert.That(locked.IsSuccessStatusCode, Is.False, "non armé en Production : veto");
            Assert.That(body?.Success, Is.True, body?.Error?.Message);
            Assert.That(finished, Is.Not.Null.And.Property(nameof(JobDto.IsFinished)).True);
            Assert.That(finished?.Failed, Is.Zero, string.Join(" | ", finished?.Steps.Select(s => s.Message) ?? []));
            Assert.That(finished?.Steps, Has.Count.EqualTo(4), "les trois étapes, puis la fin qui ne laisse rien derrière un arrêt");
            Assert.That(commands, Does.Contain("root-pubkey").And.Contain("qdevice-install").And.Contain($"qdevice-setup {QnetdAddress}"));
            Assert.That(commands, Has.None.EqualTo("qdevice-uninstall"), "aucun retour arrière sur un succès");
        });
    }

    private static async Task<JobDto?> WaitAsync(HttpClient client, string id)
    {
        var deadline = DateTime.UtcNow.AddSeconds(60);
        JobDto? last = null;
        while (DateTime.UtcNow < deadline)
        {
            last = (await client.GetFromJsonAsync<ApiResponse<JobDto>>($"/api/jobs/{id}", ApiFactory.Json))?.Data;
            if (last is { IsFinished: true })
                return last;
            await Task.Delay(200);
        }

        return last;
    }
}
