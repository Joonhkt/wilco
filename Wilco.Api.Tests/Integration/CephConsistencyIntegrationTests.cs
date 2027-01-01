using System.Net;
using System.Net.Http.Json;
using Entities.Models;
using Entities.Settings;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Ceph consistency check before any action (No. 32·71) against the fake Proxmox:
///     "pveceph mon create" refused on pve-demo3 ("monitor address '192.0.2.13' already in use") because the monitor was no longer in the
///     monmap but ceph.conf kept [mon.pve-demo3] and its address in mon_host. Ceph actions refuse a gap that blocks them (unless
///     there is an explicit, traced decision), the repair is an armed job (ceph.conf backed up before being rewritten), "Configure Ceph" recognizes
///     a stopped monitor (removed from the monmap then recreated, quorum checked) and a manager whose folder exists (done if it runs, restarted otherwise).
/// </summary>
[TestFixture]
public sealed class CephConsistencyIntegrationTests
{
    private readonly SharedApiHosts _Hosts = new();
    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;

    [TearDown]
    public void TearDown() => _Client.Dispose();

    [OneTimeTearDown]
    public async Task OneTimeTearDown() => await _Hosts.DisposeAsync();

    [Test]
    public async Task Consistency_WhenTheClusterIsAsItShouldBe_ShouldFindNothing()
    {
        var dc = await SetUpAsync();

        var read = await GetAsync<CephConsistencyDto>($"/api/datacenters/{dc.Id}/ceph/consistency");

        Assert.Multiple(() =>
        {
            Assert.That(read.Checked, Is.True);
            Assert.That(read.Issues, Is.Empty);
            Assert.That(read.Note, Is.Null);
            Assert.That(read.CanRepair, Is.True);
            Assert.That(_Factory.FakePveState.CephConfWrites, Is.Empty, "lecture seule");
        });
    }

    [Test]
    public async Task Labo_WhenTheMonitorLeftItsSectionAndAddressInCephConf_ShouldSayItRefuseTheGesturesAndRepairItWithABackup()
    {
        var dc = await SetUpAsync();
        _Factory.FakePveState.LeaveStaleMonitor("pve-node-03");

        var read = await GetAsync<CephConsistencyDto>($"/api/datacenters/{dc.Id}/ceph/consistency");
        var refused = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/ceph/setup", new CephSetupRequest { Monitors = ["pve-node-03"] }, ApiFactory.Json);
        var refusedBody = await refused.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json);
        var osd = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/ceph/osds/4/restart", new { }, ApiFactory.Json);
        var unblock = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/ceph/services/osd.4/unblock", new { }, ApiFactory.Json);

        var issue = read.Issues.Single();
        Assert.Multiple(() =>
        {
            Assert.That(issue.Id, Is.EqualTo("conf"));
            Assert.That(issue.Detail, Does.Contain("[mon.pve-node-03]").And.Contain(Ip("pve-node-03")));
            Assert.That(issue.Repair, Is.EqualTo(CephRepairKind.ConfWrite));
            Assert.That(refused.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(refusedBody?.Error?.Message, Does.Contain("pas cohérente").And.Contain("ceph.conf"));
            Assert.That(osd.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "redémarrer un OSD attend aussi une configuration cohérente");
            Assert.That(unblock.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
        });

        var repair = await WaitAsync((await PostAsync<JobDto>($"/api/datacenters/{dc.Id}/ceph/consistency/repair", new CephRepairRequest { IssueId = "conf" })).Id);
        var after = await GetAsync<CephConsistencyDto>($"/api/datacenters/{dc.Id}/ceph/consistency");
        var audit = await GetAsync<AuditPage>($"/api/audit?action={AuditActions.CephSetup}&datacenterId={dc.Id}&pageSize=100");

        Assert.Multiple(() =>
        {
            Assert.That(repair.State, Is.EqualTo(JobState.Ok), Steps(repair));
            Assert.That(repair.Title, Does.StartWith("Retirer de ceph.conf"));
            Assert.That(_Factory.FakePveState.CephConfWrites, Has.Count.EqualTo(1));
            Assert.That(_Factory.FakePveState.CephConfWrites[0], Does.Not.Contain("[mon.pve-node-03]").And.Not.Contain(Ip("pve-node-03")).And.Contain("[mon.pve-node-01]"));
            Assert.That(after.Issues, Is.Empty);
            Assert.That(audit.Items.Where(e => e.Success).Select(e => e.Details), Has.Some.Matches<string?>(d => d is not null && d.Contains("ceph.conf réécrit", StringComparison.Ordinal) && d.Contains("[mon.pve-node-03]", StringComparison.Ordinal)), "armé et audité, la section retirée en liste (une par ligne)");
        });
    }

    [Test]
    public async Task Labo_AfterTheRepair_ConfigurerCephShouldCreateTheMonitorWhichFailedBefore()
    {
        var dc = await SetUpAsync();
        _Factory.FakePveState.LeaveStaleMonitor("pve-node-03");

        var started = await PostAsync<JobDto>($"/api/datacenters/{dc.Id}/ceph/setup", new CephSetupRequest { Monitors = ["pve-node-03"], IgnoreConsistency = true });
        // A failed monitor puts the job on hold for the person's decision: the error is read, then it is cancelled.
        var decided = await WaitAsync(started.Id, j => j.Steps.Any(s => s.State == JobState.Error));
        await _Client.PostAsJsonAsync($"/api/jobs/{started.Id}/cancel", new { }, ApiFactory.Json);
        await WaitAsync(started.Id);
        var step = decided.Steps.Single();
        var audit = await GetAsync<AuditPage>($"/api/audit?action={AuditActions.CephSetup}&datacenterId={dc.Id}&pageSize=100");
        Assert.Multiple(() =>
        {
            Assert.That(step.State, Is.EqualTo(JobState.Error), "malgré la décision, Proxmox refuse");
            Assert.That(step.Message, Does.Contain($"monitor address '{Ip("pve-node-03")}' already in use").And.Contain("Cause :").And.Contain("Solution :").And.Contain("ceph.conf"));
            Assert.That(audit.Items.Select(e => e.Details), Has.Some.Contain("ignorés sur décision explicite"), "la décision est tracée");
        });

        await WaitAsync((await PostAsync<JobDto>($"/api/datacenters/{dc.Id}/ceph/consistency/repair", new CephRepairRequest { IssueId = "conf" })).Id);
        var created = await WaitAsync((await PostAsync<JobDto>($"/api/datacenters/{dc.Id}/ceph/setup", new CephSetupRequest { Monitors = ["pve-node-03"] })).Id);
        var overview = await GetAsync<CephOverviewDto>($"/api/datacenters/{dc.Id}/ceph/overview?refresh=true");

        Assert.Multiple(() =>
        {
            Assert.That(created.State, Is.EqualTo(JobState.Ok), Steps(created));
            Assert.That(overview.Monitors.Select(m => m.Name), Is.EqualTo(new[] { "pve-node-01", "pve-node-02", "pve-node-03" }));
        });
    }

    [Test]
    public async Task Gestures_WhenTheOperatorDecidesToGoOn_ShouldRunAndTraceIt()
    {
        var dc = await SetUpAsync();
        _Factory.FakePveState.LeaveStaleMonitor("pve-node-03");

        var job = await WaitAsync((await PostAsync<JobDto>($"/api/datacenters/{dc.Id}/ceph/osds/4/restart?ignoreConsistency=true", new { })).Id);
        var audit = await GetAsync<AuditPage>($"/api/audit?action={AuditActions.CephSetup}&datacenterId={dc.Id}&pageSize=100");

        Assert.Multiple(() =>
        {
            Assert.That(job.State, Is.EqualTo(JobState.Ok), Steps(job));
            Assert.That(audit.Items.Select(e => e.Details), Has.Some.Contain("ceph.conf"));
        });
    }

    [Test]
    public async Task Monitor_WhenItIsInTheMonmapButItsServiceStopped_ShouldBeRemovedThenRecreatedWithTheQuorumChecked()
    {
        var dc = await SetUpAsync();
        _Factory.FakePveState.StopCephMonitor("pve-node-03");

        var read = await GetAsync<CephConsistencyDto>($"/api/datacenters/{dc.Id}/ceph/consistency");
        var issue = read.Issues.Single();
        var refused = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/ceph/setup", new CephSetupRequest { Managers = ["pve-node-02"] }, ApiFactory.Json);
        var done = await WaitAsync((await PostAsync<JobDto>($"/api/datacenters/{dc.Id}/ceph/consistency/repair", new CephRepairRequest { IssueId = issue.Id })).Id);
        var overview = await GetAsync<CephOverviewDto>($"/api/datacenters/{dc.Id}/ceph/overview?refresh=true");
        var after = await GetAsync<CephConsistencyDto>($"/api/datacenters/{dc.Id}/ceph/consistency");

        Assert.Multiple(() =>
        {
            Assert.That((issue.Id, issue.Kind, issue.Repair), Is.EqualTo(("mon-stopped:pve-node-03", CephIssueKind.MonStopped, CephRepairKind.RecreateMonitor)));
            Assert.That(issue.RepairText, Is.EqualTo("Retirer de la monmap puis recréer"));
            Assert.That(refused.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "Configurer Ceph attend");
            Assert.That(done.State, Is.EqualTo(JobState.Ok), Steps(done));
            Assert.That(done.Steps.Select(s => s.Label), Is.EqualTo(new[]
            {
                "Contrôler le quorum avant de retirer pve-node-03", "Retirer pve-node-03 de la monmap", "Mettre de côté le dossier mon.pve-node-03 de pve-node-03",
                "Sauvegarder ceph.conf, puis le réécrire sans ce qui est en trop", "Recréer le moniteur pve-node-03"
            }));
            Assert.That(overview.Monitors.Single(m => m.Name == "pve-node-03").InQuorum, Is.True, "recréé et revenu dans le quorum");
            Assert.That(after.Issues, Is.Empty);
        });
    }

    [Test]
    public async Task Monitor_WhenTheQuorumWouldNotHold_ShouldNotOfferToRemoveIt()
    {
        var dc = await SetUpAsync();
        _Factory.FakePveState.StopCephMonitor("pve-node-03");
        _Factory.FakePveState.SetCephMonitorOut("pve-node-02");

        var read = await GetAsync<CephConsistencyDto>($"/api/datacenters/{dc.Id}/ceph/consistency");
        var response = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/ceph/consistency/repair", new CephRepairRequest { IssueId = "mon-stopped:pve-node-03" }, ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(read.Issues.Single(i => i.Kind == CephIssueKind.MonStopped), Has.Property(nameof(CephConsistencyIssue.Repair)).EqualTo(CephRepairKind.None)
                .And.Property(nameof(CephConsistencyIssue.Detail)).Contain("Quorum trop juste"));
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
        });
    }

    [Test]
    public async Task Manager_WhenItsDirectoryExistsAndItRuns_ShouldMakeTheStepDoneNotFailed()
    {
        var dc = await SetUpAsync();
        _Factory.FakePveState.LeaveStaleManager("pve-node-01", running: true);

        var read = await GetAsync<CephConsistencyDto>($"/api/datacenters/{dc.Id}/ceph/consistency");
        var done = await WaitAsync((await PostAsync<JobDto>($"/api/datacenters/{dc.Id}/ceph/setup", new CephSetupRequest { Managers = ["pve-node-01"] })).Id);

        Assert.Multiple(() =>
        {
            Assert.That(read.Issues, Is.Empty, "il tourne : rien à dire");
            Assert.That(done.State, Is.EqualTo(JobState.Ok), Steps(done));
            Assert.That(done.Steps.Single().Message, Does.Contain("déjà lancé"));
        });
    }

    [Test]
    public async Task Manager_WhenItsDirectoryExistsAndItIsStopped_ShouldOfferToRestartItAndBlockConfigurerCephUntilThen()
    {
        var dc = await SetUpAsync();
        _Factory.FakePveState.LeaveStaleManager("pve-node-01", running: false);

        var read = await GetAsync<CephConsistencyDto>($"/api/datacenters/{dc.Id}/ceph/consistency");
        var refused = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/ceph/setup", new CephSetupRequest { Managers = ["pve-node-01"] }, ApiFactory.Json);
        var failed = await WaitAsync((await PostAsync<JobDto>($"/api/datacenters/{dc.Id}/ceph/setup", new CephSetupRequest { Managers = ["pve-node-01"], IgnoreConsistency = true })).Id);
        var repaired = await WaitAsync((await PostAsync<JobDto>($"/api/datacenters/{dc.Id}/ceph/consistency/repair", new CephRepairRequest { IssueId = "mgr-dir:pve-node-01" })).Id);
        var overview = await GetAsync<CephOverviewDto>($"/api/datacenters/{dc.Id}/ceph/overview?refresh=true");

        Assert.Multiple(() =>
        {
            Assert.That((read.Issues.Single().Kind, read.Issues.Single().Repair), Is.EqualTo((CephIssueKind.MgrDirOrphan, CephRepairKind.RestartService)));
            Assert.That(refused.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(failed.Steps.Single().Message, Does.Contain("manager directory").And.Contain("le relancer"), "l'erreur connue dit quoi faire");
            Assert.That(repaired.State, Is.EqualTo(JobState.Ok), Steps(repaired));
            Assert.That(_Factory.FakePveState.CephRescues, Is.EqualTo(new[] { "pve-node-01/ceph-unblock mgr.pve-node-01" }));
            Assert.That(new[] { overview.Managers.Active }.Concat(overview.Managers.Standbys), Does.Contain("pve-node-01"));
        });
    }

    [Test]
    public async Task Directory_WhenAMonitorDirectoryRemainsOnANode_ShouldBeSetAsideNeverDeleted()
    {
        var dc = await SetUpAsync();
        _Factory.FakePveState.LeaveStaleMonitor("pve-node-03", directory: true);

        var read = await GetAsync<CephConsistencyDto>($"/api/datacenters/{dc.Id}/ceph/consistency");
        var dir = await WaitAsync((await PostAsync<JobDto>($"/api/datacenters/{dc.Id}/ceph/consistency/repair", new CephRepairRequest { IssueId = "mon-dir:pve-node-03" })).Id);
        var conf = await WaitAsync((await PostAsync<JobDto>($"/api/datacenters/{dc.Id}/ceph/consistency/repair", new CephRepairRequest { IssueId = "conf" })).Id);
        var created = await WaitAsync((await PostAsync<JobDto>($"/api/datacenters/{dc.Id}/ceph/setup", new CephSetupRequest { Monitors = ["pve-node-03"] })).Id);

        Assert.Multiple(() =>
        {
            Assert.That(read.Issues.Select(i => i.Id), Is.EqualTo(new[] { "conf", "mon-dir:pve-node-03" }));
            Assert.That(dir.State, Is.EqualTo(JobState.Ok), Steps(dir));
            Assert.That(_Factory.FakePveState.CephDirsSetAside, Is.EqualTo(new[] { "pve-node-03/mon.pve-node-03" }));
            Assert.That(conf.State, Is.EqualTo(JobState.Ok), Steps(conf));
            Assert.That(created.State, Is.EqualTo(JobState.Ok), Steps(created));
        });
    }

    [TestCase("mon-dir:pve-node-03")]
    [TestCase("conf")]
    public async Task Repair_WhenCephNoLongerAnswersAtTheStep_ShouldFailAndTouchNothing(string issue)
    {
        var dc = await SetUpAsync();
        var state = _Factory.FakePveState;
        state.LeaveStaleMonitor("pve-node-03", directory: true);
        // Read for the launch, then no longer: an empty list of monitors proves nothing.
        (state.UnreadableThen, state.UnreadableAfter) = ("/ceph/", "/ceph/cfg/raw");
        JobDto job;
        try
        {
            job = await WaitAsync((await PostAsync<JobDto>($"/api/datacenters/{dc.Id}/ceph/consistency/repair", new CephRepairRequest { IssueId = issue })).Id);
        }
        finally
        {
            (state.UnreadableAfter, state.UnreadablePath) = (null, null);
        }

        Assert.Multiple(() =>
        {
            Assert.That(job.State, Is.EqualTo(JobState.Error), Steps(job));
            Assert.That(state.CephDirsSetAside, Is.Empty);
            Assert.That(state.CephConfWrites, Is.Empty);
        });
    }

    [Test]
    public async Task Repair_WhenTheKeyIsNotReadyOnTheNodes_ShouldStillSayTheConfGapButNotRepairIt()
    {
        var dc = await SetUpAsync(scriptVersion: 28);
        _Factory.FakePveState.LeaveStaleMonitor("pve-node-03");

        var read = await GetAsync<CephConsistencyDto>($"/api/datacenters/{dc.Id}/ceph/consistency");
        var response = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/ceph/consistency/repair", new CephRepairRequest { IssueId = "conf" }, ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(read.Issues.Select(i => i.Id), Is.EqualTo(new[] { "conf" }), "ceph.conf et la monmap se lisent par l'API de Proxmox, sans la clé");
            Assert.That(read.CanRepair, Is.False);
            Assert.That(read.Note, Does.Contain("non lus"));
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(_Factory.FakePveState.CephConfWrites, Is.Empty);
        });
    }

    [Test]
    public async Task Repair_WhenTheGapIsGone_ShouldSayItAndChangeNothing()
    {
        var dc = await SetUpAsync();

        var response = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/ceph/consistency/repair", new CephRepairRequest { IssueId = "conf" }, ApiFactory.Json);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(body?.Error?.Message, Does.Contain("n'existe plus"));
            Assert.That(_Factory.FakePveState.CephConfWrites, Is.Empty);
        });
    }

    // ------------------------------------------------------------------ outils

    private string Ip(string node) => _Factory.FakePveState.NodeAddress(node);

    private async Task<DatacenterDto> SetUpAsync(int scriptVersion = 0)
    {
        _Factory = await _Hosts.GetAsync(settings: new Dictionary<string, string> { ["Wilco:SimulatedNodeShell"] = "true" });
        await _Factory.InitializeFakePveAsync(o =>
        {
            var healthy = o with { CephRecovery = TimeSpan.Zero, CephFlags = [] };
            return scriptVersion > 0 ? healthy with { SshScriptVersion = scriptVersion } : healthy;
        }, seed: 1);
        _Factory.FakePveState.CephRescueRebuild = TimeSpan.FromSeconds(2);
        _Client = _Factory.CreateClient();
        Assert.That((await _Client.PutAsJsonAsync($"/api/settings/{MaintenanceSettings.PollSeconds.Key}", new SettingUpdateRequest { Value = "1" })).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        Assert.That((await _Client.PostAsync("/api/node-ssh/key", null)).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        foreach (var node in new[] { "pve-node-01", "pve-node-02", "pve-node-03" })
            Assert.That((await PostAsync<NodeSshTestDto>($"/api/node-ssh/test/{dc.Id}/{node}", new { })).Success, Is.True, node);
        return dc;
    }

    private static string Steps(JobDto job) => string.Join(" ; ", job.Steps.Select(s => $"{s.Label} : {s.State} {s.Message}"));

    private Task<JobDto> WaitAsync(string id) => WaitAsync(id, _ => false);

    /// <summary>The finished job, or the first reading where <paramref name="until" /> is true.</summary>
    private async Task<JobDto> WaitAsync(string id, Func<JobDto, bool> until)
    {
        var deadline = DateTime.UtcNow.AddSeconds(90);
        JobDto? last = null;
        while (DateTime.UtcNow < deadline)
        {
            last = await GetAsync<JobDto>($"/api/jobs/{id}");
            if (last.IsFinished || until(last))
                return last;
            await Task.Delay(200);
        }

        Assert.Fail($"Le job {id} n'est pas fini à temps : {last?.State}, {(last is null ? "" : Steps(last))}");
        return last!;
    }

    private Task<T> GetAsync<T>(string url) => _Client.GetDataAsync<T>(url);

    private Task<T> PostAsync<T>(string url, object body) => _Client.PostDataAsync<T>(url, body);
}
