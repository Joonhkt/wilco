using System.Net;
using System.Net.Http.Json;
using Entities.Models;
using Entities.Settings;
using Wilco.FakePve;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     "Add disks" (Ceph page) against the fake Proxmox: free disks of several nodes turned into OSDs one by one by the SSH key
///     (class and encryption), each waited for up and in; stop at the first failure; refusal when Ceph is paused or a disk is not free.
/// </summary>
[TestFixture]
public sealed class CephOsdBatchIntegrationTests
{
    private readonly SharedApiHosts _Hosts = new();
    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;

    [TearDown]
    public void TearDown() => _Client.Dispose();

    [OneTimeTearDown]
    public async Task OneTimeTearDown() => await _Hosts.DisposeAsync();

    [Test]
    public async Task AddOsds_WithTheSshKey_ShouldCreateEachOsdOneByOneWithItsClassAndWaitUntilUpAndIn()
    {
        var dc = await SetUpAsync();

        var plan = await GetAsync<CephSetupPlanDto>($"/api/datacenters/{dc.Id}/ceph/setup");
        var job = await PostAsync<JobDto>($"/api/datacenters/{dc.Id}/ceph/osds", new CephOsdBatchRequest
        {
            Disks = [new CephDiskRef { Node = "pve-node-02", DevPath = "/dev/sdc" }, new CephDiskRef { Node = "pve-node-01", DevPath = "/dev/sdd" }],
            DeviceClass = "hdd",
            Encrypted = true
        });
        var done = await WaitAsync(job.Id);
        var overview = await GetAsync<CephOverviewDto>($"/api/datacenters/{dc.Id}/ceph/overview?refresh=true");
        var osds = overview.Hosts.SelectMany(h => h.Osds).ToList();
        var audit = await GetAsync<AuditPage>($"/api/audit?action={AuditActions.CephOsd}&datacenterId={dc.Id}");
        var flags = await GetAsync<AuditPage>($"/api/audit?action={AuditActions.CephFlag}&datacenterId={dc.Id}");

        Assert.Multiple(() =>
        {
            Assert.That(plan.Nodes.Single(n => n.Name == "pve-node-01").FreeDisks.Select(d => d.DevPath), Is.EqualTo(new[] { "/dev/sdc", "/dev/sdd" }));
            Assert.That(done.State, Is.EqualTo(JobState.Ok), Steps(done));
            Assert.That(done.Title, Is.EqualTo("Ajouter 2 disque(s) à Ceph"));
            Assert.That(done.Steps.Select(s => s.Label), Is.EqualTo(new[]
            {
                "Rééquilibrage suspendu (norebalance)", "OSD sur pve-node-01 sdd", "OSD sur pve-node-02 sdc", "Rééquilibrage repris"
            }), "un seul rééquilibrage, nœud après nœud");
            Assert.That(osds, Has.Count.EqualTo(14));
            Assert.That(osds.Where(o => o.DeviceClass == "hdd").Select(o => (o.Host, o.Up, o.In)),
                Is.EquivalentTo(new[] { ("pve-node-01", true, true), ("pve-node-02", true, true) }));
            Assert.That(audit.Items.Where(e => e.Success).Select(e => e.Details), Has.Some.Contains("osd-create sdd:hdd:1"));
            Assert.That(flags.Items.Where(e => e.Success).Select(e => e.Details), Has.Some.EqualTo("norebalance = 1").And.Some.EqualTo("norebalance = 0"),
                "flag posé puis retiré : action CephFlag (3251), sous le n° du lot");
            Assert.That(overview.Flags.Select(f => f.Name), Has.No.Member("norebalance"), "retiré à la fin");
        });
    }

    /// <summary>Each disk of the batch is the one that was chosen, not only its /dev name: read again just before its creation.</summary>
    [Test]
    public async Task AddOsds_WhenAnotherDiskTookTheNameSinceTheRequest_ShouldNotUseIt()
    {
        var dc = await SetUpAsync();
        using var pve = _Factory.CreateFakePveClient();
        var disks = await pve.GetStringAsync("api2/json/nodes/pve-node-02/disks/list");
        var plan = await GetAsync<CephSetupPlanDto>($"/api/datacenters/{dc.Id}/ceph/setup");
        var serial = plan.Nodes.Single(n => n.Name == "pve-node-02").FreeDisks.Single(d => d.DevPath == "/dev/sdc").Serial!;
        _Factory.FakePveState.OnWrite = (_, path) =>
        {
            if (path.EndsWith("/flags/norebalance", StringComparison.Ordinal))
                _Factory.Network.Tamper("/nodes/pve-node-02/disks/list", disks.Replace(serial, "AUTRE-1", StringComparison.Ordinal));
            return WriteFault.None;
        };

        var job = await PostAsync<JobDto>($"/api/datacenters/{dc.Id}/ceph/osds", new CephOsdBatchRequest
        {
            Disks = [new CephDiskRef { Node = "pve-node-01", DevPath = "/dev/sdd" }, new CephDiskRef { Node = "pve-node-02", DevPath = "/dev/sdc" }]
        });
        var done = await WaitAsync(job.Id);
        var audit = await GetAsync<AuditPage>($"/api/audit?action={AuditActions.CephOsd}&datacenterId={dc.Id}");
        _Factory.FakePveState.OnWrite = null;
        _Factory.Network.Untamper("/nodes/pve-node-02/disks/list");

        Assert.Multiple(() =>
        {
            Assert.That(done.Steps.Single(s => s.Label == "OSD sur pve-node-02 sdc").State, Is.EqualTo(JobState.Error), Steps(done));
            Assert.That(audit.Items.Where(e => e.Success).Select(e => e.Details), Has.None.Contains("osd-create sdc"));
        });
    }

    /// <summary>The name shown now belongs to another disk: refused at the request, nothing starts.</summary>
    [Test]
    public async Task AddOsds_WhenTheDiskIsNoLongerTheOneShown_ShouldRefuse()
    {
        var dc = await SetUpAsync();

        using var refused = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/ceph/osds", new CephOsdBatchRequest
        {
            Disks = [new CephDiskRef { Node = "pve-node-01", DevPath = "/dev/sdc", Serial = "MONTRE-1" }]
        }, ApiFactory.Json);

        Assert.Multiple(async () =>
        {
            Assert.That(refused.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(await refused.Content.ReadAsStringAsync(), Does.Contain("sdc"));
        });
    }

    [Test]
    public async Task AddOsds_WhenTheDiskListFailsOnceAfterACreation_ShouldRetryAndFinish()
    {
        var dc = await SetUpAsync();
        _Factory.FakePveState.DiskListFailuresAfterOsdCreate = 1;

        var job = await PostAsync<JobDto>($"/api/datacenters/{dc.Id}/ceph/osds", new CephOsdBatchRequest
        {
            Disks = [new CephDiskRef { Node = "pve-node-01", DevPath = "/dev/sdc" }]
        });
        var done = await WaitAsync(job.Id);

        Assert.That(done.State, Is.EqualTo(JobState.Ok), Steps(done));
    }

    [Test]
    public async Task AddOsds_WhenTheFirstCreationFails_ShouldStopWithoutCreatingTheNextOne()
    {
        var dc = await SetUpAsync();
        _Factory.FakePveState.CephCreateOsdFails = true;

        var job = await PostAsync<JobDto>($"/api/datacenters/{dc.Id}/ceph/osds", new CephOsdBatchRequest
        {
            Disks = [new CephDiskRef { Node = "pve-node-01", DevPath = "/dev/sdc" }, new CephDiskRef { Node = "pve-node-02", DevPath = "/dev/sdc" }]
        });
        var done = await WaitAsync(job.Id);
        var overview = await GetAsync<CephOverviewDto>($"/api/datacenters/{dc.Id}/ceph/overview?refresh=true");

        Assert.Multiple(() =>
        {
            Assert.That(done.State, Is.EqualTo(JobState.Warning), Steps(done)); // partial failures: norebalance set then removed (steps OK)
            Assert.That(done.Steps[1].State, Is.EqualTo(JobState.Error));
            Assert.That(done.Steps[2].State, Is.EqualTo(JobState.Skipped), "le suivant n'est pas lancé");
            Assert.That(done.Steps[^1].State, Is.EqualTo(JobState.Ok), "norebalance retiré quand même");
            Assert.That(overview.Osds.Total, Is.EqualTo(12));
            Assert.That(overview.Flags.Select(f => f.Name), Has.No.Member("norebalance"));
        });
    }

    [Test]
    public async Task AddOsds_WhenAPathIsEmpty_ShouldNameTheMissingFieldBeforeAnyDiskCheck()
    {
        var dc = await SetUpAsync();

        var response = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/ceph/osds",
            new CephOsdBatchRequest { Disks = [new CephDiskRef { Node = "pve-node-01", DevPath = "" }] }, ApiFactory.Json);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(body?.Error?.Message, Does.StartWith("Le champ").And.Contain("devPath").And.Contain("obligatoire").And.Not.Contain("libre"));
        });
    }

    [Test]
    public async Task AddOsds_WhenCephIsPausedOrTheDiskIsNotFree_ShouldRefuseAndLaunchNothing()
    {
        var dc = await SetUpAsync(o => o with { CephFlags = ["noout"] });

        var paused = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/ceph/osds",
            new CephOsdBatchRequest { Disks = [new CephDiskRef { Node = "pve-node-01", DevPath = "/dev/sdc" }] }, ApiFactory.Json);
        var pausedBody = await paused.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json);
        await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/ceph/pause", new CephPauseRequest { Pause = false, RemoveNoout = true }, ApiFactory.Json);
        // Resume: flags removed at the end of the Proxmox task; noout set before wilco is kept without an answer, hence "remove".
        for (var i = 0; i < 100 && (await GetAsync<CephPauseDto>($"/api/datacenters/{dc.Id}/ceph/pause")).Paused; i++)
            await Task.Delay(200);
        var used = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/ceph/osds",
            new CephOsdBatchRequest { Disks = [new CephDiskRef { Node = "pve-node-01", DevPath = "/dev/nvme1n1" }] }, ApiFactory.Json);
        var jobs = (await GetAsync<IReadOnlyList<JobDto>>("/api/jobs")).Where(j => j.DatacenterId == dc.Id);
        var audit = await GetAsync<AuditPage>($"/api/audit?action={AuditActions.CephOsd}&datacenterId={dc.Id}");
        var flags = await GetAsync<AuditPage>($"/api/audit?action={AuditActions.CephFlag}&datacenterId={dc.Id}");

        Assert.Multiple(() =>
        {
            Assert.That(paused.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(pausedBody?.Error?.Message, Does.Contain("Ceph en maintenance (noout)"));
            Assert.That(used.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(jobs, Is.Empty);
            Assert.That(audit.Items.Where(e => !e.Success).Select(e => e.Details),
                Has.Some.Contains("Ceph en maintenance (noout)").And.Some.Contains("/dev/nvme1n1"), "refus tracés, avec les disques demandés");
        });
    }

    private async Task<DatacenterDto> SetUpAsync(Func<FakePveOptions, FakePveOptions>? variant = null)
    {
        _Factory = await _Hosts.GetAsync(settings: new Dictionary<string, string> { ["Wilco:SimulatedNodeShell"] = "true" });
        await _Factory.InitializeFakePveAsync(o =>
        {
            var healthy = o with { CephRecovery = TimeSpan.Zero, CephFlags = [], CephSpareDisks = true };
            return variant is null ? healthy : variant(healthy);
        }, seed: 1);
        _Client = _Factory.CreateClient();
        var saved = await _Client.PutAsJsonAsync($"/api/settings/{MaintenanceSettings.PollSeconds.Key}", new SettingUpdateRequest { Value = "1" });
        Assert.That(saved.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        Assert.That((await _Client.PostAsync("/api/node-ssh/key", null)).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        foreach (var node in new[] { "pve-node-01", "pve-node-02", "pve-node-03" })
            Assert.That((await PostAsync<NodeSshTestDto>($"/api/node-ssh/test/{dc.Id}/{node}", new { })).Success, Is.True, node);
        return dc;
    }

    private static string Steps(JobDto job) => string.Join(" ; ", job.Steps.Select(s => $"{s.Label} : {s.State} {s.Message}"));

    private Task<JobDto> WaitAsync(string id) => _Client.WaitJobAsync(id, 90, j => j.IsFinished || j.Phases.Any(p => p.AwaitingDecision));

    private Task<T> GetAsync<T>(string url) => _Client.GetDataAsync<T>(url);

    private Task<T> PostAsync<T>(string url, object body) => _Client.PostDataAsync<T>(url, body);
}
