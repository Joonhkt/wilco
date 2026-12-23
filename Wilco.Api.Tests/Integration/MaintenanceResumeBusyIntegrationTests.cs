using System.Net;
using System.Net.Http.Json;
using Entities.Models;
using Entities.Settings;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Auth;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Integration;

/// <summary>Resumption of a maintenance during a Ceph operation, wilco's noout after a stop (qualification).</summary>
[TestFixture]
[NonParallelizable]
public sealed class MaintenanceResumeBusyIntegrationTests
{
    private const string Node = "pve-node-03";
    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _Factory = new ApiFactory(settings: new Dictionary<string, string> { ["Wilco:SimulatedNodeShell"] = "true" });
        await _Factory.InitializeFakePveAsync(o => o with { CephFlags = [], CephRecovery = TimeSpan.Zero });
        _Client = _Factory.CreateClient();
        var saved = await _Client.PutAsJsonAsync($"/api/settings/{MaintenanceSettings.PollSeconds.Key}", new SettingUpdateRequest { Value = "1" });
        Assert.That(saved.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        await ApiFactory.AllowSlowMachineAsync(_Client);
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Client.Dispose();
        await _Factory.DisposeAsync();
    }

    private async Task<DatacenterDto> DcAsync() => await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);

    private async Task<ApiResponse<JobDto>> StartAsync(string dc, MaintenanceRequest request, string node = Node)
    {
        var r = await _Client.PostAsJsonAsync($"/api/datacenters/{dc}/maintenance/{node}", request, ApiFactory.Json);
        return (await r.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json))!;
    }

    private async Task<T> GetAsync<T>(string url)
    {
        var body = await _Client.GetFromJsonAsync<ApiResponse<T>>(url, ApiFactory.Json);
        return body!.Data!;
    }

    private async Task<JobDto> WaitAsync(string id, Func<JobDto, bool> cond, int seconds = 90)
    {
        var end = DateTime.UtcNow.AddSeconds(seconds);
        JobDto job;
        do
        {
            job = await GetAsync<JobDto>($"/api/jobs/{id}");
            if (cond(job))
                return job;
            await Task.Delay(250);
        } while (DateTime.UtcNow < end);
        Assert.Fail($"timeout job {id}: " + string.Join(" | ", job.Steps.Select(s => $"{s.Label}={s.State}:{s.Message}")));
        return job;
    }

    private static readonly MaintenanceRequest _GateRequest = new()
    {
        Operations = MaintenanceOperations.Prepare | MaintenanceOperations.Evacuate | MaintenanceOperations.Control | MaintenanceOperations.Return,
        ManualOperations = MaintenanceOperations.Return
    };

    private async Task<JobDto> StoppedAtGateAsync(string dc)
    {
        var start = await StartAsync(dc, _GateRequest);
        Assert.That(start.Success, Is.True, start.Error?.Message);
        await WaitAsync(start.Data!.Id, j => j.Steps.Any(s => s is { State: JobState.Waiting, Manual.Gate: true }), 150);
        await _Client.PostAsync($"/api/jobs/{start.Data.Id}/cancel", null);
        return await WaitAsync(start.Data.Id, j => j.IsFinished, 60);
    }

    private async Task<(TaskCompletionSource Release, JobDto Job)> FakeCephJobAsync(string dcId)
    {
        using var scope = _Factory.Services.CreateScope();
        var runner = _Factory.Services.GetRequiredService<JobRunner>();
        var inventory = scope.ServiceProvider.GetRequiredService<IInventoryService>();
        var record = await inventory.GetDatacenterAsync(dcId, CancellationToken.None);
        var release = new TaskCompletionSource();
        var job = await runner.StartAsync(ToolIds.CephRestart, "Redémarrer Ceph (test)", record, AppUser.System,
            [new JobStep("attente", async ct => { await release.Task.WaitAsync(ct); return null; })], 1);
        return (release, job);
    }

    [Test]
    public async Task Resume_WhenACephJobRuns_ShouldBeRefusedWithTheReason()
    {
        var dc = await DcAsync();
        var stopped = await StoppedAtGateAsync(dc.Id);
        var (release, ceph) = await FakeCephJobAsync(dc.Id);
        try
        {
            var resume = await _Client.PostAsync($"/api/datacenters/{dc.Id}/maintenance/resume/{stopped.Id}", null);
            var body = await resume.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json);
            if (body!.Success)
                await _Client.PostAsync($"/api/jobs/{stopped.Id}/cancel", null);
            Assert.Multiple(() =>
            {
                Assert.That(body.Success, Is.False, "reprise acceptée pendant une opération Ceph");
                Assert.That(resume.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
                Assert.That(body.Error?.Message, Does.Contain(ceph.Title));
            });
        }
        finally
        {
            release.TrySetResult();
            await WaitAsync(ceph.Id, j => j.IsFinished, 30);
        }
    }

    [Test]
    public async Task Cancel_WhenNooutWasSetByTheMaintenance_ShouldBeWilcosInCephPause()
    {
        var dc = await DcAsync();
        // Stopped at the reboot green light: noout set by it, kept for the resumption.
        var start = await StartAsync(dc.Id, new MaintenanceRequest
        {
            Operations = MaintenanceOperations.Prepare | MaintenanceOperations.Evacuate | MaintenanceOperations.Reboot | MaintenanceOperations.Control | MaintenanceOperations.Return,
            ManualOperations = MaintenanceOperations.Reboot, Reboot = MaintenanceRebootMode.Always
        });
        Assert.That(start.Success, Is.True, start.Error?.Message);
        await WaitAsync(start.Data!.Id, j => j.Steps.Any(s => s is { State: JobState.Waiting, Manual.Gate: true }), 150);
        await _Client.PostAsync($"/api/jobs/{start.Data.Id}/cancel", null);
        await WaitAsync(start.Data.Id, j => j.IsFinished, 60);
        var pause = await GetAsync<CephPauseDto>($"/api/datacenters/{dc.Id}/ceph/pause");
        Assert.That(pause.Flags.FirstOrDefault(f => f.Name == "noout")?.Set, Is.True, "noout posé par la maintenance arrêtée");
        Assert.That(pause.AskNoout, Is.False, "noout de la maintenance présenté comme posé par quelqu'un d'autre");

        // "Resume" Ceph without an answer: wilco's noout is removed along with the others.
        var resume = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/ceph/pause", new CephPauseRequest { Pause = false }, ApiFactory.Json);
        Assert.That((await resume.Content.ReadFromJsonAsync<ApiResponse<OperationResult>>(ApiFactory.Json))!.Success, Is.True);
        bool? noout = true;
        for (var i = 0; i < 40 && noout == true; i++)
        {
            await Task.Delay(250);
            noout = (await GetAsync<CephPauseDto>($"/api/datacenters/{dc.Id}/ceph/pause")).Flags.FirstOrDefault(f => f.Name == "noout")?.Set;
        }

        Assert.That(noout, Is.False, "noout de la maintenance laissé sur Ceph");
    }
}
