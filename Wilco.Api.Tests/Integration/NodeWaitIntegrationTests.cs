using System.Net.Http.Json;
using Entities.Models;
using Entities.Settings;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Task of a job whose node goes down during the follow-up, against the fake Proxmox: the step waits for the node in yellow,
///     ends on its return with the real outcome of the task (cut off by the shutdown), and "Retry the task" restarts it alone.
/// </summary>
[TestFixture]
public sealed class NodeWaitIntegrationTests
{
    private const int VmId = 102;
    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;
    private DatacenterDto _Datacenter = null!;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _Factory = new ApiFactory();
        await _Factory.InitializeFakePveAsync(pve: o => o with { TaskDuration = TimeSpan.FromSeconds(4) }, seed: 1);
        _Client = _Factory.CreateClient();
        await _Client.PutAsJsonAsync($"/api/settings/{OperationsSettings.LockWaitPollSeconds.Key}", new SettingUpdateRequest { Value = "1" });
        _Datacenter = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        await _Client.ArmAsync(_Datacenter.Id);
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Client.Dispose();
        await _Factory.DisposeAsync();
    }

    [Test]
    public async Task BulkMigrate_WhenTheSourceNodeStopsDuringTheTask_ShouldWaitInYellowThenOfferToRetryTheTask()
    {
        var guest = await GetAsync<GuestDetailDto>($"/api/datacenters/{_Datacenter.Id}/guests/{VmId}");
        var source = guest.Summary.Node;
        var target = new[] { "pve-node-01", "pve-node-02", "pve-node-03" }.First(n => n != source);

        var started = await PostAsync<JobDto>("/api/guests/bulk-migrate",
            new BulkMigrateRequest { TargetNode = target, Targets = [new GuestTarget { DatacenterId = _Datacenter.Id, VmId = VmId, Name = guest.Summary.Name }] });
        await WaitAsync(started.Id, j => j.Steps.Single().Upid is not null);
        _Factory.FakePveState.NodeCommand(source, "shutdown");
        var waiting = await WaitAsync(started.Id, j => j.Steps.Single().Watch is not null);
        _Factory.FakePveState.PowerOn(source);
        var lost = await WaitAsync(started.Id, j => j.IsFinished);

        var retry = await _Client.PostAsync($"/api/jobs/{started.Id}/steps/0/retry", null);
        var retried = await WaitAsync(started.Id, j => j.IsFinished && j.Steps.Single().Upid != lost.Steps.Single().Upid);
        var moved = await GetAsync<GuestDetailDto>($"/api/datacenters/{_Datacenter.Id}/guests/{VmId}");

        Assert.Multiple(() =>
        {
            Assert.That(waiting.Steps.Single().Watch?.Reason, Does.Contain(source), "l'étape attend le nœud, en jaune");
            Assert.That(waiting.State, Is.EqualTo(JobState.Running), "pas d'échec pendant l'attente");
            Assert.That(lost.Steps.Single().State, Is.EqualTo(JobState.Error), string.Join(" | ", lost.Steps.Select(s => s.Message)));
            Assert.That(lost.Steps.Single().Message, Does.Contain("unexpected status"), "vraie issue de la tâche, relue à son retour");
            Assert.That(lost.Steps.Single().CanRetry, Is.True, "« Relancer la tâche » proposé");
            Assert.That(retry.IsSuccessStatusCode, Is.True, retry.ReasonPhrase);
            Assert.That(retried.Steps.Single().State, Is.EqualTo(JobState.Ok), string.Join(" | ", retried.Steps.Select(s => s.Message)));
            Assert.That(retried.State, Is.EqualTo(JobState.Ok), "job refermé avec son nouveau bilan");
            Assert.That(moved.Summary.Node, Is.EqualTo(target));
        });
    }

    private Task<JobDto> WaitAsync(string id, Func<JobDto, bool> done) => _Client.WaitJobAsync(id, 90, done);

    private Task<T> GetAsync<T>(string url) => _Client.GetDataAsync<T>(url);

    private Task<T> PostAsync<T>(string url, object body) => _Client.PostDataAsync<T>(url, body);
}
