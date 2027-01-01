using System.Net;
using System.Net.Http.Json;
using Entities.Models;
using Entities.Settings;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Services;
using Wilco.Connecteur.Coffre;
using Wilco.FakePve;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     "Add a storage" against the fake Proxmox: NFS shares listed from a node, NFS added to the whole cluster and checked on each
///     node, PBS with a refused password (added, inaccessible: the job says so), name already taken refused; the password appears nowhere.
/// </summary>
[TestFixture]
public sealed class StorageAddIntegrationTests
{
    private const string Password = "Mot-De-Passe-Secret-42";
    private const string Fingerprint = "a5:3c:17:9e:2b:44:0f:81:6d:c2:97:30:5e:b8:14:aa:6f:02:d9:3b:71:c4:58:e6:0a:9d:23:f1:bc:47:86:15";

    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _Factory = new ApiFactory();
        await _Factory.InitializeFakePveAsync();
        _Client = _Factory.CreateClient();
    }

    [SetUp]
    public async Task SetUp()
    {
        await _Factory.ResetAsync();
        foreach (var (key, value) in new[] { (MaintenanceSettings.PollSeconds.Key, "1"), (StorageSettings.ReachSeconds.Key, "5") })
            Assert.That((await _Client.PutAsJsonAsync($"/api/settings/{key}", new SettingUpdateRequest { Value = value })).StatusCode, Is.EqualTo(HttpStatusCode.OK));
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Client.Dispose();
        await _Factory.DisposeAsync();
    }

    [Test]
    public async Task Add_WhenAnNfsIsReachable_ShouldCreateItForTheWholeClusterAndCheckEachNode()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);

        var exports = await GetAsync<IReadOnlyList<NfsExportDto>>($"/api/datacenters/{dc.Id}/storages/nfs-exports?server=10.0.100.60");
        var job = await PostAsync<JobDto>($"/api/datacenters/{dc.Id}/storages", new StorageAddRequest
        {
            Type = StorageAddType.Nfs, Id = "nfs-new", Server = "10.0.100.60", Export = "/export/vm", Content = ["images", "backup"]
        });
        var done = await WaitAsync(job.Id);
        var audit = await GetAsync<AuditPage>($"/api/audit?action={AuditActions.StorageAdd}&datacenterId={dc.Id}");

        Assert.Multiple(() =>
        {
            Assert.That(exports.Select(e => e.Path), Is.EqualTo(new[] { "/export/backup", "/export/iso", "/export/vm" }));
            Assert.That(done.State, Is.EqualTo(JobState.Ok), Steps(done));
            Assert.That(done.Steps[0].Label, Is.EqualTo("Créer nfs-new"));
            Assert.That(done.Steps.Skip(1).Select(s => s.Label), Has.All.StartWith("Accès depuis "));
            Assert.That(done.Steps, Has.Count.GreaterThan(2));
            Assert.That(_Factory.FakePveState.StorageNodes()["nfs-new"], Is.Null, "tous les nœuds");
            Assert.That(audit.Items.Single() is { Success: true, Details: "NFS 10.0.100.60:/export/vm (vers=auto)" }, Is.True);
        });
    }

    [Test]
    public async Task Add_WhenAddedDisabled_ShouldCreateItWithoutWaitingForAnAccessThatCannotBeActive()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);

        var job = await PostAsync<JobDto>($"/api/datacenters/{dc.Id}/storages", new StorageAddRequest
        {
            Type = StorageAddType.Nfs, Id = "nfs-off", Server = "10.0.100.60", Export = "/export/vm", Content = ["images"], Enabled = false
        });
        var done = await WaitAsync(job.Id);

        Assert.Multiple(() =>
        {
            Assert.That(done.State, Is.EqualTo(JobState.Ok), Steps(done));
            Assert.That(done.Steps.Select(s => s.Label), Is.EqualTo(new[] { "Créer nfs-off" }), "aucun « Accès depuis » : Proxmox ne monte pas un stockage désactivé");
            Assert.That(_Factory.FakePveState.StorageConfigText("nfs-off"), Does.Contain("disable"));
        });
    }

    [Test]
    public async Task Add_WhenThePbsRefusesThePassword_ShouldSayItIsUnreachableAndNeverShowThePassword()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);

        var job = await PostAsync<JobDto>($"/api/datacenters/{dc.Id}/storages", new StorageAddRequest
        {
            Type = StorageAddType.Pbs, Id = "pbs-new", Server = "pbs.exemple.lan", Datastore = "backups", Username = "sauvegarde@pbs",
            Password = FakePveState.RejectedPbsPassword, Fingerprint = Fingerprint
        });
        var done = await WaitAsync(job.Id);
        var config = _Factory.FakePveState.StorageConfigText("pbs-new");

        Assert.Multiple(() =>
        {
            Assert.That(done.State, Is.Not.EqualTo(JobState.Ok), Steps(done));
            Assert.That(done.Steps[0].State, Is.EqualTo(JobState.Ok), "créé");
            Assert.That(done.Steps.Skip(1).Where(s => s.State == JobState.Error).Select(s => s.Message), Has.All.Contains("pbs-new inaccessible depuis"));
            Assert.That(config, Does.Not.Contain(FakePveState.RejectedPbsPassword), "Proxmox range le mot de passe à part");
        });
    }

    [Test]
    public async Task Add_WhenTheNameIsTaken_ShouldRefuseAndAuditWithoutThePassword()
    {
        var test = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        var request = new StorageAddRequest
        {
            Type = StorageAddType.Pbs, Id = "local", Server = "pbs.exemple.lan", Datastore = "backups", Username = "sauvegarde@pbs", Password = Password,
            Fingerprint = Fingerprint
        };

        var taken = await _Client.PostAsJsonAsync($"/api/datacenters/{test.Id}/storages", request, ApiFactory.Json);
        var audit = await GetAsync<AuditPage>($"/api/audit?action={AuditActions.StorageAdd}&datacenterId={test.Id}");

        Assert.Multiple(() =>
        {
            Assert.That(taken.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(audit.Items.Single() is { Success: false, Details: { } details } && details.Contains("existe déjà", StringComparison.Ordinal)
                        && !details.Contains(Password, StringComparison.Ordinal), Is.True);
        });
    }

    [Test]
    public async Task Add_WhenTheProductionDatacenterIsNotArmed_ShouldRefuseBeforeAnyCheckAndAuditTheRefusal()
    {
        var production = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Production);

        var refused = await _Client.PostAsJsonAsync($"/api/datacenters/{production.Id}/storages", new StorageAddRequest
        {
            Type = StorageAddType.Nfs, Id = "local", Server = "10.0.100.60", Export = "/export/vm", Content = ["images"]
        }, ApiFactory.Json);
        var body = await refused.Content.ReadFromJsonAsync<ApiResponse<JobDto>>(ApiFactory.Json);
        var audit = await GetAsync<AuditPage>($"/api/audit?action={AuditActions.StorageAdd}&datacenterId={production.Id}");

        Assert.Multiple(() =>
        {
            Assert.That(refused.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "armement d'abord, avant le nom déjà pris");
            Assert.That(body?.Error?.Code, Is.EqualTo(ApiErrorCodes.DatacenterLocked));
            Assert.That(audit.Items.Select(e => e.Success), Is.EqualTo(new[] { false }), "refus tracé");
        });
    }

    private static string Steps(JobDto job) => string.Join(" ; ", job.Steps.Select(s => $"{s.Label} : {s.State} {s.Message}"));

    private Task<JobDto> WaitAsync(string id) => _Client.WaitJobAsync(id, 60);

    [Test]
    public async Task AddWithKey_WhenProxmoxGeneratesTheKey_ShouldReturnItOnceAndNeverKeepOrAuditIt()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        var request = new StorageAddRequest
        {
            Type = StorageAddType.Pbs, Id = "pbs-crypt", Server = "pbs.exemple.lan", Datastore = "backups", Username = "sauvegarde@pbs", Password = Password,
            Fingerprint = Fingerprint, Encryption = PbsEncryptionMode.Generate
        };

        // A key generated through the ordinary route would be lost: refused.
        var plain = await _Client.PostAsJsonAsync($"/api/datacenters/{dc.Id}/storages", request, ApiFactory.Json);
        var added = await PostAsync<StorageAddResultDto>($"/api/datacenters/{dc.Id}/storages/encrypted", request);
        var done = await WaitAsync(added.Job!.Id);
        var config = _Factory.FakePveState.StorageConfigText("pbs-crypt");
        var audit = await GetAsync<AuditPage>($"/api/audit?action={AuditActions.StorageAdd}&datacenterId={dc.Id}");
        var key = added.EncryptionKey ?? "";
        var data = System.Text.Json.JsonDocument.Parse(key).RootElement.GetProperty("data").GetString()!;

        Assert.Multiple(() =>
        {
            Assert.That(plain.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(done.State, Is.EqualTo(JobState.Ok), Steps(done));
            Assert.That(added.Fingerprint, Is.Not.Null.And.Contains(":"));
            Assert.That(config, Does.Contain(added.Fingerprint!).And.Not.Contain(data), "Proxmox garde l'empreinte, la clé est à part");
            Assert.That(audit.Items.Single() is { Success: true, Details: { } details } && details.Contains("chiffré", StringComparison.Ordinal)
                        && !details.Contains(data, StringComparison.Ordinal), Is.True);
        });
    }

    [Test]
    public async Task AddWithKey_WhenTheAnswerWasLost_ShouldGiveTheSameKeyBackForTheSamePlaceOnlyAndForAShortTime()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        var url = $"/api/datacenters/{dc.Id}/storages/encrypted";
        var request = new StorageAddRequest
        {
            Type = StorageAddType.Pbs, Id = "pbs-crypt", Server = "pbs.exemple.lan", Datastore = "backups", Username = "sauvegarde@pbs", Password = Password,
            Fingerprint = Fingerprint, Encryption = PbsEncryptionMode.Generate
        };

        var first = await PostAsync<StorageAddResultDto>(url, request);
        await WaitAsync(first.Job!.Id);
        var elsewhere = await _Client.PostAsJsonAsync(url, request with { Datastore = "other" }, ApiFactory.Json);
        var again = await PostAsync<StorageAddResultDto>(url, request);
        await WaitAsync(again.Job!.Id);
        // Its time is over: nothing stays in the vault.
        var vault = _Factory.Services.GetRequiredService<ICoffreSecrets>();
        var entry = vault.OfIntegration("Stockages.CleARendre").Single(key => key.Personne!.StartsWith(dc.Id, StringComparison.Ordinal));
        vault.Ecrire(entry, vault.Lire(entry)!.Replace("\"until\":", "\"until\":-", StringComparison.Ordinal));
        _Factory.Services.GetRequiredService<StorageKeptKeys>().ForgetExpired();
        var late = await _Client.PostAsJsonAsync(url, request, ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(first.EncryptionKey, Is.Not.Null.And.Not.Empty);
            Assert.That(elsewhere.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), "another datastore");
            Assert.That(again.EncryptionKey, Is.EqualTo(first.EncryptionKey));
            Assert.That(vault.Lire(entry), Is.Null, "nothing stays in the vault");
            Assert.That(late.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        });
    }

    private Task<T> GetAsync<T>(string url) => _Client.GetDataAsync<T>(url);

    private Task<T> PostAsync<T>(string url, object body) => _Client.PostDataAsync<T>(url, body);
}
