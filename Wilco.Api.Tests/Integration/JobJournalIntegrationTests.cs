using System.Net;
using System.Net.Http.Json;
using Entities.Models;
using Entities.Settings;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Data;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     wilco journal of each element of a job, against the fake Proxmox: a maintenance has a journal at each level (job,
///     subtask, step), readable also after an API restart (events in the database), without secrets; unknown step or job: 404.
/// </summary>
[TestFixture]
public sealed class JobJournalIntegrationTests
{
    private const string Node = "pve-node-03";

    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;

    [TearDown]
    public async Task TearDown()
    {
        _Client.Dispose();
        await _Factory.DisposeAsync();
    }

    [Test]
    public async Task GetJournal_WhenMaintenanceFinished_ShouldGiveEveryLevelItsOwnJournalAndKeepItAfterARestart()
    {
        var dc = await SetUpAsync();
        var started = await StartAsync(dc.Id);
        var done = await WaitAsync(started.Id);

        var whole = await JournalAsync(_Client, started.Id);
        var phases = new List<JobJournalDto>();
        foreach (var phase in done.Phases)
            phases.Add(await JournalAsync(_Client, started.Id, $"?phase={phase.Index}"));
        var steps = new List<JobJournalDto>();
        foreach (var step in done.Steps)
            steps.Add(await JournalAsync(_Client, started.Id, $"?step={step.Index}"));
        var unknownStep = await _Client.GetAsync($"/api/jobs/{started.Id}/journal?step=9999");
        var unknownJob = await _Client.GetAsync("/api/jobs/inconnu/journal");

        // New instance on the same database: empty memory, the journal comes from the database.
        await using var restarted = new ApiFactory(settings: new Dictionary<string, string> { ["ConnectionStrings:Wilco"] = _Factory.ConnectionString });
        using var client = restarted.CreateClient();
        var reread = await JournalAsync(client, started.Id);

        Assert.Multiple(() =>
        {
            Assert.That(done.IsFinished, Is.True);
            Assert.That(whole.Running, Is.False);
            Assert.That(done.Steps, Is.Not.Empty);
            Assert.That(done.Phases.Count, Is.EqualTo(phases.Count));
            Assert.That(phases.Select(p => p.Lines.Count), Has.All.GreaterThan(0), "chaque sous-tâche a un journal");
            Assert.That(steps.Select(s => s.Lines.Count), Has.All.GreaterThan(0), "chaque étape a un journal");
            Assert.That(steps.Zip(done.Steps).Where(x => x.Second.State is JobState.Ok or JobState.Warning or JobState.Error).Select(x => x.First.Lines[^1].Kind),
                Has.All.EqualTo(JobJournalKind.End), "une étape finie se termine par sa fin");
            Assert.That(whole.Lines.Select(l => l.Step).Distinct().Order(), Is.EquivalentTo(done.Steps.Select(s => s.Index)), "le job couvre toutes ses étapes");
            Assert.That(whole.Lines.Where(l => l.Step >= 0).All(l => l.StepLabel.Length > 0), Is.True, "libellé de l'étape sur un journal de plusieurs étapes");
            Assert.That(steps.SelectMany(s => s.Lines).Where(l => l.Kind != JobJournalKind.Output).All(l => l.At is not null), Is.True, "tout est horodaté sauf la sortie");
            Assert.That(done.Steps.Where(s => s.Upid is not null).All(s => whole.Lines.Any(l => l.Upid == s.Upid)), Is.True, "UPID des tâches lancées");
            Assert.That(unknownStep.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(unknownJob.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(reread.Lines.Select(l => (l.Step, l.Kind, l.Text)), Is.EqualTo(whole.Lines.Select(l => (l.Step, l.Kind, l.Text))),
                "journal identique après redémarrage");
        });
    }

    [Test]
    public async Task Purge_WhenJobExpires_ShouldRemoveItsJournalEventsWithIt()
    {
        var dc = await SetUpAsync();
        var started = await StartAsync(dc.Id);
        await WaitAsync(started.Id);
        var store = _Factory.Services.GetRequiredService<IJobRepository>();
        var before = await store.GetStepEventsAsync(started.Id, CancellationToken.None);

        var purged = await store.PurgeAsync(DateTimeOffset.UtcNow.AddDays(1), CancellationToken.None);
        var after = await store.GetStepEventsAsync(started.Id, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(before, Is.Not.Empty, "les événements sont gardés en base");
            Assert.That(purged, Is.GreaterThan(0));
            Assert.That(after, Is.Empty, "supprimés avec le job par la rétention existante");
        });
    }

    private async Task<DatacenterDto> SetUpAsync()
    {
        _Factory = new ApiFactory();
        await _Factory.InitializeFakePveAsync(o => o with { CephFlags = [], CephRecovery = TimeSpan.Zero });
        _Client = _Factory.CreateClient();
        var saved = await _Client.PutAsJsonAsync($"/api/settings/{MaintenanceSettings.PollSeconds.Key}", new SettingUpdateRequest { Value = "1" });
        Assert.That(saved.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        var response = await _Client.PostAsJsonAsync("/api/datacenters", ApiFactory.FakeDatacenter("DC " + Guid.NewGuid().ToString("N")[..6], DatacenterProtection.Test));
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<DatacenterDto>>(ApiFactory.Json);
        Assert.That(body?.Success, Is.True, body?.Error?.Message);
        return body!.Data!;
    }

    private async Task<JobDto> StartAsync(string dcId)
    {
        var request = new MaintenanceRequest { Operations = MaintenanceOperations.Prepare | MaintenanceOperations.Control };
        var response = await _Client.PostAsJsonAsync($"/api/datacenters/{dcId}/maintenance/{Node}", request, ApiFactory.Json);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json);
        Assert.That(body!.Success, Is.True, body.Error?.Message);
        return body.Data!;
    }

    /// <summary>Waits for the end of the job; every manual action gets "Done".</summary>
    private async Task<JobDto> WaitAsync(string id)
    {
        var deadline = DateTime.UtcNow.AddSeconds(120);
        var answered = new HashSet<int>();
        while (DateTime.UtcNow < deadline)
        {
            var job = (await _Client.GetFromJsonAsync<ApiResponse<JobDto>>($"/api/jobs/{id}", ApiFactory.Json))!.Data!;
            if (job.IsFinished)
            {
                // End audited after the last write: let the database writes finish.
                await Task.Delay(500);
                return job;
            }

            foreach (var step in job.Steps.Where(s => s is { State: JobState.Waiting, Manual: not null } && answered.Add(s.Index)))
                await _Client.PostAsJsonAsync($"/api/jobs/{id}/steps/{step.Index}/manual", new JobManualRequest { Resolution = JobManualResolution.Done }, ApiFactory.Json);
            await Task.Delay(200);
        }

        throw new AssertionException($"Le job {id} n'est pas terminé à temps");
    }

    private static async Task<JobJournalDto> JournalAsync(HttpClient client, string id, string query = "")
    {
        var body = await client.GetFromJsonAsync<ApiResponse<JobJournalDto>>($"/api/jobs/{id}/journal{query}", ApiFactory.Json);
        Assert.That(body!.Success, Is.True, body.Error?.Message);
        return body.Data!;
    }
}
