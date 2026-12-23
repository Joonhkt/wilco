using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Auth;
using Wilco.Api.Controllers;
using Wilco.Api.Data;
using Wilco.FakePve;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     "Restart Ceph on a node" (Tools › Ceph, No. 32·13) against the fake Proxmox: pve-node-01 carries a monitor, manager, 4 OSDs and the active MDS,
///     pve-node-02 a standby MDS. The job sets noout, asks Ceph before each daemon (ok-to-stop), fails the active MDS over to its standby, restarts
///     one daemon at a time, removes noout and checks Ceph; a daemon Ceph refuses to stop stops the job there.
/// </summary>
[TestFixture]
public sealed class CephRestartIntegrationTests
{
    private readonly SharedApiHosts _Hosts = new();
    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;

    [TearDown]
    public void TearDown() => _Client.Dispose();

    [OneTimeTearDown]
    public async Task OneTimeTearDown() => await _Hosts.DisposeAsync();

    [Test]
    public async Task Restart_WhenCephAgrees_ShouldRestartEveryDaemonInOrderArmedAndAudited()
    {
        var dc = await SetUpAsync();
        var production = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Production);
        await JoinAsync(production);
        var unarmed = await _Client.PostAsJsonAsync($"/api/datacenters/{production.Id}/ceph/restart", new CephRestartRequest { Node = "pve-node-01" }, ApiFactory.Json);
        var plan = await GetAsync<CephRestartPlanDto>($"/api/datacenters/{dc.Id}/ceph/restart-plan?node=pve-node-01");
        var planGate = typeof(CephSetupController).GetMethod(nameof(CephSetupController.RestartPlanAsync))!;

        var done = await WaitAsync((await PostAsync<JobDto>($"/api/datacenters/{dc.Id}/ceph/restart", new CephRestartRequest { Node = "pve-node-01" })).Id);
        var after = await GetAsync<CephOverviewDto>($"/api/datacenters/{dc.Id}/ceph/overview?refresh=true");
        var audit = await GetAsync<AuditPage>($"/api/audit?action={AuditActions.CephDaemonsRestart}&datacenterId={dc.Id}&pageSize=100");

        Assert.Multiple(() =>
        {
            Assert.That(unarmed.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "production non armée");
            Assert.That((planGate.GetCustomAttribute<AuthorizeAttribute>()?.Roles, planGate.GetCustomAttribute<FunctionAttribute>()?.Function),
                Is.EqualTo((UserRoles.ManageCeph, Capabilities.NodesMaintenance)), "l'aperçu lance ceph-ok-to-stop par la clé : gestion de Ceph seulement");
            Assert.That((plan.CanRestart, plan.MdsActive, plan.MdsStandby, plan.Monitor?.Answer, plan.Osds?.Answer, plan.Mds?.Answer),
                Is.EqualTo((true, true, true, CephStopAnswer.Yes, CephStopAnswer.Yes, CephStopAnswer.Yes)));
            Assert.That(done.State, Is.EqualTo(JobState.Ok), Steps(done));
            Assert.That((done.Tool, done.Title), Is.EqualTo((ToolIds.CephRestart, "Redémarrage de Ceph sur pve-node-01")));
            Assert.That(done.OperationNumber, Does.StartWith("3213"), "Ceph · redémarrer les démons (docs/numeros.md)");
            Assert.That(_Factory.FakePveState.CephRestarts, Is.EqualTo(new[]
            {
                "pve-node-01/mon.pve-node-01", "pve-node-01/mgr.pve-node-01", "pve-node-01/osd.0", "pve-node-01/osd.1", "pve-node-01/osd.2", "pve-node-01/osd.3",
                "pve-node-01/mds.pve-node-01"
            }), "moniteur, manager, OSD par numéro, MDS en dernier, un par un");
            Assert.That(done.Steps.Single(s => s.Label == "Redémarrer mds.pve-node-01").Message, Does.Contain("MDS pve-node-01 passé à un secours"));
            Assert.That(after.Flags.Select(f => f.Name), Has.No.Member("noout"), "noout retiré à la fin");
            Assert.That(audit.Items.Where(e => e.Success).Select(e => e.Details), Has.Some.EqualTo("noout = 1").And.Some.Contains("Redémarrer osd.3"));
        });
    }

    [Test]
    public async Task Restart_WhenCephRefusesAnOsd_ShouldStopThereAndRemoveNoout()
    {
        var dc = await SetUpAsync(o => o with { CephNotOkToStop = ["osd.1"] });
        Assert.That((await _Client.PutAsJsonAsync($"/api/settings/{CephSettings.OsdBackSeconds.Key}", new SettingUpdateRequest { Value = "5" })).StatusCode,
            Is.EqualTo(HttpStatusCode.OK));
        var plan = await GetAsync<CephRestartPlanDto>($"/api/datacenters/{dc.Id}/ceph/restart-plan?node=pve-node-01");

        var done = await WaitAsync((await PostAsync<JobDto>($"/api/datacenters/{dc.Id}/ceph/restart", new CephRestartRequest { Node = "pve-node-01" })).Id);
        var after = await GetAsync<CephOverviewDto>($"/api/datacenters/{dc.Id}/ceph/overview?refresh=true");

        Assert.Multiple(() =>
        {
            Assert.That((plan.CanRestart, plan.Osds?.Answer), Is.EqualTo((false, CephStopAnswer.No)), "la fenêtre grise le bouton");
            Assert.That(plan.Osds?.Text, Does.Contain("EBUSY"), "phrase de Ceph");
            Assert.That(done.State, Is.EqualTo(JobState.Warning), Steps(done));
            Assert.That(done.Steps.Single(s => s.Label == "Redémarrer osd.1").Message, Does.Contain("Ceph refuse l'arrêt de osd.1"));
            Assert.That(_Factory.FakePveState.CephRestarts, Is.EqualTo(new[] { "pve-node-01/mon.pve-node-01", "pve-node-01/mgr.pve-node-01", "pve-node-01/osd.0" }),
                "rien après le démon refusé");
            Assert.That(after.Flags.Select(f => f.Name), Has.No.Member("noout"), "noout retiré même en échec");
        });
    }

    [Test]
    public async Task Restart_WhileCephDoesNotAgreeYet_ShouldShowTheWaitOnTheStepWithTheTryAndTheDeadline()
    {
        var dc = await SetUpAsync(o => o with { CephNotOkToStop = ["osd.1"] });
        Assert.That((await _Client.PutAsJsonAsync($"/api/settings/{CephSettings.OsdBackSeconds.Key}", new SettingUpdateRequest { Value = "120" })).StatusCode,
            Is.EqualTo(HttpStatusCode.OK));
        var started = await PostAsync<JobDto>($"/api/datacenters/{dc.Id}/ceph/restart", new CephRestartRequest { Node = "pve-node-01" });

        var waiting = await _Client.WaitJobAsync(started.Id, 60, j => j.IsFinished || j.Steps.Any(s => s.Label == "Redémarrer osd.1" && s.Message is { Length: > 0 }));
        await _Client.PostAsJsonAsync($"/api/jobs/{started.Id}/cancel", new { }, ApiFactory.Json);
        await WaitAsync(started.Id);

        Assert.That(waiting.Steps.Single(s => s.Label == "Redémarrer osd.1").Message,
            Does.Match(@"^En attente : Ceph ne permet pas encore d'arrêter osd\.1 \(essai \d+, jusqu'à \d{2}:\d{2}\)$"), Steps(waiting));
    }

    [Test]
    public async Task Restart_WhenInterruptedWhileCephRefuses_ShouldNotRestartThatDaemonAndRemoveNoout()
    {
        var dc = await SetUpAsync(o => o with { CephNotOkToStop = ["osd.1"] });
        Assert.That((await _Client.PutAsJsonAsync($"/api/settings/{CephSettings.OsdBackSeconds.Key}", new SettingUpdateRequest { Value = "120" })).StatusCode,
            Is.EqualTo(HttpStatusCode.OK));
        var started = await PostAsync<JobDto>($"/api/datacenters/{dc.Id}/ceph/restart", new CephRestartRequest { Node = "pve-node-01" });
        await _Client.WaitJobAsync(started.Id, 60, j => j.IsFinished || j.Steps.Any(s => s.Label == "Redémarrer osd.1" && s.State == JobState.Running));
        var clock = System.Diagnostics.Stopwatch.StartNew();

        await _Client.PostAsJsonAsync($"/api/jobs/{started.Id}/cancel", new { }, ApiFactory.Json);
        var done = await WaitAsync(started.Id);
        var after = await GetAsync<CephOverviewDto>($"/api/datacenters/{dc.Id}/ceph/overview?refresh=true");

        Assert.Multiple(() =>
        {
            Assert.That(clock.Elapsed, Is.LessThan(TimeSpan.FromSeconds(60)), "l'attente de l'accord de Ceph s'arrête sur l'interruption");
            Assert.That(done.Steps.Single(s => s.Label == "Redémarrer osd.1").State, Is.EqualTo(JobState.Cancelled), Steps(done));
            Assert.That(_Factory.FakePveState.CephRestarts, Has.No.Member("pve-node-01/osd.1"), "jamais redémarré après l'interruption");
            Assert.That(after.Flags.Select(f => f.Name), Has.No.Member("noout"), "noout retiré");
        });
    }

    [Test]
    public async Task Restart_WhenTheApiRestartsMidJob_ShouldRemoveTheNooutItSetAndAuditIt()
    {
        var dc = await SetUpAsync();
        // Job written by an instance stopped while osd.1 restarted: noout set by it, its end never played.
        var stale = new JobDto
        {
            Id = "ceph-coupe", Tool = ToolIds.CephRestart, Title = "Redémarrage de Ceph sur pve-node-01", DatacenterId = dc.Id, DatacenterName = dc.Name,
            RequestedBy = "alice@example.com", StartedAt = DateTimeOffset.UtcNow.AddMinutes(-5), State = JobState.Running,
            Steps =
            [
                new JobStepDto { Index = 0, Label = Messages.CephAlign_Step_Noout, State = JobState.Ok, Message = Messages.CephAlign_NooutSet },
                new JobStepDto { Index = 1, Label = "Redémarrer osd.1", State = JobState.Running },
                new JobStepDto { Index = 2, Label = Messages.CephAlign_Step_NooutEnd, State = JobState.Pending }
            ]
        };
        await _Factory.Services.GetRequiredService<IJobRepository>().SaveAsync(stale, CancellationToken.None);

        // Same database, same key and same vault (datacenter token): the API restarted, not another installation.
        await using var restarted = new ApiFactory(settings: new Dictionary<string, string>
        {
            ["ConnectionStrings:Wilco"] = _Factory.ConnectionString, ["Wilco:DataDirectory"] = _Factory.DataDirectory,
            ["Encryption:MasterKey"] = _Factory.Services.GetRequiredService<IConfiguration>()["Encryption:MasterKey"]!
        });
        await restarted.InitializeFakePveAsync(o => o with { CephRecovery = TimeSpan.Zero, CephFlags = ["noout"] }, seed: 1);
        using var client = restarted.CreateClient();
        // Background removal after startup: noout reread then the audit written right after it.
        var deadline = DateTime.UtcNow.AddSeconds(30);
        AuditPage audit;
        do
        {
            await Task.Delay(200);
            audit = await client.GetDataAsync<AuditPage>($"/api/audit?action={AuditActions.CephDaemonsRestart}&datacenterId={dc.Id}&pageSize=20");
        } while (audit.Items.Count == 0 && DateTime.UtcNow < deadline);
        using var pve = restarted.CreateFakePveClient();
        var noout = await pve.GetFromJsonAsync<JsonElement>("api2/json/cluster/ceph/flags/noout");

        Assert.Multiple(() =>
        {
            Assert.That(noout.GetProperty("data").GetInt32(), Is.Zero, "noout du job interrompu retiré au démarrage");
            Assert.That(audit.Items.Where(e => e.Success).Select(e => (e.Details, e.UserEmail)),
                Has.Member(("noout = 0 (Redémarrage de Ceph sur pve-node-01)", "alice@example.com")), "audité au nom du lanceur");
        });
    }

    private async Task<DatacenterDto> SetUpAsync(Func<FakePveOptions, FakePveOptions>? variant = null)
    {
        _Factory = await _Hosts.GetAsync(settings: new Dictionary<string, string> { ["Wilco:SimulatedNodeShell"] = "true" });
        await _Factory.InitializeFakePveAsync(o =>
        {
            var healthy = o with { CephRecovery = TimeSpan.Zero, CephFlags = [] };
            return variant is null ? healthy : variant(healthy);
        }, seed: 1);
        _Factory.FakePveState.SeedMds("pve-node-01", "pve-node-02");
        _Client = _Factory.CreateClient();
        Assert.That((await _Client.PutAsJsonAsync($"/api/settings/{MaintenanceSettings.PollSeconds.Key}", new SettingUpdateRequest { Value = "1" })).StatusCode,
            Is.EqualTo(HttpStatusCode.OK));
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        Assert.That((await _Client.PostAsync("/api/node-ssh/key", null)).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        await JoinAsync(dc);
        return dc;
    }

    private async Task JoinAsync(DatacenterDto dc)
    {
        foreach (var node in new[] { "pve-node-01", "pve-node-02", "pve-node-03" })
            Assert.That((await PostAsync<NodeSshTestDto>($"/api/node-ssh/test/{dc.Id}/{node}", new { })).Success, Is.True, node);
    }

    private static string Steps(JobDto job) => string.Join(" ; ", job.Steps.Select(s => $"{s.Label} : {s.State} {s.Message}"));

    private Task<JobDto> WaitAsync(string id) => _Client.WaitJobAsync(id, 90, j => j.IsFinished || j.Phases.Any(p => p.AwaitingDecision));

    private Task<T> GetAsync<T>(string url) => _Client.GetDataAsync<T>(url);

    private Task<T> PostAsync<T>(string url, object body) => _Client.PostDataAsync<T>(url, body);
}
