using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using Entities.Models;
using Entities.Resources;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Backup of a host's configuration, end to end against the fake Proxmox and the fake PBS (SSH key played by them,
///     Wilco:SimulatedNodeShell): copies read in the datacenter's default PBS (group host/&lt;datacenter&gt;-&lt;node&gt;, never those
///     of another cluster that has a node of the same name), "Back up now" exempt from arming and audited, restore placed alongside
///     refused without arming then done once, never on top.
/// </summary>
[TestFixture]
public sealed class HostBackupIntegrationTests
{
    private readonly SharedApiHosts _Hosts = new();
    private const string Node = "pve-node-01";

    /// <summary>Name of the test datacenter: its old group in the PBS (old format, read again) is host/cobalt-pve-node-01.</summary>
    private const string DatacenterName = "Cobalt";

    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;

    [TearDown]
    public void TearDown() => _Client.Dispose();

    [OneTimeTearDown]
    public async Task OneTimeTearDown() => await _Hosts.DisposeAsync();

    [Test]
    public async Task Get_WhenTheNodeHasNightlyCopies_ShouldReadThemFromTheDefaultPbs()
    {
        var dc = await SetUpAsync(withPbs: true);

        var state = await GetAsync<HostBackupDto>(Url(dc.Id));

        Assert.Multiple(() =>
        {
            Assert.That(state.Problem, Is.Null, state.Problem);
            Assert.That(state.ReadError, Is.Null, state.ReadError);
            Assert.That(state.PbsName, Is.EqualTo("PBS Hôtes"));
            Assert.That((state.Datastore, state.Namespace), Is.EqualTo(("backups", "pve-test")), "stockage « pbs » du datacenter");
            Assert.That(state.Copies, Has.Count.EqualTo(14), "les copies du pve-node-01 d'un autre cluster (host/autre-pve-node-01) ne comptent pas");
            Assert.That(state.Copies.Select(c => c.Time), Is.Ordered.Descending);
            Assert.That(state.Nights, Has.Count.EqualTo(14));
            Assert.That(state.Nights.All(n => n.State == HostBackupNightState.Ok), Is.True, "une copie chaque nuit");
            Assert.That((state.Time, state.Keep, state.Nightly), Is.EqualTo(("03:10", 14, true)));
        });
    }

    [Test]
    public async Task Backup_WhenAskedNow_ShouldBeExemptFromArmingAndAuditedOnceWithoutTheSecret()
    {
        var dc = await SetUpAsync(withPbs: true);

        var response = await _Client.PostAsync(Url(dc.Id), null);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<HostBackupDto>>(ApiFactory.Json);
        var audit = await GetAsync<AuditPage>($"/api/audit?action={AuditActions.NodeHostBackup}&datacenterId={dc.Id}");

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), body?.Error?.Message);
            Assert.That(body!.Data!.Copies, Is.Not.Empty);
            Assert.That(audit.Items, Has.Count.EqualTo(1));
            Assert.That(audit.Items[0], Has.Property(nameof(AuditEntryDto.Success)).True.And.Property(nameof(AuditEntryDto.EntityId)).EqualTo(Node));
            Assert.That(audit.Items[0].Details, Does.Contain("PBS Hôtes › backups/pve-test").And.Not.Contain(ApiFactory.FakeSecret));
            Assert.That(audit.Items[0].OperationNumber, Does.StartWith("2331"), "hôte, sauvegarder");
        });
    }

    [Test]
    public async Task Backup_WhenThePruneFails_ShouldSayItBesideTheCopy()
    {
        var dc = await SetUpAsync(withPbs: true);
        var first = await PostAsync<HostBackupDto>(Url(dc.Id));
        _Factory.FakePveState.HostBackupPruneFails = true;

        var second = await PostAsync<HostBackupDto>(Url(dc.Id));

        Assert.Multiple(() =>
        {
            Assert.That(first.PruneError, Is.Null, "purge faite");
            Assert.That(second.PruneError, Does.Contain("pas été purgées").And.Contain("PBS Hôtes"));
            Assert.That(second.Copies, Is.Not.Empty, "la copie est faite");
        });
    }

    [Test]
    public async Task Restore_WithoutArming_ShouldBeRefusedThenPutTheCopyBesideOnceArmed()
    {
        var dc = await SetUpAsync(withPbs: true);
        var copy = (await GetAsync<HostBackupDto>(Url(dc.Id))).Copies[1];
        var request = new HostRestoreRequest { BackupTime = copy.Time.ToUnixTimeSeconds(), Parts = [HostRestorePart.Network, HostRestorePart.Ssh] };

        var locked = await _Client.PostAsJsonAsync(Url(dc.Id) + "/restore", request, ApiFactory.Json);
        var beforeArming = _Factory.FakePveState.HostRestoredFolders(Node);
        await _Client.ArmAsync(dc.Id);
        var restored = await _Client.PostAsJsonAsync(Url(dc.Id) + "/restore", request, ApiFactory.Json);
        var result = (await restored.Content.ReadFromJsonAsync<ApiResponse<HostRestoreResultDto>>(ApiFactory.Json))!;
        var again = await _Client.PostAsJsonAsync(Url(dc.Id) + "/restore", request, ApiFactory.Json);
        var empty = await _Client.PostAsJsonAsync(Url(dc.Id) + "/restore", request with { Parts = [] }, ApiFactory.Json);
        var audit = await GetAsync<AuditPage>($"/api/audit?action={AuditActions.NodeHostRestore}&datacenterId={dc.Id}");

        var folder = "/root/restauration-" + TimeZoneInfo.ConvertTime(copy.Time, TimeZoneInfo.Local).ToString("dd-MM-HHmm", CultureInfo.InvariantCulture);
        Assert.Multiple(() =>
        {
            Assert.That(locked.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "datacenter verrouillé");
            Assert.That(beforeArming, Is.Empty, "rien n'est parti au nœud");
            Assert.That(restored.StatusCode, Is.EqualTo(HttpStatusCode.OK), result.Error?.Message);
            Assert.That(result.Data!.Folder, Is.EqualTo(folder));
            Assert.That(result.Data.Commands, Does.Contain($"diff -r {folder}/etc/network /etc/network"));
            Assert.That(_Factory.FakePveState.HostRestoredFolders(Node), Is.EqualTo(new[] { folder }));
            Assert.That(again.StatusCode, Is.EqualTo(HttpStatusCode.BadGateway), "jamais par-dessus une copie déjà posée");
            Assert.That(empty.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(audit.Items.Select(e => e.Success), Is.EquivalentTo(new[] { true, false }), "succès et échec audités");
            Assert.That(audit.Items.All(e => e.Details?.Contains(ApiFactory.FakeSecret, StringComparison.Ordinal) != true), Is.True);
        });
    }

    [Test]
    public async Task Backup_WhenThePbsIsNotDeclared_ShouldSayWhyAndRunNothing()
    {
        var dc = await SetUpAsync(withPbs: false);

        var state = await GetAsync<HostBackupDto>(Url(dc.Id));
        var backup = await _Client.PostAsync(Url(dc.Id), null);

        Assert.Multiple(() =>
        {
            Assert.That(state.Problem, Is.EqualTo(string.Format(CultureInfo.CurrentCulture, Messages.HostBackup_PbsUnknown, "fake-pbs.test", "pbs")));
            Assert.That(state.Copies, Is.Empty);
            Assert.That(backup.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
        });
    }

    [Test]
    public async Task HostBackup_WhenTheNodeIsUnknown_ShouldAnswerNotFoundNamingItBeforeAnythingIsSent()
    {
        var dc = await SetUpAsync(withPbs: true);
        var url = $"/api/datacenters/{dc.Id}/nodes/ghost-node/host-backup";

        var state = await _Client.GetAsync(url);
        var backup = await _Client.PostAsync(url, null);
        var audit = await GetAsync<AuditPage>($"/api/audit?action={AuditActions.NodeHostBackup}&datacenterId={dc.Id}");

        Assert.Multiple(() =>
        {
            foreach (var response in new[] { state, backup })
                Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NotFound), response.RequestMessage!.RequestUri!.AbsolutePath);
            Assert.That(audit.Items, Is.Empty, "rien n'est lancé pour un nœud inconnu");
        });
        Assert.That(await state.Content.ReadAsStringAsync(), Does.Contain("ghost-node"));
    }

    // ------------------------------------------------------------------------------------------------

    private static string Url(string dcId) => $"/api/datacenters/{dcId}/nodes/{Node}/host-backup";

    /// <summary>Production datacenter (arming required), SSH key created and tried on the node; PBS declared or not.</summary>
    private async Task<DatacenterDto> SetUpAsync(bool withPbs)
    {
        _Factory = await _Hosts.GetAsync(settings: new Dictionary<string, string> { ["Wilco:SimulatedNodeShell"] = "true" });
        await _Factory.InitializeFakePveAsync(o => o with { PbsServer = "fake-pbs.test" },
            o => o with { PbsHostBackups = ["pve-test/cobalt-" + Node, "pve-test/autre-" + Node] });
        _Client = _Factory.CreateClient();
        var created = await _Client.PostAsJsonAsync("/api/datacenters", ApiFactory.FakeDatacenter(DatacenterName));
        var dc = (await created.Content.ReadFromJsonAsync<ApiResponse<DatacenterDto>>(ApiFactory.Json))!.Data!;
        Assert.That((await _Client.PostAsync("/api/node-ssh/key", null)).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        var test = await PostAsync<NodeSshTestDto>($"/api/node-ssh/test/{dc.Id}/{Node}");
        Assert.That(test.Success, Is.True, test.Message);
        if (withPbs)
        {
            var response = await _Client.PostAsJsonAsync("/api/pbs", ApiFactory.FakePbsServer("PBS Hôtes"));
            var body = await response.Content.ReadFromJsonAsync<ApiResponse<DatacenterDto>>(ApiFactory.Json);
            Assert.That(body!.Success, Is.True, body.Error?.Message);
        }

        return dc;
    }

    private Task<T> GetAsync<T>(string url) => _Client.GetDataAsync<T>(url);

    private Task<T> PostAsync<T>(string url) => _Client.PostDataAsync<T>(url);
}
