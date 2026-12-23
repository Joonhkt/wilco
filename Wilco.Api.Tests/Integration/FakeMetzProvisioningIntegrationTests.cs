using System.Diagnostics;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Data;
using Wilco.FakePve;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Clients demo end to end when the fake Semaphore targets the fake Metz Proxmox (target configured, as in the demo compose):
///     the wizard deploys a client whose pool and VMs then exist in the fake Proxmox (active page with its VMs, probes in the
///     fake Uptime Kuma, support operations that work on it); destruction deletes VMs and pool; a refusal of the fake Proxmox ends the
///     task in error and leaves the page inactive.
/// </summary>
[TestFixture]
public sealed class FakeMetzProvisioningIntegrationTests
{
    private const string SemaphoreToken = "jeton-semaphore-demo";
    private static readonly Dictionary<string, string?> _DeployValues = new() { ["app_version"] = "1.3.0", ["taille"] = "L" };

    private WebApplication _Services = null!;
    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;
    private DatacenterDto _Metz = null!;
    private IReadOnlyList<ClientOperationDto> _Catalog = [];

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        // The factory first: the fake services plug into its fake Proxmox, created next (looked up on the first call to the fake Semaphore).
        _Factory = new ApiFactory { FakeServices = () => _Services.GetTestServer() };
        _Services = FakeServicesApp.Build(ApiFactory.WithFakeSemaphorePve(new FakeServicesOptions
        {
            SmtpPort = -1, SemaphoreToken = SemaphoreToken, SemaphoreStep = TimeSpan.FromMilliseconds(15)
        }), configure: builder =>
        {
            builder.WebHost.UseTestServer();
            _Factory.ConnectFakeSemaphore(builder);
        });
        await _Services.StartAsync();
        await _Factory.InitializeFakeMetzAsync();

        _Client = _Factory.CreateClient();
        _Metz = await SendAsync<DatacenterDto>(HttpMethod.Post, "/api/datacenters", ApiFactory.FakeDatacenter("Metz"));
        await SendAsync<IntegrationDto>(HttpMethod.Put, $"/api/integrations/{IntegrationType.Semaphore}", new IntegrationUpsertRequest
        {
            Enabled = true, Url = "http://fake-services.test/semaphore", Secret = SemaphoreToken, Options = new IntegrationOptions { ProjectId = 1 }
        });
        await SendAsync<IntegrationDto>(HttpMethod.Put, $"/api/integrations/{IntegrationType.UptimeKuma}", new IntegrationUpsertRequest
        {
            Enabled = true, Url = "http://fake-services.test/kuma", Options = new IntegrationOptions { StatusPages = [FakeUptimeKumaState.Slug] }
        });
        await SendAsync<ClientImportResultDto>(HttpMethod.Post, "/api/clients-registry/import", new ClientImportRequest { DatacenterId = _Metz.Id });
        // Connector state is read again on each display: the page shows right away what the fake Semaphore has just created.
        await SendAsync<SettingDto>(HttpMethod.Put, $"/api/settings/{ClientsSettings.StateCacheSeconds.Key}", new SettingUpdateRequest { Value = "0" });

        var proposals = await GetAsync<ClientCatalogProposalsDto>("/api/clients-catalog/proposals");
        _Catalog = await SendAsync<IReadOnlyList<ClientOperationDto>>(HttpMethod.Post, "/api/clients-catalog/import",
            new ClientCatalogImportRequest { Operations = [.. proposals.Proposals.Select(p => p.Operation)] });
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Client.Dispose();
        await _Factory.DisposeAsync();
        await _Services.DisposeAsync();
    }

    [Test]
    public async Task Deploy_WhenSemaphoreTargetsTheFakeMetz_ShouldCreateThePoolAndVmsThatTheFicheAndTheSupportUse()
    {
        var plan = await SendAsync<ClientDeployPlanDto>(HttpMethod.Post, "/api/clients-deploy/plan",
            new ClientDeployRequest { Code = "gamma", Name = "Gamma Conseil", Values = _DeployValues });
        var result = await SendAsync<ClientDeployResultDto>(HttpMethod.Post, "/api/clients-deploy",
            new ClientDeployRequest { Code = "gamma", Name = "Gamma Conseil", Values = _DeployValues, ConfirmCode = "gamma" });
        var deployed = await FollowAsync("gamma", result.Run.Id);
        var log = string.Join("\n", deployed.Output.Select(l => l.Output));

        using var pve = _Factory.CreateFakePveClient();
        var pool = await PveAsync(pve, "pools/gamma");
        var members = pool["members"]!.AsArray().Select(m => m!.AsObject()).ToList();
        var appVm = plan.Vms.Single(v => v.Role == "app");
        var db = plan.Vms.Single(v => v.Role == "db");
        var appVmConfig = await PveAsync(pve, $"nodes/{Node(members, appVm.VmId)}/qemu/{appVm.VmId}/config");
        var dbConfig = await PveAsync(pve, $"nodes/{Node(members, db.VmId)}/qemu/{db.VmId}/config");

        // Dashboard and page: the API inventory is read again after one second (resource cache of the tests).
        var summary = await EventuallyAsync(async () => (await GetAsync<AccueilClientsDto>("/api/clients/accueil")).Clients.SingleOrDefault(c => c.Code == "gamma"),
            c => c is { VmTotal: 2, VmRunning: 2 });
        var fiche = await GetAsync<ClientDetailDto>("/api/clients/gamma");
        var monitors = await GetAsync<ClientMonitorsDto>("/api/clients/gamma/monitors");
        var operations = await GetAsync<ClientOperationsDto>("/api/clients/gamma/operations");

        // Support works on this client: it restarts the application service.
        var restart = await LaunchAsync("gamma", Restart, new ClientOperationLaunchRequest { ConfirmCode = "gamma" });
        var history = await GetAsync<ClientHistoryDto>("/api/clients/gamma/history");

        // The next deployment takes the following range.
        var next = await SendAsync<ClientDeployPlanDto>(HttpMethod.Post, "/api/clients-deploy/plan",
            new ClientDeployRequest { Code = "kappa", Name = "Kappa Services", Values = _DeployValues });

        Assert.Multiple(() =>
        {
            Assert.That(deployed.Run.Status, Is.EqualTo(SemaphoreTaskStatus.Success), log);
            Assert.That(log, Does.Contain($"TASK [Cloner {appVm.Name} depuis tpl-win2022-app]"), "journal des étapes jouées sur le faux Proxmox");
            Assert.That(log, Does.Contain($"cloned from vm with vmid 9100"));
            Assert.That((string?)pool["comment"], Is.EqualTo("Gamma Conseil"), "commentaire du pool = raison sociale");
            Assert.That(members.Select(m => (int)m["vmid"]!), Is.EquivalentTo(plan.Vms.Select(v => v.VmId)), "VMID calculés par l'assistant");
            Assert.That(members.Select(m => (string?)m["status"]), Is.All.EqualTo("running"));
            Assert.That((string?)appVmConfig["tags"], Is.EqualTo("client;gamma;app"));
            Assert.That((string?)dbConfig["tags"], Is.EqualTo("client;gamma;mariadb"));
            Assert.That((string?)appVmConfig["net0"], Does.EndWith($"tag={plan.Vlan}"), "VLAN du client sur net0");
            Assert.That((string?)appVmConfig["scsi0"], Does.StartWith($"ceph-vm:vm-{appVm.VmId}-disk-0"), "clone complet sur ceph-vm");
            Assert.That((string?)appVmConfig["cores"], Is.EqualTo("8"), "taille L : serveur d'application à 8 vCPU");
            Assert.That(summary, Is.Not.Null, "client actif au tableau de bord");
            Assert.That(fiche.Client.Active, Is.True, "fiche activée à la fin du déploiement");
            Assert.That(fiche.Vms.Select(v => v.Role), Is.EquivalentTo(new[] { ClientRules.ApplicationRole, "MariaDB" }), "rôles lus dans les tags");
            Assert.That(operations.Operations.Select(o => o.Operation.Id), Does.Contain(Restart.Id), "opérations de la fiche d'un client déployé");
            Assert.That(monitors.Monitors.Select(m => m.Name), Is.EquivalentTo(new[] { "gamma · app", "gamma · MariaDB" }), "sondes ajoutées");
            Assert.That(restart.Run.Status, Is.EqualTo(SemaphoreTaskStatus.Success), string.Join("\n", restart.Output.Select(l => l.Output)));
            Assert.That(history.Entries.Select(e => e.Title), Does.Contain(restart.Run.Label), "la relance dans l'historique");
            Assert.That(next.Slot, Is.EqualTo(plan.Slot + 1), "tranche suivante");
            Assert.That(next.Vms.Select(v => v.VmId), Is.All.GreaterThan(plan.Vms.Max(v => v.VmId)));
        });
    }

    [Test]
    public async Task Deploy_WhenTheFakeProxmoxRefusesAClone_ShouldEndInErrorAndLeaveTheFicheInactive()
    {
        // A running backup locks the database template: Proxmox refuses the clone (500 "VM 9101 is locked (backup)").
        _Factory.FakePveState.SetLock(9101, "backup");
        ClientRunDetailDto failed;
        try
        {
            var result = await SendAsync<ClientDeployResultDto>(HttpMethod.Post, "/api/clients-deploy",
                new ClientDeployRequest { Code = "theta", Name = "Thêta Industries", Values = _DeployValues, ConfirmCode = "theta" });
            failed = await FollowAsync("theta", result.Run.Id);
        }
        finally
        {
            _Factory.FakePveState.SetLock(9101, null);
        }

        var log = string.Join("\n", failed.Output.Select(l => l.Output));
        var client = (await GetAsync<IReadOnlyList<ClientDto>>("/api/clients-registry")).Single(c => c.Code == "theta");
        var ended = (await AuditAsync(AuditActions.ClientRunEnd)).Single(a => a.EntityId == "theta");
        var registry = _Services.Services.GetRequiredService<FakeMetzRegistry>();

        Assert.Multiple(() =>
        {
            Assert.That(failed.Run.Status, Is.EqualTo(SemaphoreTaskStatus.Error), log);
            Assert.That(log, Does.Contain("fatal: [localhost]: FAILED! => {\"changed\": false, \"msg\": \"Unable to clone vm theta-db-01 from vmid 9101=500 Internal Server Error: VM 9101 is locked (backup)\"}"),
                "ligne fatal du module, avec le refus de Proxmox");
            Assert.That(log, Does.Contain("failed=1"), "PLAY RECAP");
            Assert.That(client is { Active: false, IsDestroyed: false }, Is.True, "fiche laissée inactive");
            Assert.That(ended is { Success: false }, Is.True);
            Assert.That(ended.Details, Does.Contain("fiche laissée inactive"));
            Assert.That(registry.Find("theta"), Is.Null, "client inconnu des autres templates");
        });
    }

    [Test]
    public async Task Destroy_WhenSemaphoreTargetsTheFakeMetz_ShouldRemoveTheVmsThePoolAndTheMonitors()
    {
        var before = await GetAsync<ClientDetailDto>("/api/clients/eole");
        await _Client.ArmAsync(_Metz.Id);
        var run = await SendAsync<ClientRunDto>(HttpMethod.Post, "/api/clients/eole/destroy", new ClientDestroyRequest { ConfirmCode = "eole", Reason = "Fin de contrat" });
        var destroyed = await FollowAsync("eole", run.Id);
        var log = string.Join("\n", destroyed.Output.Select(l => l.Output));

        using var pve = _Factory.CreateFakePveClient();
        var pools = (await PveArrayAsync(pve, "pools")).Select(p => (string?)p!["poolid"]).ToList();
        var vmids = (await PveArrayAsync(pve, "cluster/resources")).Where(r => (string?)r!["type"] == "qemu").Select(r => (int)r!["vmid"]!).ToList();
        var fiche = await GetAsync<ClientDetailDto>("/api/clients/eole");
        var kuma = _Services.Services.GetRequiredService<FakeUptimeKumaState>();
        var registry = _Services.Services.GetRequiredService<FakeMetzRegistry>();

        Assert.Multiple(() =>
        {
            Assert.That(before.Vms, Has.Count.EqualTo(2), "serveur et base avant la destruction");
            Assert.That(destroyed.Run.Status, Is.EqualTo(SemaphoreTaskStatus.Success), log);
            Assert.That(log, Does.Contain("TASK [Supprimer le pool eole]"));
            Assert.That(pools, Does.Not.Contain("eole"), "pool supprimé");
            Assert.That(vmids.Intersect(before.Vms.Select(v => v.VmId)), Is.Empty, "VM supprimées");
            Assert.That(fiche.Client is { IsDestroyed: true, Active: false }, Is.True, "fiche marquée détruite");
            Assert.That(kuma.Monitors.Select(m => m.Name), Has.None.StartsWith("eole"), "sondes retirées");
            Assert.That(registry.Find("eole"), Is.Null);
            Assert.That(pools, Does.Contain("acme"), "les autres clients restent");
        });
    }

    // ------------------------------------------------------------------------------------------- Outils

    /// <summary>"Restart the application service" from the catalog.</summary>
    private ClientOperationDto Restart => _Catalog.First(o => o.TemplateName == "Redémarrer le service de l'application");

    private async Task<ClientRunDetailDto> LaunchAsync(string code, ClientOperationDto operation, ClientOperationLaunchRequest request)
    {
        var run = await SendAsync<ClientRunDto>(HttpMethod.Post, $"/api/clients/{code}/operations/{operation.Id}", request);
        return await FollowAsync(code, run.Id);
    }

    /// <summary>Rereads the task as the page follows it, until its end.</summary>
    private async Task<ClientRunDetailDto> FollowAsync(string code, long runId)
    {
        var watch = Stopwatch.StartNew();
        while (true)
        {
            var detail = await GetAsync<ClientRunDetailDto>($"/api/clients/{code}/runs/{runId}");
            if (detail.Run.IsFinished || watch.Elapsed > TimeSpan.FromSeconds(30))
                return detail;
            await Task.Delay(100);
        }
    }

    private static async Task<T> EventuallyAsync<T>(Func<Task<T>> read, Func<T, bool> done)
    {
        var watch = Stopwatch.StartNew();
        while (true)
        {
            var value = await read();
            if (done(value) || watch.Elapsed > TimeSpan.FromSeconds(10))
                return value;
            await Task.Delay(200);
        }
    }

    private static string Node(IEnumerable<JsonObject> members, int vmid) => (string)members.Single(m => (int)m["vmid"]! == vmid)["node"]!;

    private static async Task<JsonObject> PveAsync(HttpClient pve, string path) => (await PveDataAsync(pve, path)).AsObject();

    private static async Task<JsonArray> PveArrayAsync(HttpClient pve, string path) => (await PveDataAsync(pve, path)).AsArray();

    private static async Task<JsonNode> PveDataAsync(HttpClient pve, string path)
    {
        var body = await pve.GetFromJsonAsync<JsonObject>("api2/json/" + path);
        return body!["data"]!;
    }

    private async Task<IReadOnlyList<AuditEntryDto>> AuditAsync(string action)
    {
        await using var scope = _Factory.Services.CreateAsyncScope();
        var page = await scope.ServiceProvider.GetRequiredService<IAuditRepository>().QueryAsync(new AuditQuery { Action = action, PageSize = 500 }, CancellationToken.None);
        return page.Items;
    }

    private Task<T> GetAsync<T>(string url) => _Client.GetDataAsync<T>(url);

    private async Task<T> SendAsync<T>(HttpMethod method, string url, object? payload)
    {
        using var request = new HttpRequestMessage(method, url) { Content = payload is null ? null : JsonContent.Create(payload, payload.GetType(), options: ApiFactory.Json) };
        var response = await _Client.SendAsync(request);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<T>>(ApiFactory.Json);
        Assert.That(body!.Success, Is.True, $"{method} {url} : {body.Error?.Message}");
        return body.Data!;
    }
}
