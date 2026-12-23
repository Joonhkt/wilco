using System.Net;
using System.Net.Http.Json;
using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Wilco.FakePve;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     First-level Ceph troubleshooting (No. 32·61) against the fake Proxmox: osd.4 of pve-node-02 started before the quorum then
///     blocked by systemd. The cause is read by the SSH key ("ceph-diag"), "Unblock and restart" does
///     reset-failed then restart (armed, audited) and follows the rebuild until HEALTH_OK; a monitor out of quorum is restarted; a missing
///     disk is not offered for unblocking; "Restart the OSD" first lifts the block and returns the cause instead of "exit code 1".
/// </summary>
[TestFixture]
public sealed class CephRescueIntegrationTests
{
    private readonly SharedApiHosts _Hosts = new();
    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;

    [TearDown]
    public void TearDown() => _Client.Dispose();

    [OneTimeTearDown]
    public async Task OneTimeTearDown() => await _Hosts.DisposeAsync();

    [Test]
    public async Task Failures_WhenAnOsdIsBlockedBySystemd_ShouldGiveItsCauseAndAllowTheFix()
    {
        var dc = await SetUpAsync();
        _Factory.FakePveState.FailCephOsd(4);

        var failures = await GetAsync<CephFailuresDto>($"/api/datacenters/{dc.Id}/ceph/failures");

        var osd = failures.Items.Single();
        Assert.Multiple(() =>
        {
            Assert.That((osd.Service, osd.Kind, osd.Node), Is.EqualTo(("osd.4", "osd", "pve-node-02")));
            Assert.That(osd.Cause, Is.EqualTo(CephFailureCause.SystemdBlocked));
            Assert.That(osd.BeforeQuorum, Is.True);
            Assert.That(osd.Diagnosed && osd.CanFix, Is.True);
            Assert.That(osd.State, Is.EqualTo("failed (start-limit-hit)"));
            Assert.That(osd.Journal, Has.Some.Contain("failed to fetch mon config").And.Some.Contain("Start request repeated too quickly"));
            Assert.That(_Factory.FakePveState.CephRescues, Is.Empty, "lecture seule : rien n'est lancé");
        });
    }

    [Test]
    public async Task Unblock_WhenAnOsdIsBlocked_ShouldResetRestartItFollowTheRebuildAndAuditIt()
    {
        var dc = await SetUpAsync();
        _Factory.FakePveState.FailCephOsd(4);

        var job = await PostAsync<JobDto>($"/api/datacenters/{dc.Id}/ceph/services/osd.4/unblock", new { });
        var done = await WaitAsync(job.Id);
        var after = await GetAsync<CephOverviewDto>($"/api/datacenters/{dc.Id}/ceph/overview?refresh=true");
        var audit = await GetAsync<AuditPage>($"/api/audit?action={AuditActions.CephOsd}&datacenterId={dc.Id}&pageSize=100");

        Assert.Multiple(() =>
        {
            Assert.That(done.State, Is.EqualTo(JobState.Ok), Steps(done));
            Assert.That(done.Title, Is.EqualTo("Débloquer osd.4 (pve-node-02)"));
            Assert.That(done.OperationNumber, Does.StartWith("3261"), "Ceph · OSD (docs/numeros.md)");
            Assert.That(done.Steps.Select(s => s.Label), Is.EqualTo(new[]
            {
                "Attendre le quorum des moniteurs", "Débloquer et relancer osd.4", "Suivre la reconstruction jusqu'à HEALTH_OK"
            }));
            Assert.That(done.Steps[^1].Message, Is.EqualTo("Ceph est revenu en HEALTH_OK."), "suivi jusqu'à HEALTH_OK");
            Assert.That(_Factory.FakePveState.CephRescues, Is.EqualTo(new[] { "pve-node-02/ceph-unblock osd.4" }));
            Assert.That(after.Hosts.SelectMany(h => h.Osds).Single(o => o.Id == 4).Up, Is.True);
            Assert.That(audit.Items.Where(e => e.Success).Select(e => e.Details), Has.Some.Contain("ceph-unblock osd.4"), "armé et audité");
            Assert.That(audit.Items.Select(e => e.OperationNumber).Distinct().Single(), Is.EqualTo(done.OperationNumber));
        });
    }

    [Test]
    public async Task Unblock_WhenTheQuorumIsMissing_ShouldWaitThenSayItAndSendNothing()
    {
        var dc = await SetUpAsync();
        await PutSettingAsync(CephSettings.QuorumWaitSeconds.Key, "5");
        _Factory.FakePveState.FailCephOsd(4);
        _Factory.FakePveState.SetCephMonitorOut("pve-node-02");
        _Factory.FakePveState.SetCephMonitorOut("pve-node-03");

        var job = await PostAsync<JobDto>($"/api/datacenters/{dc.Id}/ceph/services/osd.4/unblock", new { });
        var done = await WaitAsync(job.Id);

        Assert.Multiple(() =>
        {
            Assert.That(done.State, Is.EqualTo(JobState.Error), Steps(done));
            Assert.That(done.Steps[0].Message, Does.Contain("quorum").And.Contain("1 moniteurs sur 3").And.Contain("mon.pve-node-02"));
            Assert.That(_Factory.FakePveState.CephRescues, Is.Empty, "rien n'est parti avant le quorum");
        });
    }

    [Test]
    public async Task Unblock_WhenAMonitorIsOutOfQuorum_ShouldRestartItThenTheOsdCanBeUnblocked()
    {
        var dc = await SetUpAsync();
        _Factory.FakePveState.FailCephOsd(4);
        _Factory.FakePveState.SetCephMonitorOut("pve-node-03");
        var failures = await GetAsync<CephFailuresDto>($"/api/datacenters/{dc.Id}/ceph/failures");

        var monitor = await WaitAsync((await PostAsync<JobDto>($"/api/datacenters/{dc.Id}/ceph/services/mon.pve-node-03/unblock", new { })).Id);
        var osd = await WaitAsync((await PostAsync<JobDto>($"/api/datacenters/{dc.Id}/ceph/services/osd.4/unblock", new { })).Id);

        Assert.Multiple(() =>
        {
            Assert.That(failures.Items.Select(i => i.Service), Is.EqualTo(new[] { "mon.pve-node-03", "osd.4" }));
            Assert.That(failures.Items[0], Has.Property(nameof(CephFailureDto.CanFix)).True.And.Property(nameof(CephFailureDto.Cause)).EqualTo(CephFailureCause.Other));
            Assert.That(monitor.State, Is.EqualTo(JobState.Warning), Steps(monitor));
            Assert.That(monitor.Title, Is.EqualTo("Relancer mon.pve-node-03 (pve-node-03)"));
            Assert.That(monitor.Steps.Select(s => s.Label), Is.EqualTo(new[] { "Relancer mon.pve-node-03", "Suivre la reconstruction jusqu'à HEALTH_OK" }));
            Assert.That(monitor.Steps[^1].Message, Does.Contain("toujours arrêtés : osd.4"), "osd.4 attend encore : pas d'attente vaine de HEALTH_OK");
            Assert.That(osd.State, Is.EqualTo(JobState.Ok), Steps(osd));
            Assert.That(_Factory.FakePveState.CephRescues, Is.EqualTo(new[] { "pve-node-03/ceph-unblock mon.pve-node-03", "pve-node-02/ceph-unblock osd.4" }));
        });
    }

    [Test]
    public async Task Unblock_WhenTheDiskIsMissing_ShouldRefuseWithTheCauseAuditItAndSendNothing()
    {
        var dc = await SetUpAsync();
        _Factory.FakePveState.FailCephOsd(4, FakeCephFailure.DiskMissing);

        var failures = await GetAsync<CephFailuresDto>($"/api/datacenters/{dc.Id}/ceph/failures");
        var response = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/ceph/services/osd.4/unblock", new { }, ApiFactory.Json);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json);
        var audit = await GetAsync<AuditPage>($"/api/audit?action={AuditActions.CephOsd}&datacenterId={dc.Id}");

        Assert.Multiple(() =>
        {
            Assert.That(failures.Items.Single(), Has.Property(nameof(CephFailureDto.Cause)).EqualTo(CephFailureCause.DiskMissing).And.Property(nameof(CephFailureDto.CanFix)).False);
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(body?.Error?.Message, Does.Contain("Disque ou volume absent").And.Contain("Un déblocage n'y changerait rien"));
            Assert.That(_Factory.FakePveState.CephRescues, Is.Empty);
            Assert.That(audit.Items.Where(e => !e.Success).Select(e => e.Details), Has.Some.Contain("Disque ou volume absent"), "refus tracé");
        });
    }

    [Test]
    public async Task Unblock_WhenTheServiceIsNotDownOrNotAService_ShouldRefuse()
    {
        var dc = await SetUpAsync();

        var running = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/ceph/services/osd.4/unblock", new { }, ApiFactory.Json);
        var invalid = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/ceph/services/crash.pve1/unblock", new { }, ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(running.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "osd.4 tourne");
            Assert.That(invalid.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(_Factory.FakePveState.CephRescues, Is.Empty);
        });
    }

    [Test]
    public async Task Failures_WhenTheScriptIsTooOld_ShouldSayWhyAndOfferNoFix()
    {
        var dc = await SetUpAsync(scriptVersion: 28);
        _Factory.FakePveState.FailCephOsd(4);

        var failures = await GetAsync<CephFailuresDto>($"/api/datacenters/{dc.Id}/ceph/failures");
        var response = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/ceph/services/osd.4/unblock", new { }, ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(failures.Items.Single(), Has.Property(nameof(CephFailureDto.Diagnosed)).False.And.Property(nameof(CephFailureDto.CanFix)).False);
            Assert.That(failures.Items.Single().Note, Does.Contain("Clé SSH de maintenance pas prête sur pve-node-02"));
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
        });
    }

    [Test]
    public async Task RestartOsd_WhenSystemdBlockedIt_ShouldResetFailedFirstThenRestart()
    {
        var dc = await SetUpAsync();
        _Factory.FakePveState.FailCephOsd(4);

        var done = await WaitAsync((await PostAsync<JobDto>($"/api/datacenters/{dc.Id}/ceph/osds/4/restart", new { })).Id);

        Assert.Multiple(() =>
        {
            Assert.That(done.State, Is.EqualTo(JobState.Ok), Steps(done));
            Assert.That(_Factory.FakePveState.CephRescues, Is.EqualTo(new[] { "pve-node-02/ceph-reset osd.4" }), "reset-failed avant le redémarrage");
            Assert.That(_Factory.FakePveState.CephRestarts, Is.EqualTo(new[] { "pve-node-02/osd.4" }));
        });
    }

    [Test]
    public async Task RestartOsd_WhenTheRestartFails_ShouldGiveTheClassifiedCauseInsteadOfExitCode1()
    {
        var dc = await SetUpAsync();
        _Factory.FakePveState.FailCephOsd(4, FakeCephFailure.DiskMissing);

        var done = await WaitAsync((await PostAsync<JobDto>($"/api/datacenters/{dc.Id}/ceph/osds/4/restart", new { })).Id);

        var restart = done.Steps.Single(s => s.Label == "Redémarrer osd.4");
        Assert.Multiple(() =>
        {
            Assert.That(done.State, Is.Not.EqualTo(JobState.Ok));
            Assert.That(restart.State, Is.EqualTo(JobState.Error), Steps(done));
            Assert.That(restart.Message, Does.StartWith("osd.4 ne redémarre pas : Disque ou volume absent"));
            Assert.That(restart.Message, Does.Not.Contain("exit code 1"));
        });
    }

    // ------------------------------------------------------------------ outils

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
        await ApiFactory.AllowSlowMachineAsync(_Client);
        await PutSettingAsync(MaintenanceSettings.PollSeconds.Key, "1");
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        Assert.That((await _Client.PostAsync("/api/node-ssh/key", null)).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        foreach (var node in new[] { "pve-node-01", "pve-node-02", "pve-node-03" })
            Assert.That((await PostAsync<NodeSshTestDto>($"/api/node-ssh/test/{dc.Id}/{node}", new { })).Success, Is.True, node);
        return dc;
    }

    private async Task PutSettingAsync(string key, string value) =>
        Assert.That((await _Client.PutAsJsonAsync($"/api/settings/{key}", new SettingUpdateRequest { Value = value })).StatusCode, Is.EqualTo(HttpStatusCode.OK));

    private static string Steps(JobDto job) => string.Join(" ; ", job.Steps.Select(s => $"{s.Label} : {s.State} {s.Message}"));

    private Task<JobDto> WaitAsync(string id) => _Client.WaitJobAsync(id, 90);

    private Task<T> GetAsync<T>(string url) => _Client.GetDataAsync<T>(url);

    private Task<T> PostAsync<T>(string url, object body) => _Client.PostDataAsync<T>(url, body);
}
