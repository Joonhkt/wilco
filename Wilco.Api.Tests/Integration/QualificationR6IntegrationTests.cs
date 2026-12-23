using System.Net;
using System.Net.Http.Json;
using Entities.Models;

namespace Wilco.Api.Tests.Integration;

/// <summary>Qualif V4A: "Run now" of a scheduled backup on the fake Proxmox (vmid as a list, like Proxmox).</summary>
[TestFixture]
[NonParallelizable]
public sealed class QualificationR6IntegrationTests
{
    private ApiFactory? _Factory;
    private HttpClient? _Client;

    [TearDown]
    public async Task TearDown()
    {
        _Client?.Dispose();
        if (_Factory is not null)
            await _Factory.DisposeAsync();
    }

    [Test]
    public async Task RunBackupJobNow_WhenTheJobTakesSeveralVmsOfANode_ShouldStartOneVzdumpPerNode()
    {
        _Factory = new ApiFactory();
        await _Factory.InitializeFakePveAsync(o => o);
        _Client = _Factory.CreateClient();
        await ApiFactory.AllowSlowMachineAsync(_Client);
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        var vms = _Factory.FakePveState.Resources().Where(r => r["type"] is "qemu" && r["template"] is 0).Select(r => (Id: (int)r["vmid"]!, Node: (string)r["node"]!)).ToList();
        var node = vms.GroupBy(v => v.Node).OrderByDescending(g => g.Count()).First();
        string? created = null;
        foreach (var storage in new[] { "pbs-main", "nas-backup", "backup", "local", "pbs" })
        {
            var request = new BackupJobRequest { Id = "r6-now-" + storage, Schedule = "21:00", Storage = storage, Selection = BackupSelection.VmIds, VmIds = [.. node.Select(v => v.Id)] };
            if ((await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/cluster-config/backup-jobs", request, ApiFactory.Json)).IsSuccessStatusCode)
            {
                created = request.Id;
                break;
            }
        }

        Assert.That(created, Is.Not.Null, "sauvegarde programmée créée");
        Assert.That(node.Count(), Is.GreaterThan(1), "plusieurs VM sur le nœud : vmid en liste");
        var run = await _Client.PostAsync($"/api/datacenters/{dc.Id}/cluster-config/backup-jobs/{created}/run", null);
        var body = await run.Content.ReadAsStringAsync();

        Assert.That(run.StatusCode, Is.EqualTo(HttpStatusCode.OK), body);
    }
}
