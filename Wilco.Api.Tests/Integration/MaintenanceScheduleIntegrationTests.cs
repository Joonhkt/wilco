using System.Net;
using System.Net.Http.Json;
using Entities.Models;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Data;
using Wilco.Api.Services;
using Wilco.Api.Tests.Support;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Scheduled maintenances and evacuations, against the fake Proxmox: schedule, list, cancel, refusal of a past time
///     and of an unarmed production datacenter, then launch at the set time (a job like any other), all audited.
/// </summary>
[TestFixture]
public sealed class MaintenanceScheduleIntegrationTests
{
    private const string Node = "pve-node-03";

    private readonly ScalableTimeProvider _Clock = new();
    private ApiFactory _Factory = null!;
    /// <summary>API served with <see cref="_Clock" /> (the set time brought forward without waiting for it): client and services use it.</summary>
    private WebApplicationFactory<Program> _Api = null!;
    private HttpClient _Client = null!;

    // One API for the whole class, reset before each test (database, fake cluster, settings, real time).
    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _Factory = new ApiFactory();
        await _Factory.InitializeFakePveAsync();
        _Api = _Factory.WithClock(_Clock);
        _Client = _Api.CreateClient();
    }

    [SetUp]
    public Task SetUp()
    {
        _Clock.Reset();
        return _Factory.ResetSharedAsync(_Api);
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Client.Dispose();
        await _Api.DisposeAsync();
        await _Factory.DisposeAsync();
    }

    [Test]
    public async Task Schedule_ShouldBeListedThenCancelledAndAudited()
    {
        var client = _Client;
        var dc = await ApiFactory.CreateDatacenterAsync(client, DatacenterProtection.Test);
        // Time entered in Paris (+02:00), as the launch window sends it.
        var runAt = DateTimeOffset.UtcNow.AddHours(8).ToOffset(TimeSpan.FromHours(2));

        var scheduled = await ScheduleAsync(client, dc.Id, runAt);
        var listed = await ListAsync(client);
        var past = await PostAsync(client, dc.Id, DateTimeOffset.UtcNow.AddMinutes(-5));
        var cancel = await client.DeleteAsync($"/api/maintenance/scheduled/{scheduled.Id}");
        var after = await ListAsync(client);
        var audit = await GetAsync<AuditPage>(client, $"/api/audit?action={AuditActions.MaintenanceSchedule}");
        var unscheduled = await GetAsync<AuditPage>(client, $"/api/audit?action={AuditActions.MaintenanceUnschedule}");

        Assert.Multiple(() =>
        {
            Assert.That(listed.Single().Title, Is.EqualTo(scheduled.Title));
            Assert.That(listed.Single().Node, Is.EqualTo(Node));
            Assert.That(listed.Single().RunAt, Is.EqualTo(runAt).Within(TimeSpan.FromSeconds(1)));
            Assert.That(listed.Single().Maintenance.Operations, Is.EqualTo(MaintenanceOperations.Evacuate), "la demande gardée : l'assistant se rouvre dessus");
            Assert.That(past.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), "heure passée");
            Assert.That(cancel.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(after, Is.Empty);
            // "Unschedule" has its own audit line, no longer mixed up with "Scheduled maintenance".
            Assert.That(audit.Items, Has.Count.EqualTo(1), "programmée");
            Assert.That(unscheduled.Items, Has.Count.EqualTo(1), "puis déprogrammée");
        });
    }

    [Test]
    public async Task Schedule_WhenThePlanAddsOperations_ShouldTitleWhatWillRun()
    {
        // The list of schedules said "reboot" when the job evacuates, reboots then brings back (title of the launch window).
        var client = _Client;
        var dc = await ApiFactory.CreateDatacenterAsync(client, DatacenterProtection.Test);
        var request = new MaintenanceRequest { Operations = MaintenanceOperations.Reboot };
        var previewed = await client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/maintenance/{Node}/preview", request, ApiFactory.Json);
        var preview = (await previewed.Content.ReadFromJsonAsync<ApiResponse<MaintenancePreviewDto>>(ApiFactory.Json))!.Data!;

        var response = await client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/maintenance/{Node}/schedule",
            new MaintenanceScheduleRequest { Maintenance = request, RunAt = DateTimeOffset.UtcNow.AddHours(8) }, ApiFactory.Json);
        var scheduled = (await response.Content.ReadFromJsonAsync<ApiResponse<ScheduledMaintenanceDto>>(ApiFactory.Json))!.Data!;

        Assert.Multiple(() =>
        {
            Assert.That(preview.Operations, Is.Not.EqualTo(request.Operations), "le plan ajoute évacuer et récupérer : le nœud porte des VM");
            Assert.That(scheduled.Title, Is.EqualTo(global::Entities.Services.MaintenancePlanner.Title(Node, preview.Operations)));
            Assert.That(scheduled.Maintenance.Operations, Is.EqualTo(request.Operations), "la demande reste telle que saisie : l'assistant se rouvre dessus");
        });
    }

    [Test]
    public async Task ScheduleAsync_WhenPasskeyRequired_ShouldRefuseWithClearMessage()
    {
        // No signed scope yet covers a scheduled job; clear refusal when scheduling.
        var client = _Client;
        var dc = await ApiFactory.CreateDatacenterAsync(client);
        await ProductionPasskeyTestSetup.SetAsync(_Api.Services, true);

        var refused = await PostAsync(client, dc.Id, DateTimeOffset.UtcNow.AddHours(8));
        var body = await refused.Content.ReadFromJsonAsync<ApiResponse<ScheduledMaintenanceDto>>(ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(refused.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(body?.Error?.Message, Is.EqualTo(global::Entities.Resources.Messages.Error_Passkey_NoSchedule));
        });
    }

    [Test]
    public async Task Schedule_WhenTheProductionDatacenterIsNotArmed_ShouldBeRefusedAndAudited()
    {
        var client = _Client;
        var dc = await ApiFactory.CreateDatacenterAsync(client);

        var refused = await PostAsync(client, dc.Id, DateTimeOffset.UtcNow.AddHours(8));
        var audit = await GetAsync<AuditPage>(client, $"/api/audit?action={AuditActions.MaintenanceSchedule}");

        Assert.Multiple(() =>
        {
            Assert.That(refused.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "l'armement donné en programmant vaut pour l'heure prévue : il le faut");
            Assert.That(audit.Items.Single().Success, Is.False, "refus tracé (le middleware laisse à l'opération un datacenter verrouillé)");
            Assert.That(audit.Items.Single().Details, Does.Contain("non programmée"));
        });
    }

    [Test]
    public async Task RunDue_WhenTheHourHasCome_ShouldStartTheMaintenanceInTheNameOfItsAuthor()
    {
        var client = _Client;
        var dc = await ApiFactory.CreateDatacenterAsync(client, DatacenterProtection.Test);
        await ScheduleAsync(client, dc.Id, DateTimeOffset.UtcNow.AddSeconds(2));
        _Clock.Advance(TimeSpan.FromSeconds(2.5));

        await _Api.Services.GetRequiredService<IMaintenanceScheduleService>().RunDueAsync(CancellationToken.None);

        var left = await ListAsync(client);
        var audit = await GetAsync<AuditPage>(client, $"/api/audit?action={AuditActions.MaintenanceSchedule}");
        var jobs = await GetAsync<IReadOnlyList<JobDto>>(client, "/api/jobs");
        Assert.Multiple(() =>
        {
            Assert.That(left.Select(l => l.State), Is.EqualTo(new[] { ScheduledMaintenanceState.Done }), "devenue un job, gardée « Faite »");
            Assert.That(audit.Items.Count(e => e.Success), Is.EqualTo(2), "programmée, puis lancée à l'heure dite");
            Assert.That(audit.Items.Any(e => e.Details!.Contains("heure programmée", StringComparison.Ordinal)), Is.True);
            Assert.That(jobs.Any(j => j.Tool == ToolIds.Maintenance && j.DatacenterId == dc.Id), Is.True, "le job de maintenance a démarré");
        });
    }

    [Test]
    public async Task Start_WhenAReopenedScheduleIsLaunchedNow_ShouldRemoveIt()
    {
        var client = _Client;
        var dc = await ApiFactory.CreateDatacenterAsync(client, DatacenterProtection.Test);
        var scheduled = await ScheduleAsync(client, dc.Id, DateTimeOffset.UtcNow.AddHours(8));

        var start = await client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/maintenance/{Node}?replaces={scheduled.Id}",
            new MaintenanceRequest { Operations = MaintenanceOperations.Evacuate }, ApiFactory.Json);

        var left = await ListAsync(client);
        var audit = await GetAsync<AuditPage>(client, $"/api/audit?action={AuditActions.MaintenanceSchedule}");
        Assert.Multiple(() =>
        {
            Assert.That(start.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(left, Is.Empty, "elle ne relancera pas à son heure");
            Assert.That(audit.Items.Any(e => e.Details!.Contains("lancement immédiat", StringComparison.Ordinal)), Is.True);
        });
    }

    [Test]
    public async Task RunDue_WhenTheTestDatacenterWentIntoProduction_ShouldRefuseWithoutArmingIt()
    {
        var client = _Client;
        var dc = await ApiFactory.CreateDatacenterAsync(client, DatacenterProtection.Test);
        await ScheduleAsync(client, dc.Id, DateTimeOffset.UtcNow.AddSeconds(2));
        var put = await client.PutAsJsonAsync($"/api/datacenters/{dc.Id}", ApiFactory.FakeDatacenter(dc.Name, DatacenterProtection.Production, ""), ApiFactory.Json);
        _Clock.Advance(TimeSpan.FromSeconds(2.5));

        await _Api.Services.GetRequiredService<IMaintenanceScheduleService>().RunDueAsync(CancellationToken.None);

        var left = await ListAsync(client);
        var after = await GetAsync<DatacenterDto>(client, $"/api/datacenters/{dc.Id}");
        var jobs = await GetAsync<IReadOnlyList<JobDto>>(client, "/api/jobs");
        Assert.Multiple(() =>
        {
            Assert.That(put.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(left.Single().State, Is.EqualTo(ScheduledMaintenanceState.Failed));
            Assert.That(left.Single().Message, Does.Contain("production"));
            Assert.That(after.Arming.IsArmed, Is.False, "jamais armé d'office : aucun armement donné en programmant");
            Assert.That(jobs.Any(j => j.Tool == ToolIds.Maintenance && j.DatacenterId == dc.Id), Is.False);
        });
    }

    [Test]
    public async Task RunDue_WhenTheHourIsLongPast_ShouldRefuseItAsHourExceeded()
    {
        var client = _Client;
        var dc = await ApiFactory.CreateDatacenterAsync(client, DatacenterProtection.Test);
        var scheduled = await ScheduleAsync(client, dc.Id, DateTimeOffset.UtcNow.AddHours(8));
        // API stopped during the slot: the time passed 2 h ago (maximum delay: 30 min by default).
        await UpdateAsync(_Api, scheduled.Id, DateTimeOffset.UtcNow.AddHours(-2), ScheduledMaintenanceState.Pending);

        await _Api.Services.GetRequiredService<IMaintenanceScheduleService>().RunDueAsync(CancellationToken.None);

        var left = await ListAsync(client);
        var jobs = await GetAsync<IReadOnlyList<JobDto>>(client, "/api/jobs");
        Assert.Multiple(() =>
        {
            Assert.That(left.Single().State, Is.EqualTo(ScheduledMaintenanceState.Failed));
            Assert.That(left.Single().Message, Does.Contain("Heure dépassée"));
            Assert.That(jobs.Any(j => j.Tool == ToolIds.Maintenance && j.DatacenterId == dc.Id), Is.False);
        });
    }

    [Test]
    public async Task Schedule_WhenItReplacesAnother_ShouldAuditTheRemovedOne()
    {
        var client = _Client;
        var dc = await ApiFactory.CreateDatacenterAsync(client, DatacenterProtection.Test);
        var scheduled = await ScheduleAsync(client, dc.Id, DateTimeOffset.UtcNow.AddHours(8));

        var replace = await client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/maintenance/{Node}/schedule", new MaintenanceScheduleRequest
        {
            Maintenance = new MaintenanceRequest { Operations = MaintenanceOperations.Evacuate }, RunAt = DateTimeOffset.UtcNow.AddHours(9), Replaces = scheduled.Id
        }, ApiFactory.Json);
        var audit = await GetAsync<AuditPage>(client, $"/api/audit?action={AuditActions.MaintenanceSchedule}");

        Assert.Multiple(() =>
        {
            Assert.That(replace.IsSuccessStatusCode, Is.True);
            Assert.That(audit.Items, Has.Count.EqualTo(3), "programmée, remplacée, programmée");
            Assert.That(audit.Items.Any(i => i.Details?.Contains("remplacée par une nouvelle programmation", StringComparison.Ordinal) == true), Is.True);
        });
    }

    [Test]
    public async Task CancelAndReplace_WhenTheScheduleIsBeingLaunched_ShouldBeRefusedAndItShouldNeverBeRelaunched()
    {
        var client = _Client;
        var dc = await ApiFactory.CreateDatacenterAsync(client, DatacenterProtection.Test);
        var scheduled = await ScheduleAsync(client, dc.Id, DateTimeOffset.UtcNow.AddHours(8));
        // Reserved by the scheduler (launch in progress), its time has come.
        await UpdateAsync(_Api, scheduled.Id, DateTimeOffset.UtcNow.AddMinutes(-1), ScheduledMaintenanceState.Running);
        var schedules = _Api.Services.GetRequiredService<IMaintenanceScheduleService>();

        var cancel = await client.DeleteAsync($"/api/maintenance/scheduled/{scheduled.Id}");
        var replace = await client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/maintenance/{Node}/schedule", new MaintenanceScheduleRequest
        {
            Maintenance = new MaintenanceRequest { Operations = MaintenanceOperations.Evacuate }, RunAt = DateTimeOffset.UtcNow.AddHours(9), Replaces = scheduled.Id
        }, ApiFactory.Json);
        await schedules.RunDueAsync(CancellationToken.None);
        var during = await ListAsync(client);
        // Still "running" long after its time (API stopped during the launch): marked interrupted, not restarted.
        await UpdateAsync(_Api, scheduled.Id, DateTimeOffset.UtcNow.AddHours(-3), ScheduledMaintenanceState.Running);
        await schedules.RunDueAsync(CancellationToken.None);
        var after = await ListAsync(client);
        var jobs = await GetAsync<IReadOnlyList<JobDto>>(client, "/api/jobs");

        Assert.Multiple(() =>
        {
            Assert.That(cancel.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(replace.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "pas de 500 ni de doublon");
            Assert.That(during.Single().State, Is.EqualTo(ScheduledMaintenanceState.Running), "réservée : jamais relancée");
            Assert.That(after.Single().State, Is.EqualTo(ScheduledMaintenanceState.Failed));
            Assert.That(jobs.Any(j => j.Tool == ToolIds.Maintenance && j.DatacenterId == dc.Id), Is.False);
        });
    }

    [Test]
    public async Task RunDue_WhenTheKeyThatScheduledItIsGone_ShouldRefuseAuditAndTellItsAuthorInTheBell()
    {
        // Scheduled by an API/MCP key (its number is kept with the permission entries); key gone at the set time = refused.
        await using var factory = new ApiFactory();
        await factory.InitializeFakePveAsync();
        using var client = factory.CreateClient();
        var dc = await ApiFactory.CreateDatacenterAsync(client, DatacenterProtection.Test);
        await ScheduleAsync(client, dc.Id, DateTimeOffset.UtcNow.AddSeconds(2));
        await using (var db = await factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync())
        {
            var row = await db.ScheduledMaintenances.SingleAsync();
            var inputs = System.Text.Json.JsonSerializer.Deserialize<Wilco.Api.Auth.AccessInputs>(row.AccessJson, ApiFactory.Json)!;
            row.AccessJson = System.Text.Json.JsonSerializer.Serialize(inputs with { KeyId = 987654 }, ApiFactory.Json);
            await db.SaveChangesAsync();
        }

        await Task.Delay(TimeSpan.FromSeconds(2.5));
        await factory.Services.GetRequiredService<IMaintenanceScheduleService>().RunDueAsync(CancellationToken.None);

        var left = await ListAsync(client);
        var audit = await GetAsync<AuditPage>(client, $"/api/audit?action={AuditActions.MaintenanceSchedule}");
        var bell = (await GetAsync<BellDto>(client, "/api/bell")).Items.Where(i => i.Key.StartsWith("tasks:plan-key:", StringComparison.Ordinal)).ToList();
        var jobs = await GetAsync<IReadOnlyList<JobDto>>(client, "/api/jobs");
        Assert.Multiple(() =>
        {
            Assert.That(left.Single().State, Is.EqualTo(ScheduledMaintenanceState.Failed));
            Assert.That(left.Single().Message, Does.Contain("révoquée"));
            Assert.That(audit.Items.Count(e => !e.Success), Is.EqualTo(1), "refus audité");
            Assert.That(bell, Has.Count.EqualTo(1), "l'auteur est prévenu dans la cloche");
            Assert.That(jobs.Any(j => j.Tool == ToolIds.Maintenance), Is.False, "rien n'a été lancé");
        });
    }

    // A key's schedules are taken over when it is renewed.
    [Test]
    public async Task RunDue_WhenTheKeyThatScheduledItWasRenewed_ShouldRunWithTheNewKey()
    {
        await using var factory = new ApiFactory();
        await factory.InitializeFakePveAsync();
        using var client = factory.CreateClient();
        var dc = await ApiFactory.CreateDatacenterAsync(client, DatacenterProtection.Test);
        using var made = await client.PostAsJsonAsync("/api/me/tokens",
            new ApiTokenCreateRequest { Name = "plan", Days = 7, Scope = global::Entities.Services.ApiTokenScopes.WriteAll }, ApiFactory.Json);
        var key = (await made.Content.ReadFromJsonAsync<ApiResponse<ApiTokenCreatedDto>>(ApiFactory.Json))!.Data!;
        await ScheduleAsync(client, dc.Id, DateTimeOffset.UtcNow.AddSeconds(2));
        var contexts = factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>();
        await using (var db = await contexts.CreateDbContextAsync())
        {
            var row = await db.ScheduledMaintenances.SingleAsync();
            var inputs = System.Text.Json.JsonSerializer.Deserialize<Wilco.Api.Auth.AccessInputs>(row.AccessJson, ApiFactory.Json)!;
            row.AccessJson = System.Text.Json.JsonSerializer.Serialize(inputs with { KeyId = key.Info.Id }, ApiFactory.Json);
            await db.SaveChangesAsync();
        }

        using var renewed = await client.PostAsJsonAsync($"/api/me/tokens/{key.Info.Id}/renew", new { });
        var fresh = (await renewed.Content.ReadFromJsonAsync<ApiResponse<ApiTokenCreatedDto>>(ApiFactory.Json))!.Data!;
        await Task.Delay(TimeSpan.FromSeconds(2.5));
        await factory.Services.GetRequiredService<IMaintenanceScheduleService>().RunDueAsync(CancellationToken.None);

        await using var read = await contexts.CreateDbContextAsync();
        var stored = System.Text.Json.JsonSerializer.Deserialize<Wilco.Api.Auth.AccessInputs>((await read.ScheduledMaintenances.SingleAsync()).AccessJson, ApiFactory.Json)!;
        var left = await ListAsync(client);
        Assert.Multiple(() =>
        {
            Assert.That(stored.KeyId, Is.EqualTo(fresh.Info.Id), "reprise par la nouvelle clé");
            Assert.That(left.Single().Message ?? "", Does.Not.Contain("révoquée"), "pas refusée");
            Assert.That(left.Single().State, Is.Not.EqualTo(ScheduledMaintenanceState.Failed));
        });
    }

    [Test]
    public async Task RunDue_WhenTheLaunchIsRefused_ShouldDisarmAndAuditTheRefusalOnce()
    {
        var client = _Client;
        var dc = await ApiFactory.CreateDatacenterAsync(client);
        await client.ArmAsync(dc.Id);
        // A maintenance of the node is already running (it waits for the guided HA maintenance command: nothing to write, disarming does not stop it).
        var first = await client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/maintenance/{Node}",
            new MaintenanceRequest { Operations = MaintenanceOperations.HaMaintenance }, ApiFactory.Json);
        await ScheduleAsync(client, dc.Id, DateTimeOffset.UtcNow.AddSeconds(2));
        (await client.DeleteAsync(ArmingHttp.DatacenterArming(dc.Id))).Dispose();
        _Clock.Advance(TimeSpan.FromSeconds(2.5));

        await _Api.Services.GetRequiredService<IMaintenanceScheduleService>().RunDueAsync(CancellationToken.None);

        var left = await ListAsync(client);
        var after = await GetAsync<DatacenterDto>(client, $"/api/datacenters/{dc.Id}");
        var schedule = await GetAsync<AuditPage>(client, $"/api/audit?action={AuditActions.MaintenanceSchedule}");
        var tool = await GetAsync<AuditPage>(client, $"/api/audit?action={AuditActions.RunTool}");
        Assert.Multiple(() =>
        {
            Assert.That(first.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(left.Single().State, Is.EqualTo(ScheduledMaintenanceState.Failed), "une maintenance du nœud tourne déjà");
            Assert.That(after.Arming.IsArmed, Is.False, "armée pour le lancement, désarmée après le refus");
            Assert.That(schedule.Items.Count(e => !e.Success), Is.Zero, "le refus est audité par la maintenance, pas une 2e fois");
            Assert.That(tool.Items.Count(e => !e.Success), Is.EqualTo(1));
        });
    }

    [Test]
    public async Task RunDue_WhenTheProductionLaunchStarts_ShouldArmTheJobOnlyNotItsAuthor()
    {
        var client = _Client;
        var dc = await ApiFactory.CreateDatacenterAsync(client);
        await client.ArmAsync(dc.Id);
        await ScheduleAsync(client, dc.Id, DateTimeOffset.UtcNow.AddSeconds(2));
        (await client.DeleteAsync(ArmingHttp.DatacenterArming(dc.Id))).Dispose();
        _Clock.Advance(TimeSpan.FromSeconds(2.5));

        await _Api.Services.GetRequiredService<IMaintenanceScheduleService>().RunDueAsync(CancellationToken.None);

        var left = await ListAsync(client);
        var after = await GetAsync<DatacenterDto>(client, $"/api/datacenters/{dc.Id}");
        var jobs = await GetAsync<IReadOnlyList<JobDto>>(client, "/api/jobs");
        Assert.Multiple(() =>
        {
            Assert.That(left.Select(l => l.State), Is.EqualTo(new[] { ScheduledMaintenanceState.Done }), "lancée, gardée « Faite »");
            Assert.That(jobs.Any(j => j.Tool == ToolIds.Maintenance && j.DatacenterId == dc.Id), Is.True);
            Assert.That(after.Arming.IsArmed, Is.False, "l'armement donné au lancement reste au job seul");
        });
    }

    private static async Task UpdateAsync(WebApplicationFactory<Program> factory, int id, DateTimeOffset runAt, ScheduledMaintenanceState state)
    {
        await using var db = await factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync();
        await db.ScheduledMaintenances.Where(s => s.Id == id).ExecuteUpdateAsync(s => s.SetProperty(x => x.RunAt, runAt).SetProperty(x => x.State, state));
    }

    private static async Task<ScheduledMaintenanceDto> ScheduleAsync(HttpClient client, string dcId, DateTimeOffset runAt)
    {
        var response = await PostAsync(client, dcId, runAt);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<ScheduledMaintenanceDto>>(ApiFactory.Json);
        Assert.That(body!.Success, Is.True, body.Error?.Message);
        return body.Data!;
    }

    private static Task<HttpResponseMessage> PostAsync(HttpClient client, string dcId, DateTimeOffset runAt) =>
        client.PostAsJsonAsync($"/api/datacenters/{dcId}/maintenance/{Node}/schedule",
            new MaintenanceScheduleRequest { Maintenance = new MaintenanceRequest { Operations = MaintenanceOperations.Evacuate }, RunAt = runAt }, ApiFactory.Json);

    private static Task<IReadOnlyList<ScheduledMaintenanceDto>> ListAsync(HttpClient client) =>
        GetAsync<IReadOnlyList<ScheduledMaintenanceDto>>(client, "/api/maintenance/scheduled");

    private static Task<T> GetAsync<T>(HttpClient client, string url) => client.GetDataAsync<T>(url);
}
