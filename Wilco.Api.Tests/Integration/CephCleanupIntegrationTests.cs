using System.Net;
using System.Net.Http.Json;
using Entities.Models;
using Entities.Settings;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     "Make room" (Ceph) and "Take out / Put back" an OSD against the fake Proxmox: diagnosis by the SSH key (RBD trash,
///     monitor database, balancer), job with one step per checked action, audit; refusal of an action no longer offered, of an unarmed datacenter,
///     of an OSD already out.
/// </summary>
[TestFixture]
public sealed class CephCleanupIntegrationTests
{
    private readonly SharedApiHosts _Hosts = new();
    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;

    [TearDown]
    public void TearDown() => _Client.Dispose();

    [OneTimeTearDown]
    public async Task OneTimeTearDown() => await _Hosts.DisposeAsync();

    [Test]
    public async Task Cleanup_WhenGesturesAreChosen_ShouldRunOneStepEachThenRereadCephAndAudit()
    {
        var dc = await SetUpAsync(DatacenterProtection.Test);

        var view = await _Client.GetDataAsync<CephCleanupDto>($"/api/datacenters/{dc.Id}/ceph/cleanup");
        Assert.That(view.Gestures.Select(g => g.Id), Has.Member("trash:ceph-vm"),
            string.Join(" | ", view.Unread.Concat(view.Monitors.Select(m => $"{m.Name}:{m.Node}:{m.Error}:{m.StoreBytes}")).Concat(view.Pools.Select(p => $"{p.Name}:{p.TrashImages}"))));
        var job = await _Client.PostDataAsync<JobDto>($"/api/datacenters/{dc.Id}/ceph/cleanup",
            new CephCleanupRequest { Gestures = ["trash:ceph-vm", "balancer"] });
        var done = await _Client.WaitJobAsync(job.Id, 90, j => j.IsFinished);
        var audit = await _Client.GetDataAsync<AuditPage>($"/api/audit?action={AuditActions.CephCleanup}&datacenterId={dc.Id}");

        Assert.Multiple(() =>
        {
            Assert.That(view.Gestures.Select(g => g.Id), Has.Member("trash:ceph-vm").And.Member("balancer").And.No.Member("trash:ceph-bulk"));
            Assert.That(view.Gestures.Select(g => g.Id), Has.Some.StartsWith("compact:").And.Some.StartsWith("logs:"));
            Assert.That(view.Pools.Single(p => p.Name == "ceph-vm").TrashImages, Is.EqualTo(3));
            Assert.That(view.Monitors.Where(m => m.Error is null).Select(m => m.StoreBytes), Has.All.EqualTo(18L << 30));
            Assert.That(done.State, Is.EqualTo(JobState.Ok), string.Join(" ; ", done.Steps.Select(s => $"{s.Label} : {s.State} {s.Message}")));
            Assert.That(done.Steps, Has.Count.EqualTo(3), "un geste par étape, puis Ceph relu");
            Assert.That(done.Steps[0].Message, Does.Contain("3"));
            Assert.That(_Factory.FakePveState.CephTrash("ceph-vm"), Is.Zero);
            Assert.That(_Factory.FakePveState.CephBalancer, Is.EqualTo(("upmap", true)));
            Assert.That(audit.Items.Where(e => e.Success).Select(e => e.Details), Has.Some.Contains("ceph-vm").And.Some.Contains("upmap"));
        });
    }

    [Test]
    public async Task Cleanup_WhenAGestureIsNoLongerProposed_ShouldRefuseWithoutWritingAndAudit()
    {
        var dc = await SetUpAsync(DatacenterProtection.Test);

        var empty = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/ceph/cleanup", new CephCleanupRequest(), ApiFactory.Json);
        var gone = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/ceph/cleanup", new CephCleanupRequest { Gestures = ["trash:ceph-bulk"] }, ApiFactory.Json);
        var audit = await _Client.GetDataAsync<AuditPage>($"/api/audit?action={AuditActions.CephCleanup}&datacenterId={dc.Id}");

        Assert.Multiple(() =>
        {
            Assert.That(empty.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(gone.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(_Factory.FakePveState.CephTrash("ceph-vm"), Is.EqualTo(3), "rien n'a été vidé");
            Assert.That(audit.Items.Count(e => !e.Success), Is.EqualTo(2), "refus tracés");
        });
    }

    [Test]
    public async Task Cleanup_WhenTheProductionDatacenterIsNotArmed_ShouldRefuseWithoutWriting()
    {
        var dc = await SetUpAsync(DatacenterProtection.Production);

        var response = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/ceph/cleanup", new CephCleanupRequest { Gestures = ["trash:ceph-vm"] }, ApiFactory.Json);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(body?.Error?.Code, Is.EqualTo(ApiErrorCodes.DatacenterLocked));
            Assert.That(_Factory.FakePveState.CephTrash("ceph-vm"), Is.EqualTo(3));
        });
    }

    [Test]
    public async Task OsdOutThenIn_WhenThePoolsKeepTheirMinSize_ShouldTakeItOutThenBackAndRefuseASecondOut()
    {
        var dc = await SetUpAsync(DatacenterProtection.Test);

        var info = await _Client.GetDataAsync<CephOsdActionInfoDto>($"/api/datacenters/{dc.Id}/ceph/osds/0");
        var outJob = await _Client.PostDataAsync<JobDto>($"/api/datacenters/{dc.Id}/ceph/osds/0/out", new { });
        var outDone = await _Client.WaitJobAsync(outJob.Id, 90, j => j.IsFinished);
        var after = await _Client.GetDataAsync<CephOverviewDto>($"/api/datacenters/{dc.Id}/ceph/overview?refresh=true");
        var again = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/ceph/osds/0/out", new { }, ApiFactory.Json);
        var againBody = await again.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json);
        var inJob = await _Client.PostDataAsync<JobDto>($"/api/datacenters/{dc.Id}/ceph/osds/0/in", new { });
        var inDone = await _Client.WaitJobAsync(inJob.Id, 90, j => j.IsFinished);
        var back = await _Client.GetDataAsync<CephOverviewDto>($"/api/datacenters/{dc.Id}/ceph/overview?refresh=true");
        var audit = await _Client.GetDataAsync<AuditPage>($"/api/audit?action={AuditActions.CephOsd}&datacenterId={dc.Id}");

        Assert.Multiple(() =>
        {
            Assert.That(info.OutReasons, Is.Empty);
            Assert.That(info.InReasons, Is.Not.Empty, "déjà dans le cluster");
            Assert.That(outDone.State, Is.EqualTo(JobState.Ok));
            Assert.That(after.Hosts.SelectMany(h => h.Osds).Single(o => o.Id == 0).In, Is.False);
            Assert.That(again.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(againBody?.Error?.Message, Does.Contain("Déjà sorti"));
            Assert.That(inDone.State, Is.EqualTo(JobState.Ok));
            Assert.That(back.Hosts.SelectMany(h => h.Osds).Single(o => o.Id == 0).In, Is.True);
            Assert.That(audit.Items.Where(e => e.Success).Select(e => e.Details), Has.Some.Contains("Sortie").And.Some.Contains("Remise"));
            Assert.That(audit.Items.Where(e => !e.Success).Select(e => e.Details), Has.Some.Contains("Déjà sorti"), "refus audité");
        });
    }

    private async Task<DatacenterDto> SetUpAsync(DatacenterProtection protection)
    {
        _Factory = await _Hosts.GetAsync(settings: new Dictionary<string, string> { ["Wilco:SimulatedNodeShell"] = "true" });
        await _Factory.InitializeFakePveAsync(o => o with { CephRecovery = TimeSpan.Zero, CephFlags = [] }, seed: 1);
        _Client = _Factory.CreateClient();
        var saved = await _Client.PutAsJsonAsync($"/api/settings/{MaintenanceSettings.PollSeconds.Key}", new SettingUpdateRequest { Value = "1" });
        Assert.That(saved.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, protection);
        Assert.That((await _Client.PostAsync("/api/node-ssh/key", null)).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        foreach (var node in new[] { "pve-node-01", "pve-node-02", "pve-node-03" })
            Assert.That((await _Client.PostDataAsync<NodeSshTestDto>($"/api/node-ssh/test/{dc.Id}/{node}", new { })).Success, Is.True, node);
        return dc;
    }
}
