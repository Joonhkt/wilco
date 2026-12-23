using System.Net;
using System.Net.Http.Json;
using Entities.Models;

namespace Wilco.Api.Tests.Integration;

/// <summary>"Ceph paused" against the fake Proxmox: pause then resume through PUT /cluster/ceph/flags (followed task, audit), audited refusals.</summary>
[TestFixture]
public sealed class CephPauseIntegrationTests
{
    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _Factory = new ApiFactory();
        await _Factory.InitializeFakePveAsync(o => o with { CephFlags = ["noscrub"], CephRecovery = TimeSpan.Zero });
        _Client = _Factory.CreateClient();
    }

    [SetUp]
    public async Task SetUp()
    {
        await _Factory.ResetAsync();
        // Healthy Ceph, only noscrub set (the demo sets noout): it must stay as is.
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Client.Dispose();
        await _Factory.DisposeAsync();
    }

    [Test]
    public async Task SetPause_WhenTheTaskEnds_ShouldShowTheFlagsOnTheDatacenterCardWithoutWaitingForTheCacheDelay()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        // Card summary already read (kept 30 s by default): without invalidation, it would stay without the pause flags.
        var primed = await CardFlagsAsync(dc.Id);

        await PostAsync(dc.Id, new CephPauseRequest());
        var shown = await WaitCardAsync(dc.Id, flags => flags.Contains("norebalance"));
        await PostAsync(dc.Id, new CephPauseRequest { Pause = false });
        var cleared = await WaitCardAsync(dc.Id, flags => !flags.Contains("norebalance"));

        Assert.Multiple(() =>
        {
            Assert.That(primed, Does.Not.Contain("norebalance"));
            Assert.That(shown, Does.Contain("noout").And.Contain("norebalance"), "la carte montre la pause dès la fin de la tâche");
            Assert.That(cleared, Does.Not.Contain("norebalance"), "et sa reprise");
        });
    }

    [Test]
    public async Task SetPause_WhenPausingThenResuming_ShouldWriteTheFlagsTrackTheTaskAndAudit()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        var before = await GetAsync<CephPauseDto>($"/api/datacenters/{dc.Id}/ceph/pause");

        var paused = await PostAsync(dc.Id, new CephPauseRequest());
        var during = await WaitAsync(dc.Id, p => p.Paused);
        var resumed = await PostAsync(dc.Id, new CephPauseRequest { Pause = false });
        var after = await WaitAsync(dc.Id, p => !p.Paused);
        var audit = await GetAsync<AuditPage>($"/api/audit?action={AuditActions.CephFlag}&datacenterId={dc.Id}");

        Assert.Multiple(() =>
        {
            Assert.That(before is { Installed: true, Paused: false, Blocked: null }, Is.True, before.Error);
            Assert.That(before.Flags.Select(f => f.Name), Is.EqualTo(new[] { "noout", "norebalance", "nobackfill", "norecover" }));
            Assert.That(before.Flags.All(f => f.Description is { Length: > 0 }), Is.True, "descriptions de Proxmox");
            Assert.That(before.OtherFlags, Is.EqualTo(new[] { "noscrub" }));
            Assert.That(paused.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(during.Flags.Where(f => f.Set).Select(f => f.Name), Is.EqualTo(new[] { "noout", "norebalance" }), "pause simple");
            Assert.That(during.AskNoout, Is.False, "noout posé par wilco : retiré sans question à la reprise");
            Assert.That(resumed.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(after.Flags.Any(f => f.Set), Is.False);
            Assert.That(after.OtherFlags, Is.EqualTo(new[] { "noscrub" }), "les autres flags ne bougent pas");
            Assert.That(audit.Items.Where(e => e.Success).Select(e => e.Details),
                Is.EquivalentTo(new[] { "noout = 1, norebalance = 1", "noout = 0, norebalance = 0" }));
        });
    }

    [Test]
    public async Task SetPause_WhenResumed_ShouldClearTheFlagPointsOfTheHealthWithoutWaitingForTheNextCheck()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        await PostAsync(dc.Id, new CephPauseRequest());
        await WaitAsync(dc.Id, p => p.Paused);
        var paused = await GetAsync<HealthReportDto>("/api/health?refresh=true");

        await PostAsync(dc.Id, new CephPauseRequest { Pause = false });
        await WaitAsync(dc.Id, p => !p.Paused);
        var resumed = paused;
        for (var i = 0; i < 100 && resumed.Findings.Any(f => f.Check == "ceph-noout"); i++)
        {
            await Task.Delay(200);
            resumed = await GetAsync<HealthReportDto>("/api/health");
        }

        Assert.Multiple(() =>
        {
            Assert.That(paused.Findings.Select(f => f.Check), Does.Contain("ceph-noout"));
            Assert.That(resumed.Findings.Select(f => f.Check), Does.Not.Contain("ceph-noout"), "fin de la pause : le point disparaît aussitôt");
        });
    }

    [Test]
    public async Task SetPause_WhenTheFlagsTaskEnds_ShouldRefreshTheCachedCephView()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        var cached = await GetAsync<CephOverviewDto>($"/api/datacenters/{dc.Id}/ceph/overview?refresh=false");

        await PostAsync(dc.Id, new CephPauseRequest());
        await WaitAsync(dc.Id, p => p.Paused);
        var deadline = DateTime.UtcNow.AddSeconds(20);
        CephOverviewDto reloaded;
        while (true)
        {
            // Page reloaded: the last kept reading, without rereading.
            reloaded = await GetAsync<CephOverviewDto>($"/api/datacenters/{dc.Id}/ceph/overview?refresh=false");
            if (reloaded.Flags.Any(f => f.Name == "noout") || DateTime.UtcNow > deadline)
                break;
            await Task.Delay(200);
        }

        Assert.Multiple(() =>
        {
            Assert.That(cached.Flags.Select(f => f.Name), Does.Not.Contain("noout"));
            Assert.That(reloaded.Flags.Select(f => f.Name), Does.Contain("noout"), "vue relue à la fin de la tâche");
        });
    }

    [Test]
    public async Task SetPause_WhenThereIsNothingToResume_ShouldRefuseAndAudit()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);

        var response = await PostAsync(dc.Id, new CephPauseRequest { Pause = false });
        var audit = await GetAsync<AuditPage>($"/api/audit?action={AuditActions.CephFlag}&datacenterId={dc.Id}");

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(audit.Items.Select(e => e.Success), Is.EqualTo(new[] { false }), "refus tracé");
        });
    }

    [Test]
    public async Task SetPause_WhenTheProductionDatacenterIsNotArmed_ShouldRefuseWithoutWriting()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client);

        var response = await PostAsync(dc.Id, new CephPauseRequest());
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<OperationResult>>(ApiFactory.Json);
        var state = await GetAsync<CephPauseDto>($"/api/datacenters/{dc.Id}/ceph/pause");

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(body?.Error?.Code, Is.EqualTo(ApiErrorCodes.DatacenterLocked));
            Assert.That(state.Paused, Is.False, "rien n'a été écrit");
        });
    }

    private async Task<IReadOnlyList<string>> CardFlagsAsync(string dcId)
    {
        var cards = await GetAsync<List<DatacenterNodesDto>>("/api/nodes");
        return cards.Single(c => c.Datacenter.Id == dcId).Ceph?.Flags ?? [];
    }

    private async Task<IReadOnlyList<string>> WaitCardAsync(string dcId, Func<IReadOnlyList<string>, bool> done)
    {
        var deadline = DateTime.UtcNow.AddSeconds(8);
        while (true)
        {
            var flags = await CardFlagsAsync(dcId);
            if (done(flags) || DateTime.UtcNow > deadline)
                return flags;
            await Task.Delay(200);
        }
    }

    private Task<HttpResponseMessage> PostAsync(string dcId, CephPauseRequest request) =>
        _Client.PostAsJsonAsync($"/api/datacenters/{dcId}/ceph/pause", request, ApiFactory.Json);

    /// <summary>The "cephsetflags" task writes the flags at its end: reread until the expected state.</summary>
    private async Task<CephPauseDto> WaitAsync(string dcId, Func<CephPauseDto, bool> done)
    {
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (true)
        {
            var state = await GetAsync<CephPauseDto>($"/api/datacenters/{dcId}/ceph/pause");
            if (done(state) || DateTime.UtcNow > deadline)
                return state;
            await Task.Delay(200);
        }
    }

    private Task<T> GetAsync<T>(string url) => _Client.GetDataAsync<T>(url);
}
