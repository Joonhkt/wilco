using System.Net;
using System.Net.Http.Json;
using Entities.Models;

namespace Wilco.Api.Tests.Integration;

/// <summary>"Test the restore" against the fake Proxmox and the fake PBS: only one test at a time per datacenter, even if two requests arrive together.</summary>
[TestFixture]
public sealed class PbsRestoreTestIntegrationTests
{
    private const string Ns = "pve-test";
    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;
    private DatacenterDto _Datacenter = null!;
    private DatacenterDto _Server = null!;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _Factory = new ApiFactory(settings: new Dictionary<string, string> { ["Wilco:SimulatedNodeShell"] = "true" });
        await _Factory.InitializeFakePveAsync(pve => pve with { PbsServer = "fake-pbs.test" }, pbs => pbs with { PbsNamespaces = [Ns] });
        _Client = _Factory.CreateClient();
        _Datacenter = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        _Server = await _Client.PostDataAsync<DatacenterDto>("/api/pbs", ApiFactory.FakePbsServer("PBS essais"));
        await _Client.ArmAsync(_Datacenter.Id);
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Client.Dispose();
        await _Factory.DisposeAsync();
    }

    [Test]
    public async Task Start_WhenTwoStartsRace_ShouldRunOnlyOne()
    {
        var snapshot = (await _Client.GetDataAsync<IReadOnlyList<PbsSnapshotDto>>($"/api/pbs/{_Server.Id}/datastores/backups/snapshots?type=vm&backupId=100&ns={Ns}"))[0];
        var url = $"/api/datacenters/{_Datacenter.Id}/pbs-restore/{_Server.Id}/backups/test?ns={Ns}";
        var request = new PbsRestoreTestRequest { BackupType = snapshot.BackupType, BackupId = snapshot.BackupId };

        var responses = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => _Client.PostAsJsonAsync(url, request, ApiFactory.Json)));
        var jobs = new List<string>();
        foreach (var response in responses.Where(r => r.IsSuccessStatusCode))
        {
            if ((await response.Content.ReadFromJsonAsync<ApiResponse<OperationResult>>(ApiFactory.Json))?.Data?.Job is { } job)
                jobs.Add(job.Id);
        }

        foreach (var id in jobs)
            await _Client.WaitJobAsync(id, 180);

        Assert.Multiple(() =>
        {
            Assert.That(responses.Count(r => r.IsSuccessStatusCode), Is.EqualTo(1), "un seul test démarre : les autres sont refusés « déjà en cours »");
            Assert.That(responses.Count(r => r.StatusCode == HttpStatusCode.Conflict), Is.EqualTo(3));
        });
    }
}
