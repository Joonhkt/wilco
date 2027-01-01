using System.Net;
using System.Net.Http.Json;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Auth;
using Wilco.Api.Services;
using Wilco.FakePve;
using static Entities.Localization.Text;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Configuring Ceph and actions on an OSD, end to end against the fake Proxmox: cluster without Ceph (seed 2) set up in one job
///     (installation by the terminal, init, monitors, managers including the one created with the first monitor, OSDs, pool), installation falling
///     on /bin/login (manual action only observed), refused requests (disk, Ceph not healthy, unarmed production, Support
///     role, two actions at once), OSD restarted under noout (and noout removed even if it does not come back) then recreated on its disk.
/// </summary>
[TestFixture]
public sealed class CephSetupIntegrationTests
{
    private readonly SharedApiHosts _Hosts = new();

    /// <summary>Ceph of the healthy scenario (rebuild finished, no flag): what is needed to recreate an OSD.</summary>
    private static readonly Func<FakePveOptions, FakePveOptions> _Healthy = o => o with { CephRecovery = TimeSpan.Zero, CephFlags = [] };

    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;

    [TearDown]
    public void TearDown() => _Client.Dispose();

    [OneTimeTearDown]
    public async Task OneTimeTearDown() => await _Hosts.DisposeAsync();

    [Test]
    public async Task Plan_WhenTheClusterHasNoCeph_ShouldProposeToInstallEverywhereThreeMonitorsEveryFreeDiskAndAPool()
    {
        var dc = await SetUpAsync(seed: 2);

        var plan = await GetAsync<CephSetupPlanDto>($"/api/datacenters/{dc.Id}/ceph/setup");

        Assert.Multiple(() =>
        {
            Assert.That(plan.Initialized, Is.False);
            Assert.That(plan.Nodes, Has.Count.EqualTo(3));
            Assert.That(plan.Nodes.All(n => n is { State: CephNodeState.NotInstalled, ProposeInstall: true, ProposeMonitor: true, ProposeManager: true }), Is.True);
            Assert.That(plan.Nodes.SelectMany(n => n.FreeDisks).Select(d => d.DevPath).Distinct(), Is.EquivalentTo(new[] { "/dev/sdc", "/dev/sdd" }),
                "les disques du système (ZFS, LVM) ne sont jamais proposés");
            Assert.That(plan.Nodes.SelectMany(n => n.FreeDisks).All(d => d.Serial is { Length: > 0 }), Is.True, "n° de série montré");
            Assert.That(plan.Repository, Is.EqualTo(CephSettings.RepositoryNoSubscription));
            Assert.That((plan.HasDataPool, plan.PoolName, plan.RunningJobId), Is.EqualTo((false, "ceph-vm", (string?)null)));
        });
    }

    [Test]
    public async Task Start_WhenEverythingProposedIsKept_ShouldInstallInitCreateMonitorsManagersOsdsAndThePool()
    {
        var dc = await SetUpAsync(seed: 2, ssh: true);
        var plan = await GetAsync<CephSetupPlanDto>($"/api/datacenters/{dc.Id}/ceph/setup");

        var job = await StartAsync(dc.Id, Proposed(plan, "172.21.10.0/24"));
        var done = await WaitAsync(job.Id);

        var overview = await GetAsync<CephOverviewDto>($"/api/datacenters/{dc.Id}/ceph/overview?refresh=true");
        var after = await GetAsync<CephSetupPlanDto>($"/api/datacenters/{dc.Id}/ceph/setup");
        var audit = await GetAsync<AuditPage>($"/api/audit?action={AuditActions.CephSetup}&datacenterId={dc.Id}&pageSize=100");
        var osdCommands = await GetAsync<AuditPage>($"/api/audit?action={AuditActions.CephOsd}&datacenterId={dc.Id}&pageSize=100");
        var firstManager = done.Steps.First(s => s.Label.StartsWith("Manager sur", StringComparison.Ordinal));
        Assert.Multiple(() =>
        {
            Assert.That(done.State, Is.EqualTo(JobState.Ok), string.Join(" ; ", done.Steps.Where(s => s.State != JobState.Ok).Select(s => $"{s.Label} : {s.Message}")));
            Assert.That(done.Steps, Has.Count.EqualTo(3 + 1 + 3 + 3 + 6 + 1), "3 installations, init, 3 MON, 3 MGR, 6 OSD, le pool");
            Assert.That(firstManager.Message, Does.Contain("déjà en place"), "manager créé avec le premier moniteur : sauté, jamais recréé");
            Assert.That(overview.Available, Is.True, overview.Error);
            Assert.That((overview.Osds.Total, overview.Osds.Up, overview.Osds.In), Is.EqualTo((6, 6, 6)));
            Assert.That(overview.Monitors, Has.Count.EqualTo(3));
            Assert.That(overview.Managers.Active, Is.Not.Null);
            Assert.That(overview.Pools.Where(p => !p.System).Select(p => p.Name), Is.EqualTo(new[] { "ceph-vm" }));
            Assert.That(overview.Health, Is.EqualTo("HEALTH_OK"));
            Assert.That(after.Nodes.All(n => n is { State: CephNodeState.Ready, Monitor: true, Manager: true, Osds: 2, FreeDisks.Count: 0 }), Is.True);
            Assert.That(after.Nodes.Any(n => n.ProposeInstall || n.ProposeMonitor || n.ProposeManager), Is.False, "plus rien à proposer");
            Assert.That(after.HasDataPool, Is.True);
            Assert.That(audit.Items.Count(e => e.Upid?.Contains(":vncshell:", StringComparison.Ordinal) == true), Is.EqualTo(3), "terminal audité par nœud");
            Assert.That(audit.Items.All(e => e.Success), Is.True);
            Assert.That(osdCommands.Items.Count(e => e.Success && e.Details?.Contains("osd-create sd", StringComparison.Ordinal) == true), Is.EqualTo(6),
                "OSD créés par la clé SSH (l'API les refuse au jeton), chaque commande auditée");
            Assert.That(done.Steps.Where(s => s.Label.StartsWith("OSD sur", StringComparison.Ordinal)).Select(s => s.Message),
                Has.All.StartWith("Fait par la clé SSH : pveceph osd create /dev/sd"));
        });
    }

    [Test]
    public async Task Start_WhenProxmoxOpensALoginInsteadOfTheInstallation_ShouldWaitForAManualInstallationAndSeeItDone()
    {
        var dc = await SetUpAsync(seed: 2, o => o with { CephInstallLogin = true });
        var plan = await GetAsync<CephSetupPlanDto>($"/api/datacenters/{dc.Id}/ceph/setup");
        var node = plan.Nodes[0].Name;

        var job = await StartAsync(dc.Id, new CephSetupRequest { Install = [node] });
        var waiting = await WaitAsync(job.Id, j => j.Steps.Any(s => s is { State: JobState.Waiting, Manual: not null }));
        var again = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/ceph/setup", new CephSetupRequest { Install = [plan.Nodes[1].Name] }, ApiFactory.Json);
        var busy = await GetAsync<CephSetupPlanDto>($"/api/datacenters/{dc.Id}/ceph/setup");
        _Factory.FakePveState.CompleteCephInstall(node);
        var done = await WaitAsync(job.Id);

        var manual = waiting.Steps.Single(s => s.Manual is not null).Manual!;
        Assert.Multiple(() =>
        {
            Assert.That(manual.Instruction, Does.Contain(node).And.Contain("connexion"));
            Assert.That(manual.Command, Is.EqualTo("pveceph install --repository no-subscription"));
            Assert.That(again.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "un seul Configurer Ceph à la fois par datacenter");
            Assert.That(busy.RunningJobId, Is.EqualTo(job.Id), "la page le dit");
            Assert.That(done.State, Is.EqualTo(JobState.Ok), "installation constatée par l'application");
        });
    }

    [Test]
    public async Task RestartOsd_ShouldSetNooutRestartTheOsdAndUnsetNoout()
    {
        var dc = await SetUpAsync(seed: 1, _Healthy);

        var job = await PostAsync<JobDto>($"/api/datacenters/{dc.Id}/ceph/osds/5/restart", new { });
        var done = await WaitAsync(job.Id);

        var overview = await GetAsync<CephOverviewDto>($"/api/datacenters/{dc.Id}/ceph/overview?refresh=true");
        var osd = overview.Hosts.SelectMany(h => h.Osds).Single(o => o.Id == 5);
        var audit = await GetAsync<AuditPage>($"/api/audit?action={AuditActions.CephOsd}&datacenterId={dc.Id}");
        Assert.Multiple(() =>
        {
            Assert.That(done.State, Is.EqualTo(JobState.Ok), Steps(done));
            Assert.That(done.Title, Is.EqualTo("Redémarrer osd.5 (pve-node-02)"), "le nœud de l'OSD dans le titre");
            Assert.That(done.Steps.Select(s => s.Label), Is.EqualTo(new[] { "Pause du rééquilibrage", "Lever le blocage de systemd sur osd.5 s'il y en a un", "Redémarrer osd.5", "Reprise du rééquilibrage" }));
            Assert.That((osd.Up, osd.In), Is.EqualTo((true, true)));
            Assert.That(overview.Flags.Select(f => f.Name), Has.No.Member("noout"));
            Assert.That(audit.Items.Count(e => e.Success), Is.EqualTo(3));
        });
    }

    [Test]
    public async Task RestartOsd_WhenNooutIsAlreadySet_ShouldLeaveItAsItIs()
    {
        var dc = await SetUpAsync(seed: 1);

        var done = await WaitAsync((await PostAsync<JobDto>($"/api/datacenters/{dc.Id}/ceph/osds/5/restart", new { })).Id);

        var overview = await GetAsync<CephOverviewDto>($"/api/datacenters/{dc.Id}/ceph/overview?refresh=true");
        Assert.Multiple(() =>
        {
            Assert.That(done.State, Is.EqualTo(JobState.Ok), Steps(done));
            Assert.That(done.Steps[0].Message, Does.Contain("déjà en pause"));
            Assert.That(overview.Flags.Select(f => f.Name), Has.Member("noout"), "posé par quelqu'un d'autre : jamais retiré");
        });
    }

    [Test]
    public async Task RestartOsd_WhenTheOsdDoesNotComeBack_ShouldFailTheRestartUnsetNooutAndRefuseASecondActionMeanwhile()
    {
        var dc = await SetUpAsync(seed: 1, o => _Healthy(o) with { CephOsdRestartStuck = true });
        await PutSettingAsync(CephSettings.OsdBackSeconds.Key, "5");

        var job = await PostAsync<JobDto>($"/api/datacenters/{dc.Id}/ceph/osds/5/restart", new { });
        var second = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/ceph/osds/6/restart", new { }, ApiFactory.Json);
        var secondBody = await second.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json);
        var setup = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/ceph/setup", new CephSetupRequest { CreatePool = true }, ApiFactory.Json);
        var maintenance = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/maintenance/pve-node-03", new MaintenanceRequest(), ApiFactory.Json);
        var maintenanceBody = await maintenance.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json);
        var info = await GetAsync<CephOsdActionInfoDto>($"/api/datacenters/{dc.Id}/ceph/osds/6");
        var quota = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/ceph/pools/rbd/quota", new CephQuotaRequest { Bytes = 1L << 30 }, ApiFactory.Json);
        var quotaBody = await quota.Content.ReadFromJsonAsync<ApiResponse<OperationResult>>(ApiFactory.Json);
        var clean = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/ceph/alerts/clean", new CephAlertsCleanRequest { Ids = ["x"] }, ApiFactory.Json);
        var cleanBody = await clean.Content.ReadFromJsonAsync<ApiResponse<CephAlertsCleanDto>>(ApiFactory.Json);
        var done = await WaitAsync(job.Id);

        var overview = await GetAsync<CephOverviewDto>($"/api/datacenters/{dc.Id}/ceph/overview?refresh=true");
        Assert.Multiple(() =>
        {
            Assert.That(second.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "une seule action sur un OSD à la fois par datacenter");
            Assert.That(secondBody?.Error?.Message, Does.Contain("Redémarrer osd.5"), "refus court qui nomme l'opération en cours");
            Assert.That(secondBody?.Error?.TechnicalDetails, Is.EqualTo($"/jobs/{job.Id}"), "lien vers le job en cours");
            Assert.That(setup.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "Configurer Ceph attend aussi");
            Assert.That(maintenance.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "maintenance d'un nœud (noout, redémarrage) : attend aussi");
            Assert.That(maintenanceBody?.Error?.Message, Does.Contain("Opération Ceph"));
            Assert.That(info.RunningJobId, Is.EqualTo(job.Id), "la fenêtre le dit");
            Assert.That(quota.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "quota d'un pool : attend aussi");
            Assert.That(quotaBody?.Error?.TechnicalDetails, Is.EqualTo($"/jobs/{job.Id}"), "quota : même lien vers le job en cours");
            Assert.That(clean.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "nettoyage des alertes : attend aussi");
            Assert.That(cleanBody?.Error?.TechnicalDetails, Is.EqualTo($"/jobs/{job.Id}"), "alertes : même lien vers le job en cours");
            Assert.That(done.Steps.Select(s => (s.Label, s.State)), Is.EqualTo(new[]
            {
                ("Pause du rééquilibrage", JobState.Ok), ("Lever le blocage de systemd sur osd.5 s'il y en a un", JobState.Ok), ("Redémarrer osd.5", JobState.Error),
                ("Reprise du rééquilibrage", JobState.Ok)
            }), Steps(done));
            Assert.That(done.Steps[2].Message, Is.EqualTo("osd.5 n'est pas reparti."));
            Assert.That(overview.Flags.Select(f => f.Name), Has.No.Member("noout"), "noout retiré malgré l'échec");
        });
    }

    [Test]
    public async Task StopOsdThenStartOsd_WhenCephIsHealthy_ShouldStopItThenBringItBackWithAuditAndOsdCode()
    {
        var dc = await SetUpAsync(seed: 1, _Healthy);

        var stopInfo = await GetAsync<CephOsdActionInfoDto>($"/api/datacenters/{dc.Id}/ceph/osds/5");
        var stopped = await WaitAsync((await PostAsync<JobDto>($"/api/datacenters/{dc.Id}/ceph/osds/5/stop", new { })).Id);
        var afterStop = (await GetAsync<CephOverviewDto>($"/api/datacenters/{dc.Id}/ceph/overview?refresh=true")).Hosts.SelectMany(h => h.Osds).Single(o => o.Id == 5);
        var startInfo = await GetAsync<CephOsdActionInfoDto>($"/api/datacenters/{dc.Id}/ceph/osds/5");
        var started = await WaitAsync((await PostAsync<JobDto>($"/api/datacenters/{dc.Id}/ceph/osds/5/start", new { })).Id);
        var overview = await GetAsync<CephOverviewDto>($"/api/datacenters/{dc.Id}/ceph/overview?refresh=true");
        var osd = overview.Hosts.SelectMany(h => h.Osds).Single(o => o.Id == 5);
        var audit = await GetAsync<AuditPage>($"/api/audit?action={AuditActions.CephOsd}&datacenterId={dc.Id}");

        Assert.Multiple(() =>
        {
            Assert.That((stopInfo.StopReasons, stopInfo.StartReasons.Single()), Is.EqualTo((Array.Empty<string>(), "Déjà en marche")));
            Assert.That(stopped.State, Is.EqualTo(JobState.Ok), Steps(stopped));
            Assert.That(stopped.Title, Is.EqualTo("Arrêter osd.5 (pve-node-02)"));
            Assert.That(stopped.Steps.Select(s => s.Label), Is.EqualTo(new[] { "Arrêter osd.5" }), "l'arrêt seul, sans noout");
            Assert.That(stopped.OperationNumber, Does.StartWith("3261"), "Ceph · OSD (docs/numeros.md), comme Redémarrer");
            Assert.That(afterStop.Up, Is.False);
            Assert.That((startInfo.StopReasons.Single(), startInfo.StartReasons), Is.EqualTo(("Déjà arrêté", Array.Empty<string>())));
            Assert.That(started.State, Is.EqualTo(JobState.Ok), Steps(started));
            Assert.That(started.Title, Is.EqualTo("Démarrer osd.5 (pve-node-02)"));
            Assert.That(started.Steps.Select(s => s.Label), Is.EqualTo(new[] { "Lever le blocage de systemd sur osd.5 s'il y en a un", "Démarrer osd.5" }));
            Assert.That(started.OperationNumber, Does.StartWith("3261"));
            Assert.That((osd.Up, osd.In), Is.EqualTo((true, true)));
            Assert.That(overview.Flags.Select(f => f.Name), Has.No.Member("noout"), "aucun flag laissé");
            Assert.That(audit.Items.Count(e => e.Success), Is.EqualTo(2), "arrêt et démarrage audités");
        });
    }

    [Test]
    public async Task StopOsd_WhenCephSaysTheStopIsNotSafe_ShouldRefuseAndAuditTheRefusal()
    {
        var dc = await SetUpAsync(seed: 1, _Healthy);
        // osd.0 out of service: stopping osd.5 as well would make data inaccessible (cmd-safety stop).
        _Factory.FakePveState.SetCephIncident(FakeCephIncident.OneOsdDown);

        var info = await GetAsync<CephOsdActionInfoDto>($"/api/datacenters/{dc.Id}/ceph/osds/5");
        var refused = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/ceph/osds/5/stop", new { }, ApiFactory.Json);
        var body = await refused.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json);
        var running = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/ceph/osds/5/start", new { }, ApiFactory.Json);
        var down = await GetAsync<CephOsdActionInfoDto>($"/api/datacenters/{dc.Id}/ceph/osds/0");
        var audit = await GetAsync<AuditPage>($"/api/audit?action={AuditActions.CephOsd}&datacenterId={dc.Id}");

        Assert.Multiple(() =>
        {
            Assert.That(info.StopReasons.Single(), Does.Contain("pas sûr"));
            Assert.That(refused.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(body?.Error?.Message, Does.StartWith("Arrêt refusé"));
            Assert.That(running.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "déjà en marche : rien à démarrer");
            Assert.That((down.StopReasons.Single(), down.StartReasons), Is.EqualTo(("Déjà arrêté", Array.Empty<string>())), "l'OSD hors service : Démarrer");
            Assert.That(audit.Items.Where(e => e.Success), Is.Empty, "aucune écriture");
            Assert.That(audit.Items.Select(e => e.Details), Has.Some.StartsWith("Arrêter osd.5").And.Some.StartsWith("Démarrer osd.5"), "refus audités");
        });
    }

    [Test]
    public async Task RestartOsd_WhenCephSaysTheStopIsNotSafe_ShouldRefuseUnlessTheOsdIsTheOneDown()
    {
        var dc = await SetUpAsync(seed: 1, _Healthy);
        // osd.0 out of service: stopping osd.5 as well would make data inaccessible (cmd-safety stop).
        _Factory.FakePveState.SetCephIncident(FakeCephIncident.OneOsdDown);

        var info = await GetAsync<CephOsdActionInfoDto>($"/api/datacenters/{dc.Id}/ceph/osds/5");
        var refused = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/ceph/osds/5/restart", new { }, ApiFactory.Json);
        var body = await refused.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json);
        var down = await GetAsync<CephOsdActionInfoDto>($"/api/datacenters/{dc.Id}/ceph/osds/0");
        var audit = await GetAsync<AuditPage>($"/api/audit?action={AuditActions.CephOsd}&datacenterId={dc.Id}");

        Assert.Multiple(() =>
        {
            Assert.That(info.RestartReasons.Single(), Does.Contain("pas sûr"));
            Assert.That(info.Level, Is.EqualTo(CephLevel.Degraded), "OSD hors service : Dégradé, jamais « À surveiller »");
            Assert.That(refused.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(body?.Error?.Message, Does.StartWith("Redémarrage refusé"));
            Assert.That(down.RestartReasons, Is.Empty, "l'OSD hors service lui-même : le redémarrer est le but");
            Assert.That(audit.Items.Where(e => e.Success), Is.Empty, "aucune écriture");
            Assert.That(audit.Items.Single().Details, Does.StartWith("Redémarrer osd.5").And.Contain("Redémarrage refusé"), "refus audité");
        });
    }

    [Test]
    public async Task RecreateOsd_WhenTheOsdHasASeparateDbOrSharesItsDisk_ShouldRefuseAndSayWhy()
    {
        var dc = await SetUpAsync(seed: 1, _Healthy);
        _Factory.FakePveState.SetCephOsdLayout(5, separateDb: true);
        _Factory.FakePveState.SetCephOsdLayout(6, sharesDiskWith: 7);

        var separate = await GetAsync<CephOsdActionInfoDto>($"/api/datacenters/{dc.Id}/ceph/osds/5");
        var shared = await GetAsync<CephOsdActionInfoDto>($"/api/datacenters/{dc.Id}/ceph/osds/6");
        var response = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/ceph/osds/5/recreate", new CephOsdRecreateRequest(),
            ApiFactory.Json);
        var audit = await GetAsync<AuditPage>($"/api/audit?action={AuditActions.CephOsd}&datacenterId={dc.Id}");

        Assert.Multiple(() =>
        {
            Assert.That(separate.RecreateReasons.Single(), Does.Contain("DB ou un WAL"));
            Assert.That(shared.RecreateReasons.Single(), Does.Contain("plusieurs OSD"));
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(audit.Items.Where(e => e.Success), Is.Empty, "aucune écriture");
            Assert.That(audit.Items.Single().Details, Does.Contain("DB ou un WAL"), "refus audité");
        });
    }

    [Test]
    public async Task RecreateOsd_WhenTheWaitIsInterrupted_ShouldPutTheOsdBackInAndDestroyNothing()
    {
        // Slow tasks: Ceph never finishes draining the OSD during the test.
        var dc = await SetUpAsync(seed: 1, o => _Healthy(o) with { TaskDuration = TimeSpan.FromMinutes(5) });

        var job = await PostAsync<JobDto>($"/api/datacenters/{dc.Id}/ceph/osds/5/recreate", new CephOsdRecreateRequest());
        await WaitAsync(job.Id, j => j.Steps[1] is { State: JobState.Running, Message: not null });
        var cancel = await _Client.PostAsJsonAsync($"/api/jobs/{job.Id}/cancel", new { }, ApiFactory.Json);
        var done = await WaitAsync(job.Id);

        var osd = (await GetAsync<CephOverviewDto>($"/api/datacenters/{dc.Id}/ceph/overview?refresh=true")).Hosts.SelectMany(h => h.Osds).Single(o => o.Id == 5);
        Assert.Multiple(() =>
        {
            Assert.That(cancel.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(done.Steps[1].State, Is.EqualTo(JobState.Cancelled), Steps(done));
            Assert.That(done.Steps.Single(s => s.Label.StartsWith("Supprimer", StringComparison.Ordinal)).State, Is.Not.EqualTo(JobState.Ok));
            Assert.That(done.Steps[5] is { State: JobState.Ok, Message: "osd.5 remis dans le cluster." }, Is.True, Steps(done));
            Assert.That(done.Steps[6].Message, Does.Contain("rien à démarrer"));
            Assert.That((osd.Up, osd.In), Is.EqualTo((true, true)), "remis « in », intact");
        });
    }

    [Test]
    public async Task ApplyPg_WhenACephJobRuns_ShouldRefuseWithAConflict()
    {
        var dc = await SetUpAsync(seed: 1, o => _Healthy(o) with { TaskDuration = TimeSpan.FromMinutes(5) });
        var job = await PostAsync<JobDto>($"/api/datacenters/{dc.Id}/ceph/osds/5/recreate", new CephOsdRecreateRequest());
        await WaitAsync(job.Id, j => j.Steps[1] is { State: JobState.Running });

        var response = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/ceph/pools/ceph-vm/pg", new CephPgRequest { PgNum = 64 }, ApiFactory.Json);
        await _Client.PostAsJsonAsync($"/api/jobs/{job.Id}/cancel", new { }, ApiFactory.Json);
        await WaitAsync(job.Id);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "les PG bougent déjà");
    }

    [Test]
    public async Task ApplyPg_WhenCephIsNotHealthy_ShouldRefuseAndAuditTheRefusal()
    {
        var dc = await SetUpAsync(seed: 1);
        var report = await GetAsync<CephReportDto>($"/api/datacenters/{dc.Id}/ceph?refresh=true");
        var pool = report.Pools.First(p => CephReportView.PgTarget(p) is not null);

        var response = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/ceph/pools/{pool.Name}/pg",
            new CephPgRequest { PgNum = CephReportView.PgTarget(pool)!.Value }, ApiFactory.Json);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<OperationResult>>(ApiFactory.Json);
        var audit = await GetAsync<AuditPage>($"/api/audit?action={AuditActions.CephPg}&datacenterId={dc.Id}");

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "PG en reconstruction : les données ne suivraient pas");
            Assert.That(body?.Error?.Message, Does.StartWith("PG non modifiés").And.Contain("pas sains"));
            Assert.That(audit.Items.Where(e => !e.Success).Select(e => e.Details), Has.Some.Contains("PG non modifiés"), "refus audité");
        });
    }

    [Test]
    public async Task RecreateOsd_WhenTheCreationFailsAfterTheDestruction_ShouldNotStartAndSayTheDiskIsErased()
    {
        var dc = await SetUpAsync(seed: 1, _Healthy, ssh: true);
        _Factory.FakePveState.CephCreateOsdFails = true;

        var job = await PostAsync<JobDto>($"/api/datacenters/{dc.Id}/ceph/osds/5/recreate", new CephOsdRecreateRequest());
        var done = await WaitAsync(job.Id);

        Assert.Multiple(() =>
        {
            Assert.That(done.Steps.Select(s => s.State), Is.EqualTo(new[]
            {
                JobState.Ok, JobState.Ok, JobState.Ok, JobState.Ok, JobState.Error, JobState.Ok, JobState.Error
            }), Steps(done));
            Assert.That(done.Steps[5].Message, Is.EqualTo("Rien à remettre."), "supprimé : rien à remettre « in »");
            Assert.That(done.Steps[6].Message, Does.Contain("effacé").And.Contain("à recréer"), "pas de démarrage");
            Assert.That(done.Steps[6].Upid, Is.Null, "aucune tâche srvstart");
        });
    }

    [Test]
    public async Task RecreateOsd_WhenCephIsNotHealthy_ShouldRefuseBeforeAnyGesture()
    {
        // Default scenario: endless rebuild, a few PGs not active+clean.
        var dc = await SetUpAsync(seed: 1);

        var info = await GetAsync<CephOsdActionInfoDto>($"/api/datacenters/{dc.Id}/ceph/osds/5");
        var response = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/ceph/osds/5/recreate", new CephOsdRecreateRequest(),
            ApiFactory.Json);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json);
        var audit = await GetAsync<AuditPage>($"/api/audit?action={AuditActions.CephOsd}&datacenterId={dc.Id}");

        Assert.Multiple(() =>
        {
            Assert.That(info.RecreateReasons, Has.Some.Contains("groupes de données pas sains"));
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(body?.Error?.Message, Does.StartWith("Recréation refusée").And.Contain("groupes de données"));
            Assert.That(audit.Items.Where(e => e.Success), Is.Empty, "aucune écriture");
            Assert.That(audit.Items.Single() is { Success: false, Details: not null } refusal && refusal.Details.StartsWith("Recréer osd.5", StringComparison.Ordinal),
                Is.True, "refus audité");
        });
    }

    [Test]
    public async Task RecreateOsd_ShouldMarkItOutWaitUntilEmptiedThenDestroyAndCreateItAgainOnTheSameDisk()
    {
        var dc = await SetUpAsync(seed: 1, _Healthy, ssh: true);

        var info = await GetAsync<CephOsdActionInfoDto>($"/api/datacenters/{dc.Id}/ceph/osds/5");
        var job = await PostAsync<JobDto>($"/api/datacenters/{dc.Id}/ceph/osds/5/recreate", new CephOsdRecreateRequest());
        var done = await WaitAsync(job.Id);

        var osds = (await GetAsync<CephOverviewDto>($"/api/datacenters/{dc.Id}/ceph/overview?refresh=true")).Hosts.SelectMany(h => h.Osds).ToList();
        Assert.Multiple(() =>
        {
            Assert.That(info is { RecreateReasons.Count: 0, RestartReasons.Count: 0, Node: "pve-node-02", Level: CephLevel.Watch }, Is.True,
                string.Join(" ; ", info.RecreateReasons.Concat(info.RestartReasons)));
            Assert.That(info.Disk is { DevPath: "/dev/nvme2n1", Serial.Length: > 0, Model.Length: > 0 }, Is.True, "disque que l'API utilisera");
            Assert.That(done.State, Is.EqualTo(JobState.Ok), Steps(done));
            Assert.That(done.Title, Is.EqualTo("Recréer osd.5 (pve-node-02)"));
            Assert.That(done.Steps.Select(s => s.Label), Is.EqualTo(new[]
            {
                "Sortie de osd.5 du cluster", "Attendre que osd.5 soit vidé", "Arrêter osd.5", "Supprimer osd.5 (disque effacé)", "Créer l'OSD sur /dev/nvme2n1",
                "Remise de osd.5 dans le cluster si besoin", "Démarrer osd.5"
            }));
            Assert.That(done.Steps[5].Message, Is.EqualTo("Rien à remettre."));
            Assert.That(osds, Has.Count.EqualTo(12));
            Assert.That(osds.Single(o => o.Id == 5) is { Up: true, In: true, Host: "pve-node-02", Device: "/dev/nvme2n1" }, Is.True);
        });
    }

    /// <summary>Hours can pass while an OSD is emptied and /dev names move: another disk under the name, nothing is erased and the OSD comes back.</summary>
    [Test]
    public async Task RecreateOsd_WhenAnotherDiskTookTheNameDuringTheDrain_ShouldEraseNothing()
    {
        var dc = await SetUpAsync(seed: 1, _Healthy, ssh: true);
        using var pve = _Factory.CreateFakePveClient();
        var disks = await pve.GetStringAsync("api2/json/nodes/pve-node-02/disks/list");
        var serial = (await GetAsync<CephOsdActionInfoDto>($"/api/datacenters/{dc.Id}/ceph/osds/5")).Disk!.Serial!;
        _Factory.FakePveState.OnWrite = (_, path) =>
        {
            if (path.EndsWith("/ceph/osd/5/out", StringComparison.Ordinal))
                _Factory.Network.Tamper("/nodes/pve-node-02/disks/list", disks.Replace(serial, "AUTRE-1", StringComparison.Ordinal));
            return WriteFault.None;
        };

        var job = await PostAsync<JobDto>($"/api/datacenters/{dc.Id}/ceph/osds/5/recreate", new CephOsdRecreateRequest());
        var done = await WaitAsync(job.Id);
        _Factory.FakePveState.OnWrite = null;
        _Factory.Network.Untamper("/nodes/pve-node-02/disks/list");
        var osds = (await GetAsync<CephOverviewDto>($"/api/datacenters/{dc.Id}/ceph/overview?refresh=true")).Hosts.SelectMany(h => h.Osds).ToList();
        var audit = await GetAsync<AuditPage>($"/api/audit?action={AuditActions.CephOsd}&datacenterId={dc.Id}&pageSize=100");

        Assert.Multiple(() =>
        {
            Assert.That(done.State, Is.Not.EqualTo(JobState.Ok), Steps(done));
            Assert.That(done.Steps.Single(s => s.Label.StartsWith("Supprimer", StringComparison.Ordinal)).State, Is.Not.EqualTo(JobState.Ok), Steps(done));
            Assert.That(audit.Items.Where(a => a.Success).Select(a => a.Details), Has.None.Contains("osd-destroy").And.None.Contains("osd-create"));
            Assert.That(osds.Single(o => o.Id == 5) is { Up: true, In: true }, Is.True, "remis dans le cluster, intact");
        });
    }

    /// <summary>Ceph is asked again just before the destruction: another OSD may have fallen since the drain.</summary>
    [Test]
    public async Task RemoveOsd_WhenCephNoLongerCallsTheDestructionSafe_ShouldNotDestroyIt()
    {
        var dc = await SetUpAsync(seed: 1, _Healthy, ssh: true);
        _Factory.FakePveState.OnWrite = (_, path) =>
        {
            if (path.EndsWith("/ceph/stop", StringComparison.Ordinal))
                _Factory.Network.Tamper("/ceph/cmd-safety", """{"data":{"safe":0,"status":"osd.5 : 3 PG n'ont plus d'autre copie"}}""");
            return WriteFault.None;
        };

        var job = await PostAsync<JobDto>($"/api/datacenters/{dc.Id}/ceph/osds/5/remove", new CephOsdRemoveRequest { Confirm = "osd.5" });
        var done = await WaitAsync(job.Id);
        _Factory.FakePveState.OnWrite = null;
        _Factory.Network.Untamper("/ceph/cmd-safety");
        var osds = (await GetAsync<CephOverviewDto>($"/api/datacenters/{dc.Id}/ceph/overview?refresh=true")).Hosts.SelectMany(h => h.Osds).ToList();

        Assert.Multiple(() =>
        {
            Assert.That(done.State, Is.Not.EqualTo(JobState.Ok), Steps(done));
            Assert.That(done.Steps.Single(s => s.Label.StartsWith("Supprimer", StringComparison.Ordinal)).Message, Does.Contain("3 PG"));
            Assert.That(osds.Any(o => o.Id == 5), Is.True);
        });
    }

    [Test]
    public async Task RemoveOsd_ShouldAskItsNameThenMarkItOutWaitUntilEmptiedAndDestroyIt()
    {
        var dc = await SetUpAsync(seed: 1, _Healthy, ssh: true);

        var info = await GetAsync<CephOsdActionInfoDto>($"/api/datacenters/{dc.Id}/ceph/osds/5");
        var wrongName = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/ceph/osds/5/remove", new CephOsdRemoveRequest { Confirm = "osd.4" }, ApiFactory.Json);
        var job = await PostAsync<JobDto>($"/api/datacenters/{dc.Id}/ceph/osds/5/remove", new CephOsdRemoveRequest { Confirm = "osd.5" });
        var done = await WaitAsync(job.Id);

        var osds = (await GetAsync<CephOverviewDto>($"/api/datacenters/{dc.Id}/ceph/overview?refresh=true")).Hosts.SelectMany(h => h.Osds).ToList();
        var audit = await GetAsync<AuditPage>($"/api/audit?action={AuditActions.CephOsd}&datacenterId={dc.Id}&pageSize=100");
        Assert.Multiple(() =>
        {
            Assert.That(info.RemoveReasons, Is.Empty, string.Join(" ; ", info.RemoveReasons));
            Assert.That(wrongName.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), "nom ressaisi faux");
            Assert.That(audit.Items.Any(a => !a.Success && a.Details?.Contains("Retirer osd.5", StringComparison.Ordinal) == true), Is.True, "refus audité");
            Assert.That(done.State, Is.EqualTo(JobState.Ok), Steps(done));
            Assert.That(done.Title, Is.EqualTo("Retirer osd.5 (pve-node-02)"));
            Assert.That(done.Steps.Select(s => s.Label), Is.EqualTo(new[]
            {
                "Sortie de osd.5 du cluster", "Attendre que osd.5 soit vidé", "Arrêter osd.5", "Supprimer osd.5 (disque effacé)",
                "Remise de osd.5 dans le cluster si besoin", "Démarrer osd.5"
            }));
            Assert.That(done.Steps[^1].Message, Is.EqualTo("osd.5 retiré, disque effacé."));
            Assert.That(osds.Select(o => o.Id), Does.Not.Contain(5), "OSD supprimé");
            Assert.That(osds, Has.Count.EqualTo(11));
        });
    }

    [Test]
    public async Task OsdActions_WhenTheProductionDatacenterIsNotArmed_ShouldRefuseAndLaunchNothing()
    {
        _Factory = await _Hosts.GetAsync();
        await _Factory.InitializeFakePveAsync(_Healthy, seed: 1);
        _Client = _Factory.CreateClient();
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Production);

        var restart = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/ceph/osds/5/restart", new { }, ApiFactory.Json);
        var recreate = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/ceph/osds/5/recreate", new CephOsdRecreateRequest(),
            ApiFactory.Json);
        var remove = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/ceph/osds/5/remove", new CephOsdRemoveRequest { Confirm = "osd.5" },
            ApiFactory.Json);
        var body = await restart.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json);
        var audit = await GetAsync<AuditPage>($"/api/audit?action={AuditActions.CephOsd}&datacenterId={dc.Id}");

        Assert.Multiple(() =>
        {
            Assert.That((restart.StatusCode, recreate.StatusCode, remove.StatusCode),
                Is.EqualTo((HttpStatusCode.Forbidden, HttpStatusCode.Forbidden, HttpStatusCode.Forbidden)));
            Assert.That(body?.Error?.Code, Is.EqualTo(ApiErrorCodes.DatacenterLocked));
            Assert.That(audit.Items, Is.Empty, "aucune écriture vers Proxmox");
        });
    }

    [Test]
    public async Task CephWrites_WhenTheUserIsSupport_ShouldBeForbidden()
    {
        _Factory = await _Hosts.GetAsync("Support");
        await _Factory.InitializeFakePveAsync(seed: 1);
        _Client = _Factory.CreateClient();

        await Assert.MultipleAsync(async () =>
        {
            Assert.That((await _Client.PostAsJsonAsync("/api/datacenters/dc/ceph/setup", new CephSetupRequest(), ApiFactory.Json)).StatusCode,
                Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That((await _Client.PostAsJsonAsync("/api/datacenters/dc/ceph/osds/5/restart", new { }, ApiFactory.Json)).StatusCode,
                Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That((await _Client.PostAsJsonAsync("/api/datacenters/dc/ceph/osds/5/recreate", new CephOsdRecreateRequest(), ApiFactory.Json))
                .StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        });
    }

    [Test]
    public async Task FakeProxmox_WhenATokenCreatesDestroysAnOsdOrWipesADisk_ShouldAnswer403LikeProxmox()
    {
        await SetUpAsync(seed: 1, _Healthy);
        using var fake = _Factory.CreateFakePveClient();

        var create = await fake.PostAsync("api2/json/nodes/pve-node-02/ceph/osd", new FormUrlEncodedContent([new("dev", "/dev/nvme2n1")]));
        var destroy = await fake.DeleteAsync("api2/json/nodes/pve-node-02/ceph/osd/5?cleanup=1");
        var wipe = await fake.PutAsync("api2/json/nodes/pve-node-02/disks/wipedisk", new FormUrlEncodedContent([new("disk", "/dev/nvme2n1")]));

        foreach (var response in new[] { create, destroy, wipe })
        {
            var body = await response.Content.ReadAsStringAsync();
            Assert.Multiple(() =>
            {
                Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), response.RequestMessage?.RequestUri?.ToString());
                Assert.That(body, Does.Contain("Permission check failed (user != root@pam)"));
            });
        }
    }

    [Test]
    public async Task Start_WhenTheSshKeyIsNotThere_ShouldMakeTheOsdAManualStepWithTheExactCommandSeenDoneAlone()
    {
        var dc = await SetUpAsync(seed: 2);
        var plan = await GetAsync<CephSetupPlanDto>($"/api/datacenters/{dc.Id}/ceph/setup");
        var node = plan.Nodes[0].Name;

        var job = await StartAsync(dc.Id, new CephSetupRequest
        {
            Install = [node], Monitors = [node], Disks = [new CephDiskRef { Node = node, DevPath = "/dev/sdc" }]
        });
        var waiting = await WaitAsync(job.Id, j => j.Steps.Any(s => s is { State: JobState.Waiting, Manual: not null }));
        _Factory.FakePveState.CreateOsdByHand(node, "/dev/sdc");
        var done = await WaitAsync(job.Id);

        var manual = waiting.Steps.Single(s => s.Manual is not null);
        var overview = await GetAsync<CephOverviewDto>($"/api/datacenters/{dc.Id}/ceph/overview?refresh=true");
        Assert.Multiple(() =>
        {
            Assert.That(plan.Nodes.Any(n => n.OsdBySsh), Is.False, "sans clé SSH : étape manuelle, dite avant le lancement");
            Assert.That(manual.Label, Is.EqualTo($"OSD sur {node} /dev/sdc"));
            Assert.That(manual.Manual!.Command, Is.EqualTo("pveceph osd create /dev/sdc"));
            Assert.That(manual.Manual.Instruction, Does.Contain("root@pam").And.Contain(node));
            Assert.That(manual.Manual.Detects, Is.True);
            Assert.That(done.State, Is.EqualTo(JobState.Ok), Steps(done));
            Assert.That(overview.Osds.Total, Is.EqualTo(1));
        });
    }

    [Test]
    public async Task Start_WhenADiskKeepsAnOrphanOsd_ShouldProposeItUncheckedThenWipeItBeforeCreatingTheOsd()
    {
        var dc = await SetUpAsync(seed: 2, o => o with { CephOrphanDisk = true }, ssh: true);
        var plan = await GetAsync<CephSetupPlanDto>($"/api/datacenters/{dc.Id}/ceph/setup");
        var last = plan.Nodes[^1];

        var job = await StartAsync(dc.Id, new CephSetupRequest
        {
            Install = [last.Name], Monitors = [last.Name], Disks = [new CephDiskRef { Node = last.Name, DevPath = "/dev/sdd" }]
        });
        var done = await WaitAsync(job.Id);

        var after = await GetAsync<CephSetupPlanDto>($"/api/datacenters/{dc.Id}/ceph/setup");
        var overview = await GetAsync<CephOverviewDto>($"/api/datacenters/{dc.Id}/ceph/overview?refresh=true");
        var audit = await GetAsync<AuditPage>($"/api/audit?action={AuditActions.CephSetup}&datacenterId={dc.Id}&pageSize=100");
        var orphan = last.OrphanDisks.Single();
        Assert.Multiple(() =>
        {
            Assert.That((orphan.DevPath, orphan.OsdId, orphan.Reasons.Count), Is.EqualTo(("/dev/sdd", 7, 0)));
            Assert.That(orphan.VolumeGroup, Does.StartWith("ceph-"));
            Assert.That(last.FreeDisks.Select(d => d.DevPath), Is.EqualTo(new[] { "/dev/sdc" }), "l'orphelin n'est pas un disque libre : jamais coché d'office");
            Assert.That(last.OsdBySsh, Is.True);
            Assert.That(done.State, Is.EqualTo(JobState.Ok), Steps(done));
            Assert.That(done.Steps[^1].Label, Is.EqualTo($"OSD sur {last.Name} /dev/sdd (effacé d'abord)"));
            Assert.That(audit.Items.Any(e => e.Success && e.Details?.Contains(orphan.VolumeGroup!, StringComparison.Ordinal) == true), Is.True, "effacement audité");
            Assert.That(overview.Hosts.SelectMany(h => h.Osds).Single().Device, Is.EqualTo("/dev/sdd"));
            Assert.That(after.Nodes[^1].OrphanDisks, Is.Empty);
        });
    }

    [Test]
    public async Task WipeOrphan_WhenTheDiskKeepsTheCephGroupOfAGoneOsd_ShouldRemoveItAndFreeTheDisk()
    {
        var dc = await SetUpAsync(seed: 2, o => o with { CephOrphanDisk = true });
        const string Node = "pve-node-03";

        var info = await GetAsync<CephOrphanInfoDto>($"/api/datacenters/{dc.Id}/ceph/orphans/{Node}/sdd");
        var wrong = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/ceph/orphans/{Node}/sdd/wipe", new CephOrphanWipeRequest { Confirm = "sdc" },
            ApiFactory.Json);
        var bad = await _Client.GetAsync($"/api/datacenters/{dc.Id}/ceph/orphans/{Node}/sdd1");
        var job = await PostAsync<JobDto>($"/api/datacenters/{dc.Id}/ceph/orphans/{Node}/sdd/wipe", new CephOrphanWipeRequest { Confirm = "sdd" });
        var done = await WaitAsync(job.Id);

        var plan = await GetAsync<CephSetupPlanDto>($"/api/datacenters/{dc.Id}/ceph/setup");
        var audit = await GetAsync<AuditPage>($"/api/audit?action={AuditActions.CephOsd}&datacenterId={dc.Id}");
        Assert.Multiple(() =>
        {
            Assert.That(info is { Reasons.Count: 0, DevPath: "/dev/sdd" }, Is.True, string.Join(" ; ", info.Reasons));
            Assert.That(info.OsdIds, Is.EqualTo(new[] { 7 }));
            Assert.That(info.VolumeGroup, Does.StartWith("ceph-"));
            Assert.That(wrong.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), "nom du disque à ressaisir");
            Assert.That(bad.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), "partition : refusée");
            Assert.That(done.State, Is.EqualTo(JobState.Ok), Steps(done));
            Assert.That(done.Steps.Single().Upid, Does.Contain(":lvmremove:"));
            Assert.That(plan.Nodes.Single(n => n.Name == Node).FreeDisks.Select(d => d.DevPath), Is.EqualTo(new[] { "/dev/sdc", "/dev/sdd" }), "disque libre");
            Assert.That(audit.Items.Single() is { Success: true } entry && entry.Details!.Contains(info.VolumeGroup!, StringComparison.Ordinal), Is.True);
        });
    }

    [Test]
    public async Task WipeOrphan_WhenTheProductionDatacenterIsNotArmed_ShouldRefuseAuditTheRefusalAndTouchNothing()
    {
        _Factory = await _Hosts.GetAsync();
        await _Factory.InitializeFakePveAsync(o => o with { CephOrphanDisk = true }, seed: 2);
        _Client = _Factory.CreateClient();
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Production);

        var response = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/ceph/orphans/pve-node-03/sdd/wipe", new CephOrphanWipeRequest { Confirm = "sdd" },
            ApiFactory.Json);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json);
        var writes = await GetAsync<AuditPage>($"/api/audit?action={AuditActions.CephOsd}&datacenterId={dc.Id}");
        var refusals = await GetAsync<AuditPage>($"/api/audit?action={AuditActions.RunTool}&datacenterId={dc.Id}");
        var info = await GetAsync<CephOrphanInfoDto>($"/api/datacenters/{dc.Id}/ceph/orphans/pve-node-03/sdd");

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(body?.Error?.Code, Is.EqualTo(ApiErrorCodes.DatacenterLocked));
            Assert.That(writes.Items, Is.Empty, "aucune écriture vers Proxmox");
            Assert.That(refusals.Items.Any(e => !e.Success), Is.True, "refus audité");
            Assert.That(info.OsdIds, Is.EqualTo(new[] { 7 }), "disque intact");
        });
    }

    [Test]
    public async Task WipeOrphan_WhenTheOsdIsStillInTheCluster_ShouldRefuseAndTouchNothing()
    {
        var dc = await SetUpAsync(seed: 1, _Healthy);

        var info = await GetAsync<CephOrphanInfoDto>($"/api/datacenters/{dc.Id}/ceph/orphans/pve-node-02/nvme2n1");
        var response = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/ceph/orphans/pve-node-02/nvme2n1/wipe",
            new CephOrphanWipeRequest { Confirm = "nvme2n1" }, ApiFactory.Json);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json);
        var audit = await GetAsync<AuditPage>($"/api/audit?action={AuditActions.CephOsd}&datacenterId={dc.Id}");

        Assert.Multiple(() =>
        {
            Assert.That(info.Reasons, Is.EqualTo(new[] { "osd.5 est encore dans le cluster" }));
            Assert.That(info.VolumeGroup, Does.StartWith("ceph-"), "groupe Ceph du seul disque : seul l'OSD vivant bloque");
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(body?.Error?.Message, Does.StartWith("Effacement refusé"));
            Assert.That(audit.Items, Is.Empty, "aucune écriture");
        });
    }

    [Test]
    public async Task RecreateOsd_WhenTheSshKeyIsNotThere_ShouldAskForBothCommandsAndWipeTheGroupLeftByADestroyWithoutCleanup()
    {
        var dc = await SetUpAsync(seed: 1, _Healthy);

        var info = await GetAsync<CephOsdActionInfoDto>($"/api/datacenters/{dc.Id}/ceph/osds/5");
        var job = await PostAsync<JobDto>($"/api/datacenters/{dc.Id}/ceph/osds/5/recreate", new CephOsdRecreateRequest());
        var destroying = await WaitAsync(job.Id, j => j.Steps[3] is { State: JobState.Waiting, Manual: not null });
        // The person forgets --cleanup: the ceph-… group stays on the disk, the API erases it before creation.
        _Factory.FakePveState.DestroyOsdByHand("pve-node-02", 5, cleanup: false);
        var creating = await WaitAsync(job.Id, j => j.Steps[4] is { State: JobState.Waiting, Manual: not null });
        _Factory.FakePveState.CreateOsdByHand("pve-node-02", "/dev/nvme2n1");
        var done = await WaitAsync(job.Id);

        var osd = (await GetAsync<CephOverviewDto>($"/api/datacenters/{dc.Id}/ceph/overview?refresh=true")).Hosts.SelectMany(h => h.Osds).Single(o => o.Id == 5);
        var audit = await GetAsync<AuditPage>($"/api/audit?action={AuditActions.CephOsd}&datacenterId={dc.Id}&pageSize=100");
        Assert.Multiple(() =>
        {
            Assert.That(info.OsdBySsh, Is.False);
            Assert.That(destroying.Steps[3].Manual!.Command, Is.EqualTo("pveceph osd destroy 5 --cleanup 1"));
            Assert.That(destroying.Steps[3].Manual!.CanSkip, Is.False);
            Assert.That(creating.Steps[3].State, Is.EqualTo(JobState.Ok), "suppression constatée seule");
            Assert.That(creating.Steps[4].Manual!.Command, Is.EqualTo("pveceph osd create /dev/nvme2n1"));
            Assert.That(audit.Items.Any(e => e.Success && e.Details?.Contains("groupe LVM ceph-", StringComparison.Ordinal) == true), Is.True,
                "groupe orphelin effacé avant la création");
            Assert.That(done.State, Is.EqualTo(JobState.Ok), Steps(done));
            Assert.That((osd.Up, osd.In, osd.Device), Is.EqualTo((true, true, "/dev/nvme2n1")));
        });
    }

    [Test]
    public async Task RecreateOsd_WhenDoneIsClickedWithoutRunningTheCommand_ShouldRefuseAndKeepWaitingThenPutTheOsdBackIn()
    {
        var dc = await SetUpAsync(seed: 1, _Healthy);

        var job = await PostAsync<JobDto>($"/api/datacenters/{dc.Id}/ceph/osds/5/recreate", new CephOsdRecreateRequest());
        await WaitAsync(job.Id, j => j.Steps[3] is { State: JobState.Waiting, Manual: not null });
        var done = await _Client.PostAsJsonAsync($"/api/jobs/{job.Id}/steps/3/manual", new JobManualRequest { Resolution = JobManualResolution.Done },
            ApiFactory.Json);
        var body = await done.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json);
        var still = await GetAsync<JobDto>($"/api/jobs/{job.Id}");
        var audit = await GetAsync<AuditPage>($"/api/audit?action={AuditActions.RunTool}&pageSize=100");
        await _Client.PostAsJsonAsync($"/api/jobs/{job.Id}/cancel", new { }, ApiFactory.Json);
        var ended = await WaitAsync(job.Id);
        var osd = (await GetAsync<CephOverviewDto>($"/api/datacenters/{dc.Id}/ceph/overview?refresh=true")).Hosts.SelectMany(h => h.Osds).Single(o => o.Id == 5);

        Assert.Multiple(() =>
        {
            Assert.That(done.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(body?.Error?.Message, Is.EqualTo(Messages.SousTaches_Manual_NotSeen));
            Assert.That(still.Steps[3].State, Is.EqualTo(JobState.Waiting), "toujours en attente");
            Assert.That(audit.Items.Any(e => !e.Success && e.Details?.Contains("rien de constaté", StringComparison.Ordinal) == true), Is.True, "refus audité");
            Assert.That(ended.Steps.Any(s => s.State == JobState.Ok && s.Message == F(Messages.CephOsd_BackIn, "osd.5")), Is.True, Steps(ended));
            Assert.That((osd.Up, osd.In), Is.EqualTo((true, true)), "OSD intact, remis « in » et redémarré");
        });
    }

    [Test]
    public async Task HealthSpread_WhenARuleByRoomKeepsCopiesInOneSite_ShouldSpreadEveryPoolOneAtATime()
    {
        // rep-zone rule (chooseleaf room), site dc1 has two rooms; Health's "Set up", one pool at a time. First pool:
        // Ceph takes the rule 2 s later (clean meanwhile), then moves for 2 s: the next pool waits for the end of the move.
        var dc = await SetUpAsync(seed: 1, o => _Healthy(o) with { CephZones = "shared", CephRemapLag = 2 }, ssh: true);
        await PutSettingAsync(MaintenanceSettings.PollSeconds.Key, "1");
        await PutSettingAsync(CephSettings.SpreadSettleSeconds.Key, "10");
        Assert.That((await _Client.PostAsync("/api/health/refresh", null)).IsSuccessStatusCode, Is.True);
        var url = $"/api/health/fix/ceph-pool-sites/ceph-vm?target={dc.Id}";

        var fix = await GetAsync<HealthFixDto>(url);
        var result = await PostAsync<OperationResult>(url, new HealthFixRequest { Shown = CephHealthFixRules.SpreadOneByOne });
        var done = await WaitAsync(result.Job!.Id);
        var overview = await GetAsync<CephOverviewDto>($"/api/datacenters/{dc.Id}/ceph/overview?refresh=true");

        Assert.Multiple(() =>
        {
            Assert.That(fix.Blocker, Is.Null);
            Assert.That(fix.PoolSites!.Create, Is.EqualTo(new[] { "wilco_sites_2" }));
            Assert.That(done.State, Is.EqualTo(JobState.Ok), Steps(done));
            Assert.That(done.Phases.Select(p => p.Label), Is.EqualTo(new[] { "Répartir les copies" }.Concat(fix.PoolSites.Pools.Select(p => $"Pool {p.Pool}"))));
            var waits = done.Steps.Where(s => s.Label.StartsWith("Attendre que Ceph soit propre", StringComparison.Ordinal)).ToList();
            Assert.That(waits, Has.Count.EqualTo(fix.PoolSites.Pools.Count - 1));
            Assert.That(waits.Select(s => s.EndedAt - s.StartedAt), Has.All.GreaterThanOrEqualTo(TimeSpan.FromSeconds(3)),
                "jamais de pool suivant sur le « propre » lu avant que Ceph ait pris la règle");
            Assert.That(overview.Pools.Where(p => p.Type != "erasure").Select(p => (p.CrushRule, p.SpreadsSites)).Distinct(),
                Is.EqualTo(new[] { ((string?)"wilco_sites_2", (bool?)true) }), "tous les pools répartis, plus d'alerte");
        });
    }

    [Test]
    public async Task SetRedundancyAsync_WhenAPoolHasOneCopy_ShouldRaiseMinSizeOnlyOnceTheCopiesExist()
    {
        var dc = await SetUpAsync(seed: 1, _Healthy);
        await PutSettingAsync(CephSettings.SpreadSettleSeconds.Key, "10");
        var state = _Factory.FakePveState;
        state.SetCephPool("pve-node-01", ".mgr", null, size: "1", minSize: "1");
        await Task.Delay(1500);
        (int Size, int MinSize) Copies() => state.CephPools("pve-node-01").Where(p => (string?)p["pool_name"] == ".mgr").Select(p => ((int)p["size"]!, (int)p["min_size"]!)).Single();
        var before = new List<(int, int)>();
        state.OnWrite = (_, path) =>
        {
            if (path.Contains("ceph/pool", StringComparison.Ordinal))
                before.Add(Copies());
            return default;
        };

        var job = await _Factory.Services.GetRequiredService<ICephSetupService>().SetRedundancyAsync(dc.Id, [".mgr"], AppUser.System, CancellationToken.None);
        var done = await WaitAsync(job.Id);

        Assert.Multiple(() =>
        {
            Assert.That(done.State, Is.EqualTo(JobState.Ok), Steps(done));
            Assert.That(before, Is.EqualTo(new[] { (1, 1), (3, 1) }), "min_size reste à 1 tant que les copies n'existent pas");
            Assert.That(Copies(), Is.EqualTo((3, 2)));
            Assert.That(done.Steps[1].EndedAt - done.Steps[1].StartedAt, Is.GreaterThanOrEqualTo(TimeSpan.FromSeconds(3)), "attente avant min_size 2");
        });
    }

    [Test]
    public async Task Sites_ShouldPlaceEachNodeInItsSiteThenSpreadThePoolsTwoPerSite()
    {
        var dc = await SetUpAsync(seed: 1, _Healthy, ssh: true);
        var request = new CephSitesRequest
        {
            Nodes = [new() { Node = "pve-node-01", Site = "paris" }, new() { Node = "pve-node-02", Site = "paris" }, new() { Node = "pve-node-03", Site = "lyon" }]
        };

        var job = await PostAsync<JobDto>($"/api/datacenters/{dc.Id}/ceph/sites", request);
        var done = await WaitAsync(job.Id);

        var overview = await GetAsync<CephOverviewDto>($"/api/datacenters/{dc.Id}/ceph/overview?refresh=true");
        var audit = await GetAsync<AuditPage>($"/api/audit?action={AuditActions.CephSites}&datacenterId={dc.Id}");
        Assert.Multiple(() =>
        {
            Assert.That(done.State, Is.EqualTo(JobState.Ok), Steps(done));
            Assert.That(done.Phases.Select(p => p.Label), Is.EqualTo(new[] { "Ranger les nœuds", "Répartir les copies", "Ranger les règles" }), "règles sans pool retirées à chaque passage");
            Assert.That(done.Steps.Select(s => s.Label), Does.Contain("pve-node-03 : site lyon").And.Contain("Règle wilco_sites_2")
                .And.Contain("Règle wilco_sites_2_ssd").And.Contain("ceph-vm : règle wilco_sites_2_ssd, 3 copies, 2 au moins pour écrire").And.Contain(".mgr : règle wilco_sites_2, 3 copies, 2 au moins pour écrire"));
            Assert.That(overview.Hosts.Select(h => (h.Name, h.Site)),
                Is.EqualTo(new[] { ("pve-node-01", (string?)"paris"), ("pve-node-02", "paris"), ("pve-node-03", "lyon") }));
            Assert.That(overview.Pools.Select(p => (p.CrushRule, p.SpreadsSites, p.Size)).Distinct().Order(),
                Is.EqualTo(new[] { ((string?)"wilco_sites_2", (bool?)true, 3), ("wilco_sites_2_ssd", true, 3) }), "tous les pools répartis, classe ssd gardée");
            Assert.That(audit.Items.Count(e => e.Success), Is.EqualTo(9), "3 nœuds, 2 règles, 3 pools, règles rangées");
            Assert.That(_Factory.FakePveState.CephRuleNames(), Does.Contain("wilco_sites_2").And.Contain("wilco_sites_2_ssd"), "règles utilisées gardées");
        });

        // Back out of sites: the pools first go back to a per-node rule (their class kept), then the nodes leave the sites.
        var back = new CephSitesRequest { Nodes = request.Nodes.Select(n => n with { Site = null }).ToList(), SpreadPools = false };
        var undone = await WaitAsync((await PostAsync<JobDto>($"/api/datacenters/{dc.Id}/ceph/sites", back)).Id);
        var after = await GetAsync<CephOverviewDto>($"/api/datacenters/{dc.Id}/ceph/overview?refresh=true");
        Assert.Multiple(() =>
        {
            Assert.That(undone.State, Is.EqualTo(JobState.Ok), Steps(undone));
            Assert.That(undone.Phases.Select(p => p.Label), Is.EqualTo(new[] { "Remettre les copies par nœud", "Ranger les nœuds", "Ranger les règles" }));
            Assert.That(after.Hosts.Select(h => h.Site), Has.All.Null);
            Assert.That(after.Pools.Select(p => p.CrushRule).Distinct().Order(), Is.EqualTo(new[] { "replicated_rule", "wilco_hosts_ssd" }));
            // Before: wilco_sites_2 and wilco_sites_2_ssd stayed in the CRUSH map without any pool.
            Assert.That(_Factory.FakePveState.CephRuleNames(), Is.EqualTo(new[] { "replicated_rule", "replicated_ssd", "wilco_hosts_ssd" }));
        });
    }

    [Test]
    public async Task Sites_WhenEveryNodeHasAZoneAndEachSiteTwo_ShouldPlaceThemInTheirZoneAndUseTheZoneRule()
    {
        var dc = await SetUpAsync(seed: 1, o => _Healthy(o) with { NodeCount = 4 }, ssh: true);
        Assert.That((await PostAsync<NodeSshTestDto>($"/api/node-ssh/test/{dc.Id}/pve-node-04", new { })).Success, Is.True, "pve-node-04");
        var request = new CephSitesRequest
        {
            Nodes =
            [
                new() { Node = "pve-node-01", Site = "paris", Zone = "s1" }, new() { Node = "pve-node-02", Site = "paris", Zone = "s2" },
                new() { Node = "pve-node-03", Site = "lyon", Zone = "l1" }, new() { Node = "pve-node-04", Site = "lyon", Zone = "l2" }
            ]
        };

        var job = await PostAsync<JobDto>($"/api/datacenters/{dc.Id}/ceph/sites", request);
        var done = await WaitAsync(job.Id);

        var overview = await GetAsync<CephOverviewDto>($"/api/datacenters/{dc.Id}/ceph/overview?refresh=true");
        Assert.Multiple(() =>
        {
            Assert.That(done.State, Is.EqualTo(JobState.Ok), Steps(done));
            Assert.That(done.Steps.Select(s => s.Label), Does.Contain("pve-node-03 : site lyon, zone l1").And.Contain("Règle wilco_sites_2z"));
            Assert.That(overview.Hosts.Select(h => (h.Name, h.Site, h.Zone)), Is.EqualTo(new[]
            {
                ("pve-node-01", (string?)"paris", (string?)"s1"), ("pve-node-02", "paris", "s2"), ("pve-node-03", "lyon", "l1"), ("pve-node-04", "lyon", "l2")
            }));
            Assert.That(overview.Pools.Select(p => (p.CrushRule, p.SpreadsSites)).Distinct().Order(),
                Is.EqualTo(new[] { ((string?)"wilco_sites_2z", (bool?)true), ("wilco_sites_2z_ssd", true) }));
        });
    }

    // ------------------------------------------------------------------------------------------------

    [Test]
    public async Task CrushRules_ShouldCreateRefuseInvalidOrUsedRebuildWithItsPoolsThenDeleteWithAudit()
    {
        // Ceph takes a pool's new rule 2 s later, then moves for 2 s: the next pool waits for the end of the move.
        var dc = await SetUpAsync(seed: 1, o => _Healthy(o) with { CephRemapLag = 2 }, ssh: true);
        var rules = $"/api/datacenters/{dc.Id}/ceph/rules";
        var before = await GetAsync<CephOverviewDto>($"/api/datacenters/{dc.Id}/ceph/overview?refresh=true");
        var used = before.CrushRules.First(r => r.Pools.Count > 0 && r.Name != CephCrushRuleRules.DefaultRule);

        // Create: by the SSH key (crush-rule-new), the rule enters the map, simple, stated in plain words.
        var created = await WaitAsync((await PostAsync<JobDto>(rules, new CephCrushRuleRequest { Name = "par-noeud-ssd", DeviceClass = "ssd" })).Id);
        // Refusals revalidated by the API: name taken, level absent under the root, rule in use, default rule.
        using var taken = await _Client.PostAsJsonAsync(rules, new CephCrushRuleRequest { Name = "par-noeud-ssd" }, ApiFactory.Json);
        using var noRoom = await _Client.PostAsJsonAsync(rules, new CephCrushRuleRequest { Name = "par-salle", Domain = "room" }, ApiFactory.Json);
        using var inUse = await _Client.DeleteAsync($"{rules}/{used.Name}");
        using var keep = await _Client.DeleteAsync($"{rules}/{CephCrushRuleRules.DefaultRule}");
        var afterCreate = await GetAsync<CephOverviewDto>($"/api/datacenters/{dc.Id}/ceph/overview?refresh=true");
        Assert.Multiple(() =>
        {
            Assert.That(created.State, Is.EqualTo(JobState.Ok), Steps(created));
            var made = afterCreate.CrushRules.Single(r => r.Name == "par-noeud-ssd");
            Assert.That((made.Root, made.Domain, made.DeviceClass, made.Simple, made.Pools.Count),
                Is.EqualTo(((string?)"default", (string?)"host", (string?)"ssd", true, 0)));
            Assert.That((taken.StatusCode, noRoom.StatusCode, inUse.StatusCode, keep.StatusCode),
                Is.EqualTo((HttpStatusCode.BadRequest, HttpStatusCode.BadRequest, HttpStatusCode.BadRequest, HttpStatusCode.BadRequest)));
        });

        // Modify a rule in use: remade under a temporary name, pools moved onto it one by one, old one removed, new one renamed.
        using var put = await _Client.PutAsJsonAsync($"{rules}/{used.Name}", new CephCrushRuleRequest { Root = "default", Domain = "host" }, ApiFactory.Json);
        var edited = await WaitAsync((await put.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json))!.Data!.Id);
        // Modifying is never recorded as "rule deleted" (32·78): its SSH steps are audited as 32·77.
        var editAudit = await GetAsync<AuditPage>($"/api/audit?datacenterId={dc.Id}&action={AuditActions.CephCrushRuleDelete}");
        using var delete = await _Client.DeleteAsync($"{rules}/par-noeud-ssd");
        var deleted = await WaitAsync((await delete.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json))!.Data!.Id);
        var after = await GetAsync<CephOverviewDto>($"/api/datacenters/{dc.Id}/ceph/overview?refresh=true");
        var audit = await GetAsync<AuditPage>($"/api/audit?datacenterId={dc.Id}&action={AuditActions.CephCrushRuleDelete}");
        Assert.Multiple(() =>
        {
            Assert.That(edited.State, Is.EqualTo(JobState.Ok), Steps(edited));
            Assert.That(edited.Steps.Select(st => st.Label).First(), Is.EqualTo($"Règle {used.Name}-new créée"));
            Assert.That(edited.Phases.Select(p => p.Blocking), Is.Not.Empty.And.All.True, "une étape en échec arrête la suite");
            Assert.That(editAudit.Items.Where(e => e.Success), Is.Empty, "modifier n'est pas supprimer");
            var rebuilt = after.CrushRules.Single(r => r.Name == used.Name);
            Assert.That((rebuilt.DeviceClass, rebuilt.Domain, rebuilt.Pools), Is.EqualTo(((string?)null, (string?)"host", used.Pools)), "mêmes pools, règle refaite");
            Assert.That(after.CrushRules.Select(r => r.Name), Does.Not.Contain($"{used.Name}-new").And.Not.Contain("par-noeud-ssd"));
            Assert.That(deleted.State, Is.EqualTo(JobState.Ok), Steps(deleted));
            Assert.That(audit.Items.Select(e => e.Success), Does.Contain(true).And.Contain(false), "suppression réussie et refus audités");
        });
    }

    [Test]
    public async Task EditCrushRule_WhenTheTemporaryRuleCannotBeCreated_ShouldKeepTheRuleAndStopThere()
    {
        var dc = await SetUpAsync(seed: 1, o => _Healthy(o) with { CephRuleRefused = ["libre-new"] }, ssh: true);
        var rules = $"/api/datacenters/{dc.Id}/ceph/rules";
        var created = await WaitAsync((await PostAsync<JobDto>(rules, new CephCrushRuleRequest { Name = "libre" })).Id);

        using var put = await _Client.PutAsJsonAsync($"{rules}/libre", new CephCrushRuleRequest { Root = "default", Domain = "host", DeviceClass = "ssd" },
            ApiFactory.Json);
        var edited = await WaitAsync((await put.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json))!.Data!.Id,
            j => j.IsFinished || j.Phases.Any(p => p.AwaitingDecision));
        var after = await GetAsync<CephOverviewDto>($"/api/datacenters/{dc.Id}/ceph/overview?refresh=true");
        Assert.Multiple(() =>
        {
            Assert.That(created.State, Is.EqualTo(JobState.Ok), Steps(created));
            Assert.That(edited.Steps[0].State, Is.EqualTo(JobState.Error), Steps(edited));
            Assert.That(edited.Steps.Skip(1).Select(st => st.State), Has.None.EqualTo(JobState.Ok), "rien d'autre n'est lancé");
            Assert.That(after.CrushRules.Select(r => r.Name), Does.Contain("libre").And.Not.Contain("libre-new"), "la règle n'est jamais détruite par Modifier");
        });
    }

    /// <summary>
    ///     New fake cluster (given seed), test datacenter (armed by default), job checks every second. <paramref name="ssh" />:
    ///     maintenance SSH key created and tried on each node, played by the fake Proxmox (OSDs created and deleted by it); otherwise the
    ///     token alone (403 from Proxmox: manual steps).
    /// </summary>
    private async Task<DatacenterDto> SetUpAsync(int seed, Func<FakePveOptions, FakePveOptions>? variant = null, bool ssh = false)
    {
        _Factory = await _Hosts.GetAsync(settings: ssh ? new Dictionary<string, string> { ["Wilco:SimulatedNodeShell"] = "true" } : null);
        await _Factory.InitializeFakePveAsync(variant, seed: seed);
        _Client = _Factory.CreateClient();
        await ApiFactory.AllowSlowMachineAsync(_Client);
        await PutSettingAsync(MaintenanceSettings.PollSeconds.Key, "1");
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        if (ssh)
        {
            Assert.That((await _Client.PostAsync("/api/node-ssh/key", null)).StatusCode, Is.EqualTo(HttpStatusCode.OK));
            foreach (var node in new[] { "pve-node-01", "pve-node-02", "pve-node-03" })
                Assert.That((await PostAsync<NodeSshTestDto>($"/api/node-ssh/test/{dc.Id}/{node}", new { })).Success, Is.True, node);
        }

        return dc;
    }

    private async Task PutSettingAsync(string key, string value)
    {
        var saved = await _Client.PutAsJsonAsync($"/api/settings/{key}", new SettingUpdateRequest { Value = value });
        Assert.That(saved.StatusCode, Is.EqualTo(HttpStatusCode.OK));
    }

    private static CephSetupRequest Proposed(CephSetupPlanDto plan, string? network) => new()
    {
        Install = [.. plan.Nodes.Where(n => n.ProposeInstall).Select(n => n.Name)],
        Monitors = [.. plan.Nodes.Where(n => n.ProposeMonitor).Select(n => n.Name)],
        Managers = [.. plan.Nodes.Where(n => n.ProposeManager).Select(n => n.Name)],
        Disks = [.. plan.Nodes.SelectMany(n => n.FreeDisks.Select(d => new CephDiskRef { Node = n.Name, DevPath = d.DevPath }))],
        Network = network,
        CreatePool = !plan.HasDataPool
    };

    private static string Steps(JobDto job) => string.Join(" ; ", job.Steps.Select(s => $"{s.Label} : {s.State} {s.Message}"));

    private Task<JobDto> StartAsync(string dcId, CephSetupRequest request) => PostAsync<JobDto>($"/api/datacenters/{dcId}/ceph/setup", request);

    private async Task<JobDto> WaitAsync(string id, Func<JobDto, bool>? condition = null)
    {
        var deadline = DateTime.UtcNow.AddSeconds(90);
        JobDto? last = null;
        while (DateTime.UtcNow < deadline)
        {
            var job = last = await GetAsync<JobDto>($"/api/jobs/{id}");
            if ((condition ?? (j => j.IsFinished))(job))
                return job;
            Assert.That(job.Phases.Any(p => p.AwaitingDecision), Is.False,
                $"suite suspendue : {string.Join(" ; ", job.Steps.Where(s => s.State == JobState.Error).Select(s => $"{s.Label} : {s.Message}"))}");
            await Task.Delay(200);
        }

        Assert.Fail($"Le job {id} n'est pas arrivé où il fallait à temps : {last?.State}, "
                    + string.Join(" ; ", last?.Steps.Select(s => $"{s.Label} : {s.State} {s.Message}") ?? []));
        throw new InvalidOperationException("inaccessible");
    }

    private Task<T> GetAsync<T>(string url) => _Client.GetDataAsync<T>(url);

    private Task<T> PostAsync<T>(string url, object request) => _Client.PostDataAsync<T>(url, request);
}
