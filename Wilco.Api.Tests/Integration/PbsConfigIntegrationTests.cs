using System.Net;
using System.Net.Http.Json;
using Entities.Models;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Jobs and Datastores tabs of a PBS against the fake PBS 4: sync job created, modified and deleted; disk
///     formatted only if it is free and its name retyped; refusals and successes audited.
/// </summary>
[TestFixture]
[Category("Integration")]
public sealed class PbsConfigIntegrationTests
{
    private readonly SharedApiHosts _Hosts = new();

    [OneTimeTearDown]
    public async Task OneTimeTearDown() => await _Hosts.DisposeAsync();

    [Test]
    public async Task Jobs_WhenASyncJobIsCreatedEditedAndDeleted_ShouldFollowInTheConfiguration()
    {
        var factory = await _Hosts.GetAsync();
        await factory.InitializeFakePveAsync();
        using var client = factory.CreateClient();
        var server = await CreatePbsAsync(client);
        await client.ArmPbsAsync(server.Id);
        var request = new PbsJobRequest
        {
            Kind = PbsJobKind.Sync, Id = "sync-lyon", Store = "backups", Schedule = "daily", Remote = "offsite", RemoteStore = "backups", RemoveVanished = true,
            Comment = "Lyon"
        };

        var refused = await client.PostAsJsonAsync($"/api/pbs/{server.Id}/jobs", request, ApiFactory.Json);
        var created = await client.PostAsJsonAsync($"/api/pbs/{server.Id}/jobs", request with { Confirm = "sync-lyon" }, ApiFactory.Json);
        var edited = await client.PostAsJsonAsync($"/api/pbs/{server.Id}/jobs",
            request with { Existing = true, Schedule = "sun 01:00", Comment = "", RateIn = 20 }, ApiFactory.Json);
        var config = await GetConfigAsync(client, server.Id);
        var job = config.Jobs.Single(j => j.Id == "sync-lyon");
        var deleted = await client.PostAsync($"/api/pbs/{server.Id}/jobs/Sync/sync-lyon/delete", null);
        var after = await GetConfigAsync(client, server.Id);
        var audit = (await client.GetFromJsonAsync<ApiResponse<AuditPage>>($"/api/audit?action={AuditActions.PbsJob}&pageSize=50", ApiFactory.Json))!.Data!;

        Assert.Multiple(() =>
        {
            Assert.That(refused.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), "« retirer ce qui a disparu » sans le nom du job");
            Assert.That(created.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(edited.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(job.Schedule, Is.EqualTo("sun 01:00"));
            Assert.That(job.Comment, Is.Null, "note vidée : envoyée dans « delete »");
            Assert.That(job.RateIn, Is.EqualTo(20));
            Assert.That(job.RemoveVanished, Is.True);
            Assert.That(deleted.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(after.Jobs.Any(j => j.Id == "sync-lyon"), Is.False);
            Assert.That(audit.Items.Count(a => !a.Success), Is.EqualTo(1), "le refus est audité");
            Assert.That(audit.Items.Count(a => a.Success), Is.EqualTo(3));
        });
    }

    [Test]
    public async Task CreateDatastore_WhenTheDiskIsFreeAndRetyped_ShouldFormatItOnly()
    {
        var factory = await _Hosts.GetAsync();
        await factory.InitializeFakePveAsync();
        using var client = factory.CreateClient();
        var server = await CreatePbsAsync(client);
        await client.ArmPbsAsync(server.Id);
        var config = await GetConfigAsync(client, server.Id);
        var request = new PbsDatastoreRequest { Name = "paris-archive", Source = PbsDatastoreSource.Disk, Disk = "sdc", Filesystem = "ext4", GcSchedule = "daily" };

        var notRetyped = await client.PostAsJsonAsync($"/api/pbs/{server.Id}/datastores", request, ApiFactory.Json);
        var inUse = await client.PostAsJsonAsync($"/api/pbs/{server.Id}/datastores", request with { Disk = "sdb", Confirm = "sdb" }, ApiFactory.Json);
        var zfs = await client.PostAsJsonAsync($"/api/pbs/{server.Id}/datastores", request with { Disk = "sde", Confirm = "sde" }, ApiFactory.Json);
        var done = await client.PostAsJsonAsync($"/api/pbs/{server.Id}/datastores", request with { Confirm = "sdc" }, ApiFactory.Json);
        var body = (await done.Content.ReadFromJsonAsync<ApiResponse<OperationResult>>(ApiFactory.Json))!;
        JobDto? job = null;
        for (var i = 0; i < 100 && job?.State is not (JobState.Ok or JobState.Warning or JobState.Error); i++)
        {
            await Task.Delay(100);
            job = (await client.GetFromJsonAsync<ApiResponse<JobDto>>($"/api/jobs/{body.Data!.Job!.Id}", ApiFactory.Json))!.Data;
        }

        var after = await GetConfigAsync(client, server.Id);
        var audit = (await client.GetFromJsonAsync<ApiResponse<AuditPage>>($"/api/audit?action={AuditActions.PbsDatastoreCreate}&pageSize=50", ApiFactory.Json))!.Data!;

        Assert.Multiple(() =>
        {
            Assert.That(config.Disks.Single(d => d.Name == "sdb").Datastore, Is.EqualTo("backups"), "le disque d'un datastore est nommé");
            Assert.That(config.Disks.Single(d => d.Name == "sdc").Used, Is.EqualTo("unused"));
            Assert.That(notRetyped.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(inUse.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(zfs.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(job?.State, Is.EqualTo(JobState.Ok), string.Join(" ; ", job?.Steps.Select(s => $"{s.Label} {s.State} {s.Message}") ?? []));
            Assert.That(job!.Steps, Has.Count.EqualTo(2), "formatage puis nettoyage planifié");
            Assert.That(after.Datastores.Single(d => d.Name == "paris-archive").GcSchedule, Is.EqualTo("daily"));
            Assert.That(after.Disks.Single(d => d.Name == "sdc").Datastore, Is.EqualTo("paris-archive"));
            Assert.That(audit.Items.Count(a => !a.Success), Is.EqualTo(3), "chaque refus est audité");
            Assert.That(audit.Items.Where(a => a.Success).Select(a => a.Details), Has.Some.Contains("série WD-WX12A3456789"));
        });
    }

    /// <summary>The name of a disk can move to another one (restart, disk changed): read again just before formatting.</summary>
    [Test]
    public async Task CreateDatastore_WhenAnotherDiskTookTheNameSinceTheRequest_ShouldFormatNothing()
    {
        var factory = await _Hosts.GetAsync();
        await factory.InitializeFakePveAsync();
        using var client = factory.CreateClient();
        var server = await CreatePbsAsync(client);
        await client.ArmPbsAsync(server.Id);
        const string Path = "/nodes/localhost/disks/list";
        var reads = 0;
        factory.Network.Tamper(Path, uri => Interlocked.Increment(ref reads) == 1
            ? null
            : """{"data":[{"name":"sdc","devpath":"/dev/sdc","size":4000787030016,"model":"AUTRE","serial":"AUTRE-1","used":"unused","disk-type":"hdd","status":"passed"}]}""");

        var created = await client.PostDataAsync<OperationResult>($"/api/pbs/{server.Id}/datastores",
            new PbsDatastoreRequest { Name = "paris-archive", Source = PbsDatastoreSource.Disk, Disk = "sdc", Filesystem = "ext4", Confirm = "sdc" });
        var job = await client.WaitJobAsync(created.Job!.Id, 30);
        factory.Network.Untamper(Path);
        var after = await GetConfigAsync(client, server.Id);

        Assert.Multiple(() =>
        {
            Assert.That(job.State, Is.EqualTo(JobState.Error));
            Assert.That(job.Steps[0].Message, Does.Contain("sdc"));
            Assert.That(after.Datastores.Any(d => d.Name == "paris-archive"), Is.False);
            Assert.That(after.Disks.Single(d => d.Name == "sdc").Used, Is.EqualTo("unused"), "rien n'est formaté");
        });
    }

    /// <summary>The name shown now belongs to another disk: refused at the request, nothing is formatted.</summary>
    [Test]
    public async Task CreateDatastore_WhenTheDiskIsNoLongerTheOneShown_ShouldRefuse()
    {
        var factory = await _Hosts.GetAsync();
        await factory.InitializeFakePveAsync();
        using var client = factory.CreateClient();
        var server = await CreatePbsAsync(client);
        await client.ArmPbsAsync(server.Id);

        using var refused = await client.PostAsJsonAsync($"/api/pbs/{server.Id}/datastores", new PbsDatastoreRequest
        {
            Name = "paris-archive", Source = PbsDatastoreSource.Disk, Disk = "sdc", DiskSerial = "MONTRE-1", Filesystem = "ext4", Confirm = "sdc"
        }, ApiFactory.Json);
        var after = await GetConfigAsync(client, server.Id);

        Assert.Multiple(() =>
        {
            Assert.That(refused.IsSuccessStatusCode, Is.False);
            Assert.That(after.Datastores.Any(d => d.Name == "paris-archive"), Is.False);
        });
    }

    [Test]
    public async Task CreateNamespace_WhenUnderAnExistingParent_ShouldAppearInTheDatastore()
    {
        var factory = await _Hosts.GetAsync();
        await factory.InitializeFakePveAsync();
        using var client = factory.CreateClient();
        var server = await CreatePbsAsync(client);
        await client.ArmPbsAsync(server.Id);

        var clients = await client.PostAsJsonAsync($"/api/pbs/{server.Id}/datastores/backups/namespaces", new PbsNamespaceRequest { Name = "clients" }, ApiFactory.Json);
        var lima = await client.PostAsJsonAsync($"/api/pbs/{server.Id}/datastores/backups/namespaces",
            new PbsNamespaceRequest { Parent = "clients", Name = "lima" }, ApiFactory.Json);
        var again = await client.PostAsJsonAsync($"/api/pbs/{server.Id}/datastores/backups/namespaces",
            new PbsNamespaceRequest { Parent = "clients", Name = "lima" }, ApiFactory.Json);
        var overview = (await client.GetFromJsonAsync<ApiResponse<PbsOverviewDto>>($"/api/pbs/{server.Id}/overview?refresh=true", ApiFactory.Json))!.Data!;

        Assert.Multiple(() =>
        {
            Assert.That(clients.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(lima.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(again.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(overview.Datastores.Single(d => d.Name == "backups").Namespaces, Does.Contain("clients/lima"));
        });
    }

    [Test]
    public async Task SyncPair_WhenBothPbsAreArmed_ShouldCreateTheAccountTheRemoteAndTheJobThenReuseTheRemote()
    {
        var factory = await _Hosts.GetAsync();
        await factory.InitializeFakePveAsync();
        using var client = factory.CreateClient();
        var paris = await CreatePbsAsync(client);
        var lyon = await CreatePbsAsync(client, ApiFactory.FakePbsServer("PBS Lyon") with { ApiUrl = "http://fake-pbs2.test:8007" });
        await client.ArmPbsAsync(paris.Id);
        await client.ArmPbsAsync(lyon.Id);
        var request = new PbsSyncPairRequest
        {
            OtherServerId = lyon.Id, Direction = PbsSyncDirection.To, SourceStore = "backups", TargetStore = "archive", JobId = "copie-paris", Schedule = "daily"
        };

        var same = await client.PostAsJsonAsync($"/api/pbs/{paris.Id}/sync-pairs", request with { OtherServerId = paris.Id }, ApiFactory.Json);
        var missing = await client.PostAsJsonAsync($"/api/pbs/{paris.Id}/sync-pairs", request with { SourceStore = "absent" }, ApiFactory.Json);
        var created = await client.PostAsJsonAsync($"/api/pbs/{paris.Id}/sync-pairs", request, ApiFactory.Json);
        var second = await client.PostAsJsonAsync($"/api/pbs/{lyon.Id}/sync-pairs",
            request with { OtherServerId = paris.Id, Direction = PbsSyncDirection.From, JobId = "copie-paris-2" }, ApiFactory.Json);
        var config = await GetConfigAsync(client, lyon.Id);
        var audit = (await client.GetFromJsonAsync<ApiResponse<AuditPage>>($"/api/audit?action={AuditActions.PbsSyncPair}&pageSize=50", ApiFactory.Json))!.Data!;
        var createdBody = await created.Content.ReadAsStringAsync();
        Assert.That(created.StatusCode, Is.EqualTo(HttpStatusCode.OK), createdBody);
        var remote = config.Remotes.Single(r => r.Name == "wilco-pbs-paris");

        Assert.Multiple(() =>
        {
            Assert.That(same.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), "même serveur");
            Assert.That(missing.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), "datastore absent de la source");
            Assert.That(created.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(second.StatusCode, Is.EqualTo(HttpStatusCode.OK), "remote déjà posé : gardé, pas de nouveau jeton");
            Assert.That(remote.Host, Is.EqualTo("fake-pbs.test"));
            Assert.That(remote.AuthId, Does.Match("^wilco-sync@pbs!to-pbs-lyon-[0-9a-f]{8}$"), "jeton propre à la cible");
            Assert.That(config.Jobs.Where(j => j.Remote == "wilco-pbs-paris").Select(j => j.Id), Is.EquivalentTo(new[] { "copie-paris", "copie-paris-2" }));
            Assert.That(config.Jobs.Single(j => j.Id == "copie-paris").RemoteStore, Is.EqualTo("backups"));
            Assert.That(audit.Items.Count(a => !a.Success), Is.EqualTo(2), "les deux refus audités");
            // Account, token, 2 ACLs, remote, job; then 2 ACLs and the job (remote and token kept).
            Assert.That(audit.Items.Count(a => a.Success), Is.EqualTo(9));
            Assert.That(audit.Items.Any(a => (a.Details ?? "").Contains("secret", StringComparison.OrdinalIgnoreCase)), Is.False);
        });
    }

    /// <summary>The code drawn for a PBS arms this one alone: the window asks one for each before it creates the pair.</summary>
    [Test]
    public async Task SyncPair_WhenArmedByCode_ShouldNeedTheCodeOfEachPbs()
    {
        var factory = await _Hosts.GetAsync();
        await factory.InitializeFakePveAsync();
        using var client = factory.CreateClient();
        var paris = await CreatePbsAsync(client, ApiFactory.FakePbsServer(protection: DatacenterProtection.Production));
        var lyon = await CreatePbsAsync(client, ApiFactory.FakePbsServer("PBS Lyon", DatacenterProtection.Production) with { ApiUrl = "http://fake-pbs2.test:8007" });
        var request = new PbsSyncPairRequest { OtherServerId = lyon.Id, Direction = PbsSyncDirection.To, SourceStore = "backups", TargetStore = "archive", JobId = "copie-paris", Schedule = "daily" };
        async Task<(HttpResponseMessage Response, ApiResponse<ArmingStatusDto>? Body)> ArmAsync(string id, ArmingChallengeDto code) =>
            await client.PostArmAsync(ArmingHttp.PbsArming(id), new ArmRequest { ChallengeId = code.ChallengeId, Code = code.Code });

        var code = await client.GetChallengeAsync(ArmingHttp.PbsArming(paris.Id));
        var first = await ArmAsync(paris.Id, code);
        var shared = await ArmAsync(lyon.Id, code);
        var early = await client.PostAsJsonAsync($"/api/pbs/{paris.Id}/sync-pairs", request, ApiFactory.Json);
        var second = await ArmAsync(lyon.Id, await client.GetChallengeAsync(ArmingHttp.PbsArming(lyon.Id)));
        var created = await client.PostAsJsonAsync($"/api/pbs/{paris.Id}/sync-pairs", request, ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(first.Body?.Data?.IsArmed, Is.True);
            Assert.That(shared.Body?.Error?.Code, Is.EqualTo(ApiErrorCodes.ArmingCodeRequired), "same code");
            Assert.That(early.IsSuccessStatusCode, Is.False, "one PBS still locked");
            Assert.That(second.Body?.Data?.IsArmed, Is.True);
            Assert.That(created.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        });
    }

    [Test]
    public async Task SyncRuns_WhenASyncJobHasRun_ShouldListItsRunsWithTheSizeCopied()
    {
        var factory = await _Hosts.GetAsync();
        await factory.InitializeFakePveAsync();
        using var client = factory.CreateClient();
        var server = await CreatePbsAsync(client);

        var body = (await client.GetFromJsonAsync<ApiResponse<IReadOnlyList<PbsSyncRunDto>>>($"/api/pbs/{server.Id}/jobs/sync/s-offsite/runs", ApiFactory.Json))!;

        Assert.That(body.Success, Is.True, body.Error?.Message);
        var runs = body.Data!;
        Assert.Multiple(() =>
        {
            Assert.That(runs, Has.Count.EqualTo(2));
            Assert.That(runs[0].Failed, Is.True, "le plus récent d'abord : l'échec d'il y a 4 jours");
            Assert.That(runs[1].Failed, Is.False);
            Assert.That(runs[1].TransferredBytes, Is.EqualTo((long)(1.5 * 1024 * 1024 * 1024)));
            Assert.That(runs[1].Chunks, Is.EqualTo(300));
        });
    }

    [Test]
    public async Task ReadRemoteFingerprintAsync_WhenHostIsLoopbackOrMetadata_ShouldRefuseWithoutConnecting()
    {
        var factory = await _Hosts.GetAsync();
        await factory.InitializeFakePveAsync();
        using var client = factory.CreateClient();
        var server = await CreatePbsAsync(client);

        foreach (var host in new[] { "127.0.0.1", "localhost", "169.254.169.254" })
        {
            var response = await client.GetAsync($"/api/pbs/{server.Id}/remotes/fingerprint?host={host}&port=8007");
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), host);
        }
    }

    [Test]
    public async Task AddRemote_WhenHostIsLoopbackOrMetadata_ShouldRefuseBeforeSavingIt()
    {
        var factory = await _Hosts.GetAsync();
        await factory.InitializeFakePveAsync();
        using var client = factory.CreateClient();
        var server = await CreatePbsAsync(client);
        await client.ArmPbsAsync(server.Id);

        foreach (var host in new[] { "127.0.0.1", "localhost", "169.254.169.254" })
        {
            var response = await client.PostAsJsonAsync($"/api/pbs/{server.Id}/remotes",
                new PbsRemoteRequest { Name = "r-garde", Host = host, AuthId = "sync@pbs!t", Password = "secret" }, ApiFactory.Json);
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), host);
        }

        Assert.That((await GetConfigAsync(client, server.Id)).Remotes.Any(r => r.Name == "r-garde"), Is.False, "rien n'est enregistré");
    }

    private static async Task<DatacenterDto> CreatePbsAsync(HttpClient client, DatacenterUpsertRequest? request = null)
    {
        var response = await client.PostAsJsonAsync("/api/pbs", request ?? ApiFactory.FakePbsServer());
        var body = (await response.Content.ReadFromJsonAsync<ApiResponse<DatacenterDto>>(ApiFactory.Json))!;
        Assert.That(body.Success, Is.True, body.Error?.Message);
        return body.Data!;
    }

    private static async Task<PbsConfigDto> GetConfigAsync(HttpClient client, string id)
    {
        var body = (await client.GetFromJsonAsync<ApiResponse<PbsConfigDto>>($"/api/pbs/{id}/config", ApiFactory.Json))!;
        Assert.That(body.Success, Is.True, body.Error?.Message);
        return body.Data!;
    }
}
