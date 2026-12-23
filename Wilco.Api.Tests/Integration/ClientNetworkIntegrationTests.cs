using System.Net;
using System.Net.Http.Json;
using Entities.Models;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Data;
using Wilco.FakePve;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Client network through OpenTofu end to end: client number proposed from the VLANs of the fake Metz Proxmox, plan started by the
///     fake Semaphore (awaiting confirmation) or the fake Terrakube (awaiting approval), reread by wilco, applied, traced; a plan that
///     destroys is rejected; without arming, nothing is started.
/// </summary>
[TestFixture]
public sealed class ClientNetworkIntegrationTests
{
    private const string ServicesUrl = "http://fake-services.test";
    private const string Token = "jeton-terrakube-de-test";
    private const string SemaphoreToken = "jeton-semaphore-de-test";
    private WebApplication _Services = null!;
    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;
    private DatacenterDto _Metz = null!;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _Services = FakeServicesApp.Build(new FakeServicesOptions
        {
            SmtpPort = -1, TerrakubeToken = Token, SemaphoreToken = SemaphoreToken, SemaphoreStep = TimeSpan.FromMilliseconds(20)
        }, configure: builder => builder.WebHost.UseTestServer());
        await _Services.StartAsync();
        _Factory = new ApiFactory
        {
            FakeServices = () => _Services.GetTestServer(),
            SavedSettings = new Dictionary<string, string>
            {
                [global::Entities.Settings.ClientsSettings.RunWatchSeconds.Key] = "2",
                [global::Entities.Settings.ClientsSettings.NetworkModuleRepository.Key] = "https://git.example.com/infra/reseau-client.git"
            }
        };
        await _Factory.InitializeFakeMetzAsync(o => o with { ClientVlans = true });
        _Client = _Factory.CreateClient();
        _Metz = await _Client.PostDataAsync<DatacenterDto>("/api/datacenters", ApiFactory.FakeDatacenter("Metz"));
        foreach (var (type, request) in new[]
                 {
                     (IntegrationType.Terrakube, new IntegrationUpsertRequest { Enabled = true, Url = ServicesUrl + "/terrakube", Secret = Token }),
                     (IntegrationType.Semaphore, new IntegrationUpsertRequest
                     {
                         Enabled = true, Url = ServicesUrl + "/semaphore", Secret = SemaphoreToken, Options = new IntegrationOptions { ProjectId = 1 }
                     })
                 })
        {
            var saved = await _Client.PutAsJsonAsync($"/api/integrations/{type}", request, ApiFactory.Json);
            Assert.That(saved.IsSuccessStatusCode, Is.True, await saved.Content.ReadAsStringAsync());
        }
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Client.Dispose();
        await _Factory.DisposeAsync();
        await _Services.DisposeAsync();
    }

    // The other tests take client numbers (register, Terrakube state): the next free one is at least 13 (Metz holds numbers 10 to 12).
    [Test]
    public async Task Setup_WhenMetzHasClientsTenToTwelve_ShouldProposeTheNextFreeCcAndBothLaunchers()
    {
        var setup = await _Client.GetDataAsync<ClientNetworkDeploySetupDto>("/api/clients-network/setup");
        var plan = await _Client.PostDataAsync<ClientNetworkDeployPlanDto>("/api/clients-network/plan", Request("alu", null));
        var taken = await _Client.PostDataAsync<ClientNetworkDeployPlanDto>("/api/clients-network/plan", Request("alu", 10));

        Assert.Multiple(() =>
        {
            Assert.That(setup is { NextFreeCc: >= 13, Error: null }, Is.True, setup.Error);
            Assert.That(setup.Launchers.Select(l => (l.Launcher, l.Ready)), Is.EqualTo(new[] { (OpenTofuLauncher.Semaphore, true), (OpenTofuLauncher.Terrakube, true) }),
                string.Join(" | ", setup.Launchers.Select(l => l.Problem)));
            Assert.That(plan.Cc == setup.NextFreeCc && plan.Pool == $"cl-{plan.Cc}" && plan.CanDeploy, Is.True, string.Join(" | ", plan.Collisions));
            Assert.That(taken.Collisions, Has.Some.Contains("ACME"), "n° 10 déjà pris par un client détecté");
        });
    }

    [Test]
    public async Task Deploy_WhenTheDatacenterIsNotArmed_ShouldLaunchNothingAndAuditTheRefusal()
    {
        using (await _Client.DeleteAsync(ArmingHttp.DatacenterArming(_Metz.Id))) { }
        var refused = await _Client.PostAsJsonAsync("/api/clients-network", Request("nonarme", 20) with { ConfirmCode = "nonarme-20" }, ApiFactory.Json);

        var audit = await AuditAsync(AuditActions.ClientNetworkDeploy, "nonarme");
        Assert.Multiple(() =>
        {
            Assert.That(refused.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(audit.Select(a => a.Success), Is.EqualTo(new[] { false }), "refus tracé");
            Assert.That(_Services.Services.GetRequiredService<FakeTerrakubeState>().Launched().Any(j => j.Workspace == "cl-20"), Is.False);
        });
    }

    [Test]
    public async Task Deploy_WhenTheTerrakubePlanWouldDestroy_ShouldRejectItRemoveTheSheetAndAudit()
    {
        // cl-13 keeps a VM that the network module does not describe: the plan would destroy it.
        var job = await DeployAsync(Request("lone", 13) with { Launcher = OpenTofuLauncher.Terrakube, ConfirmCode = "lone-13" });

        var refused = await AuditAsync(AuditActions.ClientNetworkPlanRefused, "lone");
        var registry = await _Client.GetDataAsync<IReadOnlyList<ClientDto>>("/api/clients-registry");
        Assert.Multiple(() =>
        {
            Assert.That(job.State, Is.EqualTo(JobState.Error));
            Assert.That(job.Steps[0].Message, Does.Contain("proxmox_virtual_environment_vm.db"));
            Assert.That(_Services.Services.GetRequiredService<FakeTerrakubeState>().Launched().Last(j => j.Workspace == "cl-13").Status, Is.EqualTo("rejected"));
            Assert.That(refused.Select(a => a.Success), Is.EqualTo(new[] { false }));
            Assert.That(registry.Any(c => c.Code == "lone"), Is.False, "rien appliqué : la fiche est retirée");
        });
    }

    [Test]
    public async Task Deploy_WhenLaunchedBySemaphore_ShouldConfirmTheReviewedPlanAndKeepTheSheet()
    {
        var job = await DeployAsync(Request("sema", 14) with { ConfirmCode = "sema-14" });

        var sheet = (await _Client.GetDataAsync<IReadOnlyList<ClientDto>>("/api/clients-registry")).Single(c => c.Code == "sema");
        var applied = await AuditAsync(AuditActions.ClientNetworkDeploy, "sema");
        Assert.Multiple(() =>
        {
            Assert.That(job.State, Is.EqualTo(JobState.Ok), string.Join(" | ", job.Steps.Select(s => s.Message)));
            Assert.That(job.Steps[0].Message, Does.Contain("7"), "plan relu : 7 à créer");
            Assert.That(sheet is { Cc: 14, Workspace: "cl-14", Pool: "cl-14", Active: true }, Is.True, "fiche active à la fin (étape Sondes et fiche)");
            Assert.That(applied.Select(a => a.Success), Is.EqualTo(new[] { true }));
        });
    }

    [Test]
    public async Task Deploy_WhenLaunchedByTerrakube_ShouldApproveThePlanAndKeepTheStateInTerrakube()
    {
        var job = await DeployAsync(Request("kube", 15) with { Launcher = OpenTofuLauncher.Terrakube, ConfirmCode = "kube-15" });

        var detected = await _Client.GetDataAsync<DetectedClientsDto>("/api/clients-registry/detected");
        Assert.Multiple(() =>
        {
            Assert.That(job.State, Is.EqualTo(JobState.Ok), string.Join(" | ", job.Steps.Select(s => s.Message)));
            Assert.That(_Services.Services.GetRequiredService<FakeTerrakubeState>().Launched().Last(j => j.Workspace == "cl-15").Status, Is.EqualTo("completed"));
            Assert.That(detected.Clients.Single(c => c.Cc == 15) is { Workspace: "cl-15", RegistryCode: "kube" }, Is.True, "état lu dans Terrakube, fiche reconnue");
        });
    }

    [Test]
    public async Task Deploy_WhenMachinesAndAPackageAreChosen_ShouldInstallByTheManifestCommandThenCreateTheProbes()
    {
        var packages = _Services.Services.GetRequiredService<FakePackagesState>();
        var package = await _Client.PostDataAsync<AppPackageDto>("/api/app-packages",
            new AppPackageRequest { Url = $"{ServicesUrl}/paquets/{FakePackagesState.Windows}", Sha256 = packages.Sha256(FakePackagesState.Windows) });
        var request = Request("envi", 16) with
        {
            ConfirmCode = "envi-16", Machines = global::Entities.Services.ClientMachineRules.Models[0],
            Applications = [new ClientAppChoice { Machine = "cl16-app-01", PackageId = package.Id, Values = new Dictionary<string, string> { ["port_web"] = "9443" } }],
            Monitoring = new ClientMonitoringRequest { Teams = false }
        };
        // The machine that the OpenTofu apply would have created: the pre-installation snapshot finds it by its name.
        _Factory.FakePveState.AddVmForTest("running", "cl16-app-01");

        var job = await DeployAsync(request);

        var semaphore = _Services.Services.GetRequiredService<FakeSemaphoreState>();
        var install = semaphore.LaunchedTaskIds.Select(semaphore.TaskInputs).Single(t => t!.Value.Variables.Contains("package_command", StringComparison.Ordinal))!.Value;
        var variables = System.Text.Json.Nodes.JsonNode.Parse(install.Variables)!;
        await using var db = await _Factory.Services.GetRequiredService<Microsoft.EntityFrameworkCore.IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync();
        var probes = db.Probes.Where(p => p.ClientCode == "envi").Select(p => p.Name).ToList();
        var installed = await AuditAsync(AuditActions.ClientAppInstall, "envi");
        var installStep = job.Steps.Single(s => s.Message?.Contains("installé sur cl16-app-01", StringComparison.Ordinal) == true);
        Assert.Multiple(() =>
        {
            Assert.That(installStep.Message, Does.Contain("avant-install-").And.Contain("retiré"), "snapshot pris avant l'installation, retiré après sa réussite");
            Assert.That(job.State, Is.EqualTo(JobState.Ok), string.Join(" | ", job.Steps.Select(s => s.Message)));
            Assert.That(job.Steps, Has.Count.EqualTo(4), "plan, application, installation, sondes");
            Assert.That(variables["package_command"]!.GetValue<string>(),
                Is.EqualTo("installeur.exe install --version 2.4.1 --port 9443 --db-password {{ package_secrets.db_password }} --host cl16-app-01 --silent"));
            Assert.That(variables["target_address"]!.GetValue<string>(), Is.EqualTo("172.18.16.12"));
            Assert.That(System.Text.Json.Nodes.JsonNode.Parse(install.Secret!)!["package_secrets"]!["db_password"]!.GetValue<string>(), Has.Length.EqualTo(24),
                "secret généré, passé seulement en variable secrète");
            Assert.That(probes, Is.EquivalentTo(new[] { "Ping cl16-fw-01", "Ping cl16-app-01", "Ping cl16-db-01", "Port cl16-app-01 8443" }));
            Assert.That(installed.Select(a => a.Success), Is.EqualTo(new[] { true }));
            Assert.That(db.ClientAppInstalls.Single(i => i.ClientCode == "envi").Secrets, Does.StartWith("ENC:"), "secret gardé chiffré");
        });
    }

    [Test]
    public async Task VerifyPackage_WhenTheServedArchiveChanged_ShouldWithdrawItAndRefuseItInThePlan()
    {
        var packages = _Services.Services.GetRequiredService<FakePackagesState>();
        var package = await _Client.PostDataAsync<AppPackageDto>("/api/app-packages",
            new AppPackageRequest { Url = $"{ServicesUrl}/paquets/{FakePackagesState.Debian}", Sha256 = packages.Sha256(FakePackagesState.Debian) });
        packages.Tamper(FakePackagesState.Debian);

        var verified = await _Client.PostDataAsync<AppPackageDto>($"/api/app-packages/{package.Id}/verify", new { });
        var plan = await _Client.PostAsJsonAsync("/api/clients-network/plan", Request("retire", 17) with
        {
            Machines = global::Entities.Services.ClientMachineRules.Models[1], Applications = [new ClientAppChoice { Machine = "cl17-db-01", PackageId = package.Id }]
        }, ApiFactory.Json);

        var audit = await AuditAsync(AuditActions.AppPackageVerify, package.Id.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Assert.Multiple(() =>
        {
            Assert.That(verified.Withdrawn, Is.True);
            Assert.That(audit.Select(a => a.Success), Is.EqualTo(new[] { false }), "retrait tracé");
            Assert.That(plan.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), "paquet retiré : plus proposé");
        });
    }

    private ClientNetworkDeployRequest Request(string code, int? cc) => new() { DatacenterId = _Metz.Id, Code = code, Name = code.ToUpperInvariant(), Cc = cc };

    private async Task<JobDto> DeployAsync(ClientNetworkDeployRequest request)
    {
        await _Client.ArmAsync(_Metz.Id);
        var started = await _Client.PostDataAsync<JobDto>("/api/clients-network", request);
        return await _Client.WaitJobAsync(started.Id, 60);
    }

    private async Task<List<AuditEntryDto>> AuditAsync(string action, string code)
    {
        await using var scope = _Factory.Services.CreateAsyncScope();
        return [.. (await scope.ServiceProvider.GetRequiredService<IAuditRepository>().QueryAsync(new AuditQuery { Action = action, PageSize = 50 }, CancellationToken.None))
            .Items.Where(a => a.EntityId == code).OrderBy(a => a.Timestamp)];
    }
}
