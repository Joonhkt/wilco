using System.Net;
using System.Net.Http.Json;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Services;
using Wilco.FakePve;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     "New pool" and "New CephFS" (Ceph page, No. 32·57 to 32·59) against the fake Proxmox: pool created with its settings and its
///     storage, refusal of a taken name; CephFS created with its two metadata servers, then a second CephFS on one more server.
/// </summary>
[TestFixture]
public sealed class CephCreateIntegrationTests
{
    private readonly SharedApiHosts _Hosts = new();
    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;

    [TearDown]
    public void TearDown() => _Client.Dispose();

    [OneTimeTearDown]
    public async Task OneTimeTearDown() => await _Hosts.DisposeAsync();

    [Test]
    public async Task CreatePool_WhenTheNameIsFree_ShouldCreateItWithItsSettingsAndStorage()
    {
        var dc = await SetUpAsync();
        var before = await GetAsync<CephCreatePlanDto>($"/api/datacenters/{dc.Id}/ceph/create");

        var job = await PostAsync<JobDto>($"/api/datacenters/{dc.Id}/ceph/pools",
            new CephPoolCreateRequest { Name = "archives", Size = 3, MinSize = 2, PgNum = 64, Autoscale = "warn" });
        var done = await WaitAsync(job.Id);
        var overview = await GetAsync<CephOverviewDto>($"/api/datacenters/{dc.Id}/ceph/overview?refresh=true");
        var after = await GetAsync<CephCreatePlanDto>($"/api/datacenters/{dc.Id}/ceph/create");
        var taken = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/ceph/pools", new CephPoolCreateRequest { Name = "ceph-vm" }, ApiFactory.Json);
        var audit = await GetAsync<AuditPage>($"/api/audit?action={AuditActions.CephPoolCreate}&datacenterId={dc.Id}");

        Assert.Multiple(() =>
        {
            Assert.That(before.CrushRules, Does.Contain("replicated_rule"));
            Assert.That(before.Nodes.Count(n => n.HasOsds), Is.EqualTo(3));
            Assert.That(done.State, Is.EqualTo(JobState.Ok), Steps(done));
            Assert.That(overview.Pools.Single(p => p.Name == "archives").Autoscale, Is.EqualTo("warn"));
            Assert.That(after.Storages, Does.Contain("archives"), "stockage RBD ajouté");
            Assert.That(taken.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(audit.Items.Where(e => e.Success).Select(e => e.Details),
                Has.Some.EqualTo("pveceph pool create archives --size 3 --min_size 2 --application rbd --pg_autoscale_mode warn --pg_num 64 --add_storages 1"));
            Assert.That(audit.Items.Where(e => !e.Success).Select(e => e.Details), Has.Some.Contains("ceph-vm"), "refus tracé");
        });
    }

    [TestCase(1, 1)]
    [TestCase(2, 1)]
    public async Task CreatePool_WhenOnlyOneCopyIsKept_ShouldStayAllowedAndWarnOnTheStep(int size, int minSize)
    {
        var dc = await SetUpAsync();

        var done = await WaitAsync((await PostAsync<JobDto>($"/api/datacenters/{dc.Id}/ceph/pools",
            new CephPoolCreateRequest { Name = "solo", Size = size, MinSize = minSize, PgNum = 64 })).Id);

        Assert.Multiple(() =>
        {
            Assert.That(done.State, Is.EqualTo(JobState.Ok), Steps(done));
            Assert.That(done.Steps.Single().Message, Is.EqualTo("Une seule copie : un disque perdu = données perdues."));
        });
    }

    [Test]
    public async Task CreatePool_WhenAHostHasNoOsdInService_ShouldRefuseMoreCopiesThanTheRulePlaces()
    {
        var dc = await SetUpAsync();
        _Factory.FakePveState.SetCephIncident(FakeCephIncident.HostLost);

        var refused = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/ceph/pools",
            new CephPoolCreateRequest { Name = "archives", Size = 3, MinSize = 2, PgNum = 64 }, ApiFactory.Json);

        Assert.Multiple(async () =>
        {
            Assert.That(refused.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(await refused.Content.ReadAsStringAsync(), Does.Contain("ne place que 2 copies"));
        });
    }

    [Test]
    public async Task EditPool_WhenCephIsDegradedAndTheRuleChanges_ShouldRefuseTheDataMove()
    {
        var dc = await SetUpAsync();
        _Factory.FakePveState.SetCephIncident(FakeCephIncident.OneOsdDown);
        var pool = (await GetAsync<CephOverviewDto>($"/api/datacenters/{dc.Id}/ceph/overview?refresh=true")).Pools.Single(p => p.Name == "ceph-vm");

        var refused = await _Client.PutAsJsonAsync($"/api/datacenters/{dc.Id}/ceph/pools/ceph-vm",
            new CephPoolEditRequest { Size = pool.Size, MinSize = pool.MinSize, Autoscale = pool.Autoscale ?? "on", CrushRule = pool.CrushRule == "replicated_ssd" ? "replicated_rule" : "replicated_ssd" }, ApiFactory.Json);

        Assert.Multiple(async () =>
        {
            Assert.That(refused.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(await refused.Content.ReadAsStringAsync(), Does.Contain("Ceph doit être sain"));
        });
    }

    [Test]
    public async Task CreateFs_WhenNoMetadataServer_ShouldCreateTwoThenTheCephFsAndAllowASecondOne()
    {
        var dc = await SetUpAsync();

        var first = await WaitAsync((await PostAsync<JobDto>($"/api/datacenters/{dc.Id}/ceph/filesystems",
            new CephFsCreateRequest { Name = "cephfs", MdsNodes = ["pve-node-01", "pve-node-02"] })).Id);
        var between = await GetAsync<CephCreatePlanDto>($"/api/datacenters/{dc.Id}/ceph/create");
        var second = await WaitAsync((await PostAsync<JobDto>($"/api/datacenters/{dc.Id}/ceph/filesystems",
            new CephFsCreateRequest { Name = "media", MdsNodes = ["pve-node-03"], PgNum = 64 })).Id);
        var after = await GetAsync<CephCreatePlanDto>($"/api/datacenters/{dc.Id}/ceph/create");
        var again = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/ceph/filesystems", new CephFsCreateRequest { Name = "media" }, ApiFactory.Json);
        var mdsAudit = await GetAsync<AuditPage>($"/api/audit?action={AuditActions.CephMdsCreate}&datacenterId={dc.Id}");

        Assert.Multiple(() =>
        {
            Assert.That(first.State, Is.EqualTo(JobState.Ok), Steps(first));
            Assert.That(first.Steps.Select(s => s.Label), Is.EqualTo(new[]
            {
                "Créer le serveur de métadonnées sur pve-node-01", "Créer le serveur de métadonnées sur pve-node-02",
                "Attendre que les serveurs de métadonnées soient prêts", "Créer le CephFS « cephfs » et son stockage"
            }));
            Assert.That(between.FileSystems, Is.EqualTo(new[] { "cephfs" }));
            Assert.That(between.Pools, Does.Contain("cephfs_data").And.Contain("cephfs_metadata"));
            Assert.That(between.Storages, Does.Contain("cephfs"));
            Assert.That(between.Mds.Select(m => m.State), Is.EquivalentTo(new[] { "up:active", "up:standby" }));
            Assert.That(second.State, Is.EqualTo(JobState.Ok), Steps(second));
            Assert.That(after.FileSystems, Is.EqualTo(new[] { "cephfs", "media" }), "second CephFS permis");
            Assert.That(again.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), "nom déjà pris");
            Assert.That(mdsAudit.Items.Count(e => e.Success), Is.EqualTo(3));
        });
    }

    // V4A qualification: pg_autoscale_mode alone on a pool created by wilco → "pool does not exist" at the fake Proxmox (only its 3 original pools).
    [Test]
    public async Task EditPool_WhenOnlyTheAutoscaleOfANewPoolChanges_ShouldApplyIt()
    {
        var dc = await SetUpAsync(ssh: true);
        Assert.That((await WaitAsync((await PostAsync<JobDto>($"/api/datacenters/{dc.Id}/ceph/pools",
            new CephPoolCreateRequest { Name = "archives", Size = 3, MinSize = 2, PgNum = 64, Autoscale = "on" })).Id)).State, Is.EqualTo(JobState.Ok));

        var edited = await WaitAsync((await SendAsync<JobDto>(HttpMethod.Put, $"/api/datacenters/{dc.Id}/ceph/pools/archives",
            new CephPoolEditRequest { Size = 3, MinSize = 2, Autoscale = "warn" })).Id);
        var pool = (await GetAsync<CephOverviewDto>($"/api/datacenters/{dc.Id}/ceph/overview?refresh=true")).Pools.Single(p => p.Name == "archives");

        Assert.Multiple(() =>
        {
            Assert.That(edited.State, Is.EqualTo(JobState.Ok), Steps(edited));
            Assert.That(pool.Autoscale, Is.EqualTo("warn"));
        });
    }

    [Test]
    public async Task EditThenDestroyPool_WhenEmpty_ShouldApplyTheChangeThenAllowDestructionOnlyForTheGesture()
    {
        var dc = await SetUpAsync(ssh: true);
        Assert.That((await WaitAsync((await PostAsync<JobDto>($"/api/datacenters/{dc.Id}/ceph/pools",
            new CephPoolCreateRequest { Name = "archives", Size = 3, MinSize = 2, PgNum = 64, Autoscale = "warn" })).Id)).State, Is.EqualTo(JobState.Ok));

        var edited = await WaitAsync((await SendAsync<JobDto>(HttpMethod.Put, $"/api/datacenters/{dc.Id}/ceph/pools/archives",
            new CephPoolEditRequest { Size = 2, MinSize = 1, TargetRatio = 0.4, Autoscale = "on" })).Id);
        var pool = (await GetAsync<CephOverviewDto>($"/api/datacenters/{dc.Id}/ceph/overview?refresh=true")).Pools.Single(p => p.Name == "archives");
        var plan = await GetAsync<CephDestroyPlanDto>($"/api/datacenters/{dc.Id}/ceph/pools/archives/destroy");
        var unticked = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/ceph/pools/archives/destroy", new CephDestroyRequest { Confirm = "archives" }, ApiFactory.Json);
        var used = await GetAsync<CephDestroyPlanDto>($"/api/datacenters/{dc.Id}/ceph/pools/ceph-vm/destroy");
        var destroyed = await WaitAsync((await PostAsync<JobDto>($"/api/datacenters/{dc.Id}/ceph/pools/archives/destroy",
            new CephDestroyRequest { Confirm = "archives", RemoveStorages = true })).Id);
        var after = await GetAsync<CephOverviewDto>($"/api/datacenters/{dc.Id}/ceph/overview?refresh=true");
        var log = await GetAsync<CephLogDto>($"/api/datacenters/{dc.Id}/ceph/log");

        Assert.Multiple(() =>
        {
            Assert.That(edited.State, Is.EqualTo(JobState.Ok), Steps(edited));
            Assert.That((pool.Size, pool.TargetRatio, pool.Autoscale), Is.EqualTo((2, (double?)0.4, "on")));
            Assert.That((plan.Refusal, plan.Storages), Is.EqualTo(((string?)null, new[] { "archives" })));
            Assert.That(unticked.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), "stockage restant sans « retirer aussi »");
            Assert.That(used.Refusal, Is.Not.Null, "pool ceph-vm : des VM ont leurs disques dessus");
            Assert.That(destroyed.State, Is.EqualTo(JobState.Ok), Steps(destroyed));
            Assert.That(after.Pools.Select(p => p.Name), Does.Not.Contain("archives"));
            Assert.That((_Factory.FakePveState.CephPoolDeleteAllowed, _Factory.FakePveState.CephPoolDeleteToggles), Is.EqualTo((false, 2)),
                "destruction autorisée puis retirée");
            Assert.That(log.Lines.Select(l => l.Level), Does.Not.Contain("DBG").And.Contain("ERR"));
            Assert.That(log.Lines[0].Text, Does.Contain("marked itself up"), "dernières lignes du fichier (5 000 lignes DBG avant), la plus récente d'abord");
        });
    }

    // The Ceph of a cluster also serves another one, which declares it as an external storage: only the storages of the first one were looked at.
    [TestCase(true)]
    [TestCase(false)]
    public async Task DestroyPool_WhenAnotherDatacenterUsesItOrCannotBeRead_ShouldRefuse(bool readable)
    {
        var dc = await SetUpAsync(ssh: true, two: true);
        Assert.That((await WaitAsync((await PostAsync<JobDto>($"/api/datacenters/{dc.Id}/ceph/pools",
            new CephPoolCreateRequest { Name = "archives", Size = 3, MinSize = 2, PgNum = 64, Autoscale = "warn" })).Id)).State, Is.EqualTo(JobState.Ok));
        var monitor = (await GetAsync<CephOverviewDto>($"/api/datacenters/{dc.Id}/ceph/overview?refresh=true")).Monitors[0].Address!.Split(':')[0];
        await PostAsync<DatacenterDto>("/api/datacenters", ApiFactory.FakeDatacenter2());
        var free = await GetAsync<CephDestroyPlanDto>($"/api/datacenters/{dc.Id}/ceph/pools/archives/destroy");
        if (readable)
            _Factory.FakePve2State.AddStorage(new Dictionary<string, string> { ["storage"] = "vm-distant", ["type"] = "rbd", ["pool"] = "archives", ["monhost"] = $"{monitor} 192.0.2.250" });
        else
            _Factory.Network.Kill("fake-pve2.test");

        var plan = await GetAsync<CephDestroyPlanDto>($"/api/datacenters/{dc.Id}/ceph/pools/archives/destroy");
        var refused = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/ceph/pools/archives/destroy",
            new CephDestroyRequest { Confirm = "archives", RemoveStorages = true }, ApiFactory.Json);
        var after = await GetAsync<CephOverviewDto>($"/api/datacenters/{dc.Id}/ceph/overview?refresh=true");

        Assert.Multiple(() =>
        {
            Assert.That(free.Refusal, Is.Null, "l'autre datacenter lu, sans stockage dessus : permis");
            Assert.That(plan.Refusal, Does.Contain("Lab Lyon"));
            Assert.That(refused.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(after.Pools.Select(p => p.Name), Does.Contain("archives"));
        });
    }

    // Storage declared on the CephFS while its metadata servers are being stopped: destroyed all the same; refused, it stayed without a server.
    [Test]
    public async Task DestroyFs_WhenAStorageAppearsDuringTheJob_ShouldKeepItAndStartItsServersAgain()
    {
        var dc = await SetUpAsync(ssh: true);
        Assert.That((await WaitAsync((await PostAsync<JobDto>($"/api/datacenters/{dc.Id}/ceph/filesystems",
            new CephFsCreateRequest { Name = "cephfs", MdsNodes = ["pve-node-01", "pve-node-02"] })).Id)).State, Is.EqualTo(JobState.Ok));
        _Factory.FakePveState.DeleteStorage("cephfs");
        _Factory.FakePveState.CephMdsStopped = () =>
        {
            _Factory.FakePveState.CephMdsStopped = null;
            _Factory.FakePveState.AddStorage(new Dictionary<string, string> { ["storage"] = "partage", ["type"] = "cephfs", ["fs-name"] = "cephfs" });
        };

        var job = await WaitAsync((await PostAsync<JobDto>($"/api/datacenters/{dc.Id}/ceph/fs/cephfs/destroy", new CephDestroyRequest { Confirm = "cephfs" })).Id);
        var after = await GetAsync<CephCreatePlanDto>($"/api/datacenters/{dc.Id}/ceph/create");

        Assert.Multiple(() =>
        {
            Assert.That(job.State, Is.Not.EqualTo(JobState.Ok), Steps(job));
            Assert.That(after.FileSystems, Does.Contain("cephfs"), "un stockage s'en sert : pas détruit");
            Assert.That(after.Mds.Select(m => m.State), Is.EquivalentTo(new[] { "up:active", "up:standby" }), "et toujours servi");
            Assert.That(_Factory.FakePveState.CephPoolDeleteAllowed, Is.False);
        });
    }

    // API restarted between "allowed" and "forbidden again": the closing steps never run.
    [Test]
    public async Task ClearInterruptedDestroy_WhenTheRestartCutTheJob_ShouldForbidAgainAndStartTheServers()
    {
        var dc = await SetUpAsync(ssh: true);
        Assert.That((await WaitAsync((await PostAsync<JobDto>($"/api/datacenters/{dc.Id}/ceph/filesystems",
            new CephFsCreateRequest { Name = "cephfs", MdsNodes = ["pve-node-01", "pve-node-02"] })).Id)).State, Is.EqualTo(JobState.Ok));
        var state = _Factory.FakePveState;
        state.CephService("pve-node-01", "mds.pve-node-01", start: false);
        state.CephPoolDeleteSsh("pve-node-01", "ceph-pool-delete 1");
        for (var i = 0; i < 50 && (await MdsAsync()).All(m => m.State != "down:stopped"); i++)
            await Task.Delay(100);
        JobStepDto Step(int index, string label, JobState step) => new() { Index = index, Label = label, State = step };
        var cut = new JobDto
        {
            Id = "coupe", Tool = ToolIds.CephFsDestroy, Title = "t", DatacenterId = dc.Id, DatacenterName = dc.Name, RequestedBy = "a@x", State = JobState.Interrupted,
            Steps =
            [
                Step(0, string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.CephDestroy_MdsStep, "pve-node-01"), JobState.Ok), Step(1, string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.CephDestroy_MdsStep, "pve-node-02"), JobState.Skipped),
                Step(2, Messages.CephDestroy_AllowStep, JobState.Error), Step(3, string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.CephDestroy_FsStep, "cephfs"), JobState.Skipped),
                Step(4, Messages.CephDestroy_DisallowStep, JobState.Skipped)
            ]
        };

        await _Factory.Services.GetRequiredService<ICephManageService>().ClearInterruptedDestroyAsync([cut], CancellationToken.None);
        for (var i = 0; i < 50 && (await MdsAsync()).Any(m => m.State == "down:stopped"); i++)
            await Task.Delay(100);
        var after = await MdsAsync();

        Assert.Multiple(() =>
        {
            Assert.That(state.CephPoolDeleteAllowed, Is.False, "destruction de nouveau interdite");
            Assert.That(after.Select(m => m.State), Has.None.EqualTo("down:stopped"), "serveur arrêté par la tâche coupée : relancé");
        });

        async Task<IReadOnlyList<CephMdsDto>> MdsAsync() => (await GetAsync<CephCreatePlanDto>($"/api/datacenters/{dc.Id}/ceph/create")).Mds;
    }

    // Production no longer armed after the restart: the permission stays, Health says it and its gesture closes it, armed.
    [Test]
    public async Task ClearInterruptedDestroy_WhenTheProductionIsNoLongerArmed_ShouldBeSaidByHealthAndClosedByItsGesture()
    {
        var dc = await SetUpAsync(ssh: true, protection: DatacenterProtection.Production);
        var state = _Factory.FakePveState;
        state.CephPoolDeleteSsh("pve-node-01", "ceph-pool-delete 1");
        var cut = new JobDto
        {
            Id = "coupe", Tool = ToolIds.CephPoolDestroy, Title = "t", DatacenterId = dc.Id, DatacenterName = dc.Name, RequestedBy = "a@x", State = JobState.Interrupted,
            Steps =
            [
                new() { Index = 0, Label = Messages.CephDestroy_AllowStep, State = JobState.Ok }, new() { Index = 1, Label = Messages.CephDestroy_DisallowStep, State = JobState.Skipped }
            ]
        };

        await _Factory.Services.GetRequiredService<ICephManageService>().ClearInterruptedDestroyAsync([cut], CancellationToken.None);
        var left = state.CephPoolDeleteAllowed;
        await _Client.PostAsync("/api/health/refresh", null);
        var said = (await GetAsync<HealthReportDto>("/api/health")).Sections.First(s => s.Id == dc.Id).Findings.Any(f => f.Check == "ceph-delete-allowed");
        var url = $"/api/health/fix/ceph-delete-allowed?target={dc.Id}";
        using var locked = await _Client.PostAsJsonAsync(url, new HealthFixRequest(), ApiFactory.Json);
        var untouched = state.CephPoolDeleteAllowed;
        await _Client.ArmAsync(dc.Id);
        using var done = await _Client.PostAsJsonAsync(url, new HealthFixRequest(), ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(left, Is.True, "no exemption from arming");
            Assert.That(said, Is.True);
            Assert.That((locked.IsSuccessStatusCode, untouched), Is.EqualTo((false, true)));
            Assert.That((done.StatusCode, state.CephPoolDeleteAllowed), Is.EqualTo((HttpStatusCode.OK, false)));
        });
    }

    private async Task<T> SendAsync<T>(HttpMethod method, string url, object body)
    {
        using var request = new HttpRequestMessage(method, url) { Content = JsonContent.Create(body, body.GetType(), options: ApiFactory.Json) };
        var response = await _Client.SendAsync(request);
        var content = await response.Content.ReadFromJsonAsync<ApiResponse<T>>(ApiFactory.Json);
        Assert.That(content?.Success, Is.True, content?.Error?.Message ?? $"{(int)response.StatusCode} {url}");
        return content!.Data!;
    }

    private async Task<DatacenterDto> SetUpAsync(bool ssh, bool two = false, DatacenterProtection protection = DatacenterProtection.Test)
    {
        _Factory = await _Hosts.GetAsync(settings: new Dictionary<string, string> { ["Wilco:SimulatedNodeShell"] = "true" });
        if (two)
            await _Factory.InitializeTwoFakePvesAsync(o => o with { CephRecovery = TimeSpan.Zero, CephFlags = [] });
        else
            await _Factory.InitializeFakePveAsync(o => o with { CephRecovery = TimeSpan.Zero, CephFlags = [] }, seed: 1);
        _Client = _Factory.CreateClient();
        var saved = await _Client.PutAsJsonAsync($"/api/settings/{MaintenanceSettings.PollSeconds.Key}", new SettingUpdateRequest { Value = "1" });
        Assert.That(saved.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, protection);
        if (!ssh)
            return dc;
        Assert.That((await _Client.PostAsync("/api/node-ssh/key", null)).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        foreach (var node in new[] { "pve-node-01", "pve-node-02", "pve-node-03" })
            await _Client.PostAsync($"/api/node-ssh/test/{dc.Id}/{node}", null);
        return dc;
    }

    private async Task<DatacenterDto> SetUpAsync()
    {
        _Factory = await _Hosts.GetAsync();
        await _Factory.InitializeFakePveAsync(o => o with { CephRecovery = TimeSpan.Zero, CephFlags = [] }, seed: 1);
        _Client = _Factory.CreateClient();
        var saved = await _Client.PutAsJsonAsync($"/api/settings/{MaintenanceSettings.PollSeconds.Key}", new SettingUpdateRequest { Value = "1" });
        Assert.That(saved.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        return await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
    }

    private static string Steps(JobDto job) => string.Join(" ; ", job.Steps.Select(s => $"{s.Label} : {s.State} {s.Message}"));

    private Task<JobDto> WaitAsync(string id) => _Client.WaitJobAsync(id, 90);

    private Task<T> GetAsync<T>(string url) => _Client.GetDataAsync<T>(url);

    private Task<T> PostAsync<T>(string url, object body) => _Client.PostDataAsync<T>(url, body);

    [Test]
    public async Task DestroyPlan_WhenThePoolIsReplicated_ShouldAnnounceTheNetDataLikeThePoolsTab()
    {
        var dc = await SetUpAsync();
        var pool = (await GetAsync<CephOverviewDto>($"/api/datacenters/{dc.Id}/ceph/overview?refresh=true")).Pools.Single(p => p.Name == "ceph-vm");

        var plan = await GetAsync<CephDestroyPlanDto>($"/api/datacenters/{dc.Id}/ceph/pools/ceph-vm/destroy");

        Assert.Multiple(() =>
        {
            Assert.That(pool.Size, Is.GreaterThan(1), "pool répliqué : le brut n'est pas le net");
            Assert.That(plan.BytesUsed, Is.EqualTo(CephPoolRules.NetUsed(pool)), "les données, pas l'occupation brute multipliée par les copies");
        });
    }
}
