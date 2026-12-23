using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Entities.Constants;
using Entities.Models;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Integration;

/// <summary>Lab end to end against the fake Proxmox: settings, template, creation, clean state, personal snapshots, deletion.</summary>
[TestFixture]
public sealed class LaboIntegrationTests
{
    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;
    private DatacenterDto _Datacenter = null!;
    private LaboModelDto _Model = null!;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _Factory = new ApiFactory();
        await _Factory.InitializeFakePveAsync();
        _Client = _Factory.CreateClient();
        // Test datacenter: armed by default, like a Lab on an acceptance cluster.
        _Datacenter = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        // No stabilization after the first startup in the tests (the fake Proxmox agent answers as soon as the VM runs).
        await SendAsync<SettingDto>(HttpMethod.Put, "/api/settings/" + global::Entities.Settings.LaboSettings.StabilizationSeconds.Key, new SettingUpdateRequest { Value = "0" });

        await SendAsync<LaboSettingsDto>(HttpMethod.Put, "/api/labo/admin/settings",
            new LaboSettingsDto { DatacenterId = _Datacenter.Id, Pool = "labo", Bridge = "vmbr1", VlanTag = 30 });
        await SendAsync<LaboTemplateDto>(HttpMethod.Post, "/api/labo/admin/templates", new LaboTemplateRequest { VmId = 9002 });
        await SendAsync<LaboTemplateDto>(HttpMethod.Post, "/api/labo/admin/templates", new LaboTemplateRequest { VmId = 9003 });
        _Model = await SendAsync<LaboModelDto>(HttpMethod.Post, "/api/labo/admin/models", new LaboModelRequest
        {
            Name = "Combo client / serveur", Description = "Serveur d'application et poste client",
            Vms = [new LaboModelVm { TemplateVmId = 9002, Role = "Serveur d'application" }, new LaboModelVm { TemplateVmId = 9003, Role = "Poste client" }],
            Profiles = [Profiles.Developpeur, Profiles.SupportClient]
        });
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Client.Dispose();
        await _Factory.DisposeAsync();
    }

    [Test]
    public async Task Templates_WhenAdded_ShouldDescribeCloudbaseInitAndMemory()
    {
        var templates = await GetAsync<IReadOnlyList<LaboTemplateDto>>("/api/labo/admin/templates");

        Assert.Multiple(() =>
        {
            Assert.That(templates.Select(t => t.Name), Is.EqualTo(new[] { "tpl-app-srv", "tpl-app-cli" }));
            Assert.That(templates.All(t => t is { CloudbaseInit: true, Present: true }), Is.True);
            Assert.That(_Model.MemoryMb, Is.EqualTo(6144 + 4096));
        });
    }

    [Test]
    public async Task AddTemplate_WhenVmIsNotATemplate_ShouldRefuse()
    {
        var response = await _Client.PostAsJsonAsync("/api/labo/admin/templates", new LaboTemplateRequest { VmId = 101 });

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
    }

    [Test]
    public async Task Lifecycle_WhenCreatedThenUsed_ShouldCloneSnapshotResetAndDelete()
    {
        var created = await SendAsync<LaboEnvironmentDto>(HttpMethod.Post, "/api/labo/environments",
            new LaboCreateRequest { ModelId = _Model.Id, Name = "test-sso", Days = 10, AppVersion = " 2.3.0 " });
        Assert.That(created.State, Is.EqualTo(LaboState.Creating));
        Assert.That(created.AppVersion, Is.EqualTo("2.3.0"), "version choisie gardée, pour sa pastille de canal");
        await WaitJobAsync(created.JobId!);

        var env = await GetAsync<LaboEnvironmentDto>($"/api/labo/environments/{created.Id}");
        Assert.Multiple(() =>
        {
            Assert.That(env.State, Is.EqualTo(LaboState.Ready), env.LastError);
            Assert.That(env.Vms, Has.Count.EqualTo(2));
            Assert.That(env.Vms.All(v => v.Status == "running"), Is.True);
            Assert.That(env.Vms.Select(v => v.Name), Is.EqualTo(new[] { "te-test-sso-1", "te-test-sso-2" }), "initiales de tester@example.com");
            Assert.That(env.CleanAt, Is.Not.Null);
        });

        // Clone configured for cloudbase-init, in the Lab network, with a clean state.
        var vm = env.Vms[0].VmId;
        var detail = await GetAsync<GuestDetailDto>($"/api/datacenters/{_Datacenter.Id}/guests/{vm}");
        var snapshots = await GetAsync<IReadOnlyList<SnapshotDto>>($"/api/datacenters/{_Datacenter.Id}/guests/{vm}/snapshots");
        Assert.Multiple(() =>
        {
            Assert.That(detail.Summary.Tags, Does.Contain("labo"));
            Assert.That(detail.Networks.Single().Bridge, Is.EqualTo("vmbr1"));
            Assert.That(detail.Networks.Single().VlanTag, Is.EqualTo(30));
            Assert.That(snapshots.Select(s => s.Name), Does.Contain("etat-propre"));
        });

        var credentials = await GetAsync<LaboCredentialsDto>($"/api/labo/environments/{env.Id}/vms/{vm}/credentials");
        var rdp = await GetAsync<string>($"/api/labo/environments/{env.Id}/vms/{vm}/rdp");
        Assert.Multiple(() =>
        {
            Assert.That(credentials.User, Is.EqualTo("Administrateur"));
            Assert.That(credentials.Password, Has.Length.EqualTo(16));
            Assert.That(rdp, Does.StartWith("full address:s:172.21."));
        });

        var withSnapshot = await SendAsync<LaboEnvironmentDto>(HttpMethod.Post, $"/api/labo/environments/{env.Id}/snapshots",
            new LaboSnapshotRequest { Name = "avant-test" });
        await WaitJobAsync(withSnapshot.JobId!);
        var reset = await SendAsync<LaboEnvironmentDto>(HttpMethod.Post, $"/api/labo/environments/{env.Id}/reset", new { });
        await WaitJobAsync(reset.JobId!);
        env = await GetAsync<LaboEnvironmentDto>($"/api/labo/environments/{env.Id}");
        Assert.That(env.PersonalSnapshots.Select(s => s.Name), Is.EqualTo(new[] { "avant-test" }));

        var deleting = await SendAsync<LaboEnvironmentDto>(HttpMethod.Delete, $"/api/labo/environments/{env.Id}", null);
        await WaitJobAsync(deleting.JobId!);
        var gone = await _Client.GetAsync($"/api/labo/environments/{env.Id}");
        var guest = await _Client.GetAsync($"/api/datacenters/{_Datacenter.Id}/guests/{vm}");
        Assert.Multiple(() =>
        {
            Assert.That(gone.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(guest.IsSuccessStatusCode, Is.False, "VM supprimée de Proxmox");
        });
    }

    [Test]
    public async Task Create_WhenVersionIsInvalid_ShouldRefuseIt()
    {
        var response = await _Client.PostAsJsonAsync("/api/labo/environments",
            new LaboCreateRequest { ModelId = _Model.Id, Name = "version-bad", Days = 5, AppVersion = "8.0 beta" });

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
    }

    [Test]
    public async Task Create_WhenNameUsedTwice_ShouldRefuseTheSecond()
    {
        var first = await SendAsync<LaboEnvironmentDto>(HttpMethod.Post, "/api/labo/environments",
            new LaboCreateRequest { ModelId = _Model.Id, Name = "doublon", Days = 5 });
        await WaitJobAsync(first.JobId!);

        var second = await _Client.PostAsJsonAsync("/api/labo/environments", new LaboCreateRequest { ModelId = _Model.Id, Name = "doublon", Days = 5 });

        Assert.That(second.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
        var deleting = await SendAsync<LaboEnvironmentDto>(HttpMethod.Delete, $"/api/labo/environments/{first.Id}", null);
        await WaitJobAsync(deleting.JobId!);
    }

    [Test]
    public async Task GetEnvironment_WhenAnotherPersonAsks_ShouldBeNotFound()
    {
        var mine = await SendAsync<LaboEnvironmentDto>(HttpMethod.Post, "/api/labo/environments",
            new LaboCreateRequest { ModelId = _Model.Id, Name = "prive", Days = 5 });
        await WaitJobAsync(mine.JobId!);

        // Another person, Lab profile only, on the same database.
        await using var other = new ApiFactory(roles: UserRoles.WilcoLabo, settings: new Dictionary<string, string>
        {
            ["ConnectionStrings:Wilco"] = _Factory.ConnectionString, ["Authentication:DevUser"] = "autre@example.com"
        });
        using var client = other.CreateClient();
        var response = await client.GetAsync($"/api/labo/environments/{mine.Id}");
        var admin = await client.GetAsync("/api/labo/admin/settings");

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NotFound), "introuvable, sans dire à qui il appartient");
            Assert.That(admin.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "réglages réservés aux admins");
        });
        var deleting = await SendAsync<LaboEnvironmentDto>(HttpMethod.Delete, $"/api/labo/environments/{mine.Id}", null);
        await WaitJobAsync(deleting.JobId!);
    }

    [Test]
    public async Task Schedule_WhenOptionsAreTurnedOnDuringTheDay_ShouldWaitForTheirHour()
    {
        var created = await SendAsync<LaboEnvironmentDto>(HttpMethod.Post, "/api/labo/environments",
            new LaboCreateRequest { ModelId = _Model.Id, Name = "jour-calme", Days = 5, AutoShutdown = false });
        await WaitJobAsync(created.JobId!);
        await SendAsync<LaboEnvironmentDto>(HttpMethod.Put, $"/api/labo/environments/{created.Id}/options",
            new LaboOptionsRequest { AutoShutdown = true, NightlyReset = true });

        // One minute later: neither the night return (2 am has passed, but the option has just been ticked) nor the evening shutdown.
        await _Factory.Services.GetRequiredService<ILaboService>().RunScheduleAsync(DateTimeOffset.Now.AddMinutes(1), CancellationToken.None);

        var env = await GetAsync<LaboEnvironmentDto>($"/api/labo/environments/{created.Id}");
        var jobs = _Factory.Services.GetRequiredService<IJobRunner>().GetRecent();
        Assert.Multiple(() =>
        {
            Assert.That(jobs.Any(j => j.Title.Contains("retour de la nuit de jour-calme", StringComparison.Ordinal)), Is.False);
            Assert.That(env.Vms.All(v => v.Status == "running"), Is.True);
        });

        var deleted = await SendAsync<LaboEnvironmentDto>(HttpMethod.Delete, $"/api/labo/environments/{created.Id}", null);
        await WaitJobAsync(deleted.JobId!);
    }

    [Test]
    public async Task Delete_WhenAVmStoppedAfterTheJobWasPlanned_ShouldStillDeleteTheEnvironment()
    {
        var created = await SendAsync<LaboEnvironmentDto>(HttpMethod.Post, "/api/labo/environments",
            new LaboCreateRequest { ModelId = _Model.Id, Name = "deja-arretee", Days = 5 });
        await WaitJobAsync(created.JobId!);
        await SendAsync<LaboEnvironmentDto>(HttpMethod.Post, $"/api/labo/environments/{created.Id}/power", new LaboPowerRequest { Action = LaboPowerAction.Stop });
        var ids = (await WaitStatusAsync(created.Id, "stopped")).Vms.Select(v => v.VmId).ToHashSet();

        // The deletion job is prepared on an inventory that still sees the VMs running (evening shutdown arrived in the meantime):
        // it plans the forced stop, which Proxmox would refuse (VM already stopped).
        using var fake = _Factory.CreateFakePveClient();
        var resources = JsonNode.Parse(await fake.GetStringAsync("/api2/json/cluster/resources"))!;
        foreach (var item in resources["data"]!.AsArray())
        {
            if (item?["vmid"] is { } vmid && ids.Contains(vmid.GetValue<int>()))
                item["status"] = "running";
        }

        _Factory.Network.Tamper("/cluster/resources", resources.ToJsonString());
        try
        {
            _Factory.Services.GetRequiredService<IInventoryService>().Invalidate(_Datacenter.Id);
            var deleting = await SendAsync<LaboEnvironmentDto>(HttpMethod.Delete, $"/api/labo/environments/{created.Id}", null);
            var job = (await _Client.GetFromJsonAsync<ApiResponse<JobDto>>($"/api/jobs/{deleting.JobId}", ApiFactory.Json))!.Data!;

            Assert.That(job.Steps.Select(s => s.Label), Has.Some.StartsWith("Arrêter "), "arrêt prévu : l'inventaire voyait la VM en marche");
            await WaitJobAsync(deleting.JobId!);
        }
        finally
        {
            _Factory.Network.Untamper("/cluster/resources");
        }

        var gone = await _Client.GetAsync($"/api/labo/environments/{created.Id}");
        Assert.That(gone.StatusCode, Is.EqualTo(HttpStatusCode.NotFound), "environnement supprimé, VM comprises");
    }

    private async Task<LaboEnvironmentDto> WaitStatusAsync(string id, string status)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (DateTime.UtcNow < deadline)
        {
            var env = await GetAsync<LaboEnvironmentDto>($"/api/labo/environments/{id}");
            if (env.Vms.Count > 0 && env.Vms.All(v => v.Status == status))
                return env;
            await Task.Delay(100);
        }

        Assert.Fail($"VM de {id} pas « {status} » à temps");
        return null!;
    }

    private async Task WaitJobAsync(string id)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (DateTime.UtcNow < deadline)
        {
            var job = (await _Client.GetFromJsonAsync<ApiResponse<JobDto>>($"/api/jobs/{id}", ApiFactory.Json))!.Data!;
            if (job.IsFinished)
            {
                Assert.That(job.State, Is.EqualTo(JobState.Ok), string.Join(" | ", job.Steps.Where(s => s.Message is not null).Select(s => s.Label + " : " + s.Message)));
                return;
            }

            await Task.Delay(100);
        }

        Assert.Fail($"Job {id} non terminé à temps");
    }

    private Task<T> GetAsync<T>(string url) => _Client.GetDataAsync<T>(url);

    [Test]
    public async Task Settings_WhenTheTokenCannotSeeTheExistingPool_ShouldTakeItAsExistingAndSave()
    {
        // Token without Pool.Audit: GET /pools/labo refused (403), creation answers "already exists": pool considered existing.
        await using var factory = new ApiFactory();
        await factory.InitializeFakePveAsync(o => o with { DeniedPrivileges = ["Pool.Audit"] });
        using var client = factory.CreateClient();
        var dc = await ApiFactory.CreateDatacenterAsync(client, DatacenterProtection.Test);

        using var response = await client.PutAsJsonAsync("/api/labo/admin/settings",
            new LaboSettingsDto { DatacenterId = dc.Id, Pool = "labo", Bridge = "vmbr1" });
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<LaboSettingsDto>>(ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(body?.Success, Is.True, body?.Error?.Message);
            Assert.That(body!.Data!.Pool, Is.EqualTo("labo"));
        });
    }

    private async Task<T> SendAsync<T>(HttpMethod method, string url, object? payload)
    {
        using var request = new HttpRequestMessage(method, url) { Content = payload is null ? null : JsonContent.Create(payload) };
        var response = await _Client.SendAsync(request);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<T>>(ApiFactory.Json);
        Assert.That(body!.Success, Is.True, body.Error?.Message);
        return body.Data!;
    }
}
