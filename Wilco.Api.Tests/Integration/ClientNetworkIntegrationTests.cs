using System.Net;
using System.Net.Http.Json;
using Entities.Models;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Connectors;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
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

    /// <summary>What happens at a call to Semaphore (its name), before it is sent.</summary>
    private Func<string, Task>? _BeforeSemaphore;

    /// <summary>What becomes of a task read in Semaphore.</summary>
    private Func<SemaphoreTaskDto, SemaphoreTaskDto>? _Task;

    /// <summary>What becomes of a log read in Semaphore.</summary>
    private Func<IReadOnlyList<SemaphoreOutputLine>, IReadOnlyList<SemaphoreOutputLine>>? _Log;

    /// <summary>What happens once Semaphore has launched a plan, before its answer is given.</summary>
    private Func<Task>? _AfterLaunch;

    /// <summary>What happens once the plan has been read in Terrakube, before its approval.</summary>
    private Func<Task>? _AfterPlan;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _Services = FakeServicesApp.Build(new FakeServicesOptions
        {
            SmtpPort = -1, TerrakubeToken = Token, SemaphoreToken = SemaphoreToken, SemaphoreStep = TimeSpan.FromMilliseconds(20)
        }, configure: builder => builder.WebHost.UseTestServer());
        await _Services.StartAsync();
        _Factory = new ApiFactory(extraServices: services => services
            .AddSingleton<ITerrakubeClient>(sp => new WatchedTerrakube(sp.GetRequiredService<TerrakubeClient>(), () => _AfterPlan))
            .AddSingleton<ISemaphoreClient>(sp => new WatchedSemaphore(sp.GetRequiredService<SemaphoreClient>(), () => _BeforeSemaphore, () => _AfterLaunch, () => _Task, () => _Log)))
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
    public async Task Deploy_WhenTheLauncherIsSetAgainAfterThePlan_ShouldNotApproveIt()
    {
        var store = _Factory.Services.GetRequiredService<IIntegrationStore>();
        var before = await store.GetAsync(IntegrationType.Terrakube, CancellationToken.None);
        _AfterPlan = async () =>
        {
            _AfterPlan = null;
            await store.SaveAsync(before with { UpdatedAt = DateTimeOffset.UtcNow.AddSeconds(1) }, CancellationToken.None);
        };

        var job = await DeployAsync(Request("autre", 18) with { Launcher = OpenTofuLauncher.Terrakube, ConfirmCode = "autre-18" });

        Assert.Multiple(() =>
        {
            Assert.That(_AfterPlan is null, Is.True, "réglages enregistrés entre le plan et son approbation");
            Assert.That(job.Steps[1].State, Is.EqualTo(JobState.Error), job.Steps[1].Message);
            Assert.That(job.State, Is.Not.EqualTo(JobState.Ok));
            Assert.That(_Services.Services.GetRequiredService<FakeTerrakubeState>().Launched().Last(j => j.Workspace == "cl-18").Status,
                Is.Not.EqualTo("approved").And.Not.EqualTo("completed").And.Not.EqualTo("running"), "le job de ce numéro n'est peut-être plus celui du plan relu");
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
        // The machine that the OpenTofu apply would have created: the pre-installation snapshot finds it by its name, in the client's pool.
        List<string?>? beforeLaunch = null;
        _BeforeSemaphore = async call =>
        {
            // Placed at the approval of the plan: before, its pool would be a collision.
            if (call == nameof(ISemaphoreClient.DecideTaskAsync))
                await AddVmInPoolAsync("cl16-app-01", "cl-16");
            if (call != nameof(ISemaphoreClient.StartTaskAsync))
                return;
            await using var early = await _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>().CreateDbContextAsync();
            beforeLaunch = early.ClientAppInstalls.Where(i => i.ClientCode == "envi").Select(i => i.Secrets).ToList();
        };

        JobDto job;
        try
        {
            job = await DeployAsync(request);
        }
        finally
        {
            _BeforeSemaphore = null;
        }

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
            Assert.That(db.ClientAppInstalls.Single(i => i.ClientCode == "envi") is { Success: true, Secrets: { } kept } && kept.StartsWith("ENC:", StringComparison.Ordinal),
                Is.True, "secret gardé chiffré, une seule ligne par installation");
            Assert.That(beforeLaunch, Is.Not.Null.And.Count.EqualTo(1).And.All.StartsWith("ENC:"), "kept sealed before the launch: a cut never loses them");
        });
    }

    [Test]
    public async Task Deploy_WhenOnlyAnotherPoolHoldsAMachineOfThisName_ShouldNotTouchItNorInstall()
    {
        var packages = _Services.Services.GetRequiredService<FakePackagesState>();
        var package = await _Client.PostDataAsync<AppPackageDto>("/api/app-packages",
            new AppPackageRequest { Url = $"{ServicesUrl}/paquets/{FakePackagesState.Windows}?autre", Sha256 = packages.Sha256(FakePackagesState.Windows) });
        var foreign = await AddVmInPoolAsync("cl21-app-01", "acme");
        var semaphore = _Services.Services.GetRequiredService<FakeSemaphoreState>();

        var job = await DeployAsync(Request("pool", 21) with
        {
            ConfirmCode = "pool-21", Machines = global::Entities.Services.ClientMachineRules.Models[0],
            Applications = [new ClientAppChoice { Machine = "cl21-app-01", PackageId = package.Id }], Monitoring = new ClientMonitoringRequest { Teams = false }
        });

        var snapshots = await _Client.GetDataAsync<IReadOnlyList<SnapshotDto>>($"/api/datacenters/{_Metz.Id}/guests/{foreign}/snapshots");
        Assert.Multiple(() =>
        {
            Assert.That(job.State, Is.Not.EqualTo(JobState.Ok), string.Join(" | ", job.Steps.Select(s => s.Message)));
            Assert.That(job.Steps[2].State, Is.EqualTo(JobState.Error));
            Assert.That(job.Steps[2].Message, Does.StartWith("Snapshot avant l'installation impossible"));
            Assert.That(snapshots.Select(s => s.Name), Has.None.StartsWith("avant-install-"), "the machine of another client is left alone");
            Assert.That(semaphore.LaunchedTaskIds.Select(semaphore.TaskInputs).Any(t => t!.Value.Variables.Contains("cl21-app-01", StringComparison.Ordinal)
                                                                                        && t.Value.Variables.Contains("package_command", StringComparison.Ordinal)), Is.False);
        });
    }

    [Test]
    public async Task Deploy_WhenAReadingOfThePlanFailsOnce_ShouldGoOn()
    {
        var failures = 0;
        _BeforeSemaphore = call => call == nameof(ISemaphoreClient.GetTaskAsync) && Interlocked.Increment(ref failures) == 1
            ? throw ApiException.ConnectorUnavailable("Semaphore : pas de réponse (essai)")
            : Task.CompletedTask;
        JobDto job;
        try
        {
            job = await DeployAsync(Request("coupe", 22) with { ConfirmCode = "coupe-22" });
        }
        finally
        {
            _BeforeSemaphore = null;
        }

        Assert.That(failures, Is.GreaterThan(1));
        Assert.That(job.State, Is.EqualTo(JobState.Ok), string.Join(" | ", job.Steps.Select(s => s.Message)));
    }

    [Test]
    public async Task Deploy_WhenTheAnswerOfThePlanIsLost_ShouldFindItAndGoOn()
    {
        _AfterLaunch = () =>
        {
            _AfterLaunch = null;
            throw new SemaphoreLaunchUnknownException("Semaphore : pas de réponse (essai)");
        };

        var job = await DeployAsync(Request("perdu", 23) with { ConfirmCode = "perdu-23" });

        var sheet = (await _Client.GetDataAsync<IReadOnlyList<ClientDto>>("/api/clients-registry")).SingleOrDefault(c => c.Code == "perdu");
        Assert.Multiple(() =>
        {
            Assert.That(_AfterLaunch is null, Is.True);
            Assert.That(job.State, Is.EqualTo(JobState.Ok), string.Join(" | ", job.Steps.Select(s => s.Message)));
            Assert.That(sheet?.Active, Is.True);
        });
    }

    [Test]
    public async Task Deploy_WhenThePlanIsNeverFoundAfterALostAnswer_ShouldKeepTheSheet()
    {
        _BeforeSemaphore = call => call == nameof(ISemaphoreClient.StartPlanTaskAsync)
            ? throw new SemaphoreLaunchUnknownException("Semaphore : pas de réponse (essai)")
            : Task.CompletedTask;
        JobDto job;
        try
        {
            job = await DeployAsync(Request("inconnu", 24) with { ConfirmCode = "inconnu-24" });
        }
        finally
        {
            _BeforeSemaphore = null;
        }

        var sheet = (await _Client.GetDataAsync<IReadOnlyList<ClientDto>>("/api/clients-registry")).SingleOrDefault(c => c.Code == "inconnu");
        Assert.Multiple(() =>
        {
            Assert.That(job.State, Is.EqualTo(JobState.Error));
            Assert.That(sheet is { Active: false, Cc: 24 }, Is.True, "the plan may still be applied: its code and its number stay taken");
        });
    }

    [Test]
    public async Task Deploy_WhenTheEndOfThePlanIsWrittenLate_ShouldReadItWhole()
    {
        _Log = lines =>
        {
            _Log = null;
            return [.. lines.Take(2)];
        };

        var job = await DeployAsync(Request("tardif", 25) with { ConfirmCode = "tardif-25" });

        Assert.That(job.State, Is.EqualTo(JobState.Ok), string.Join(" | ", job.Steps.Select(s => s.Message)));
    }

    [Test]
    public async Task Deploy_WhenThePlanWasDecidedInTheLauncher_ShouldNotApproveIt()
    {
        var decisions = 0;
        var decided = false;
        _BeforeSemaphore = async call =>
        {
            if (call == nameof(ISemaphoreClient.DecideTaskAsync))
                decisions++;
            if (call != nameof(ISemaphoreClient.GetTaskOutputAsync) || decided)
                return;
            decided = true;
            await Semaphore.DecideTaskAsync(FakeSemaphoreState.InfraProject, LastTask, confirm: false, CancellationToken.None);
        };
        JobDto job;
        try
        {
            job = await DeployAsync(Request("decide", 26) with { ConfirmCode = "decide-26" });
        }
        finally
        {
            _BeforeSemaphore = null;
        }

        Assert.Multiple(() =>
        {
            Assert.That(job.Steps[1].State, Is.EqualTo(JobState.Error));
            Assert.That(job.Steps[1].Message, Does.Contain($"Semaphore {LastTask}").And.Contain(nameof(SemaphoreTaskStatus.Stopped)));
            Assert.That(decisions, Is.Zero, "the plan no longer waits: nothing is sent");
        });
    }

    [Test]
    public async Task Deploy_WhenTheDatacenterIsDisarmedAfterThePlan_ShouldApplyNothingAndLeaveThePlanWaiting([Values] OpenTofuLauncher launcher)
    {
        var (code, cc) = launcher == OpenTofuLauncher.Terrakube ? ("desarmek", 33) : ("desarmes", 34);
        async Task DisarmAsync()
        {
            using (await _Client.DeleteAsync(ArmingHttp.DatacenterArming(_Metz.Id))) { }
        }

        var decisions = 0;
        _AfterPlan = DisarmAsync;
        _BeforeSemaphore = call =>
        {
            if (call == nameof(ISemaphoreClient.DecideTaskAsync))
                decisions++;
            return call == nameof(ISemaphoreClient.GetTaskOutputAsync) ? DisarmAsync() : Task.CompletedTask;
        };
        JobDto job;
        try
        {
            job = await DeployAsync(Request(code, cc) with { Launcher = launcher, ConfirmCode = $"{code}-{cc}" });
        }
        finally
        {
            _AfterPlan = null;
            _BeforeSemaphore = null;
        }

        var waits = launcher == OpenTofuLauncher.Terrakube
            ? _Services.Services.GetRequiredService<FakeTerrakubeState>().Launched().Last(j => j.Workspace == $"cl-{cc}").Status == "waitingApproval"
            : (await Semaphore.GetTaskAsync(FakeSemaphoreState.InfraProject, LastTask, CancellationToken.None)).AwaitsConfirmation;
        var audit = await AuditAsync(AuditActions.ClientNetworkDeploy, code);
        Assert.Multiple(() =>
        {
            Assert.That(job.Steps[0].State, Is.EqualTo(JobState.Ok), "the reviewed plan stays readable in the job");
            Assert.That(job.Steps[1].State, Is.EqualTo(JobState.Error), job.Steps[1].Message);
            Assert.That(job.Steps[1].Message, Does.Contain(_Metz.Name));
            Assert.That(decisions, Is.Zero, "nothing is sent to the launcher");
            Assert.That(waits, Is.True, "the plan still waits there");
            Assert.That(audit.Select(a => a.Success), Is.EqualTo(new[] { false }), "refusal recorded");
        });
    }

    [Test]
    public async Task Deploy_WhenItIsGivenUpWhileThePlanRuns_ShouldRejectThePlanOnceItWaits()
    {
        var readings = 0;
        var decidedAfter = 0;
        _BeforeSemaphore = call =>
        {
            if (call == nameof(ISemaphoreClient.DecideTaskAsync))
                decidedAfter = readings;
            return Task.CompletedTask;
        };
        // The first reading gives the plan up, the second still sees it running.
        _Task = task => ++readings switch
        {
            1 => throw ApiException.NotFound("Semaphore : tâche introuvable (essai)"),
            2 => task with { Status = SemaphoreTaskStatus.Running, AwaitsConfirmation = false },
            _ => task
        };
        JobDto job;
        try
        {
            job = await DeployAsync(Request("rejet", 27) with { ConfirmCode = "rejet-27" });
        }
        finally
        {
            _BeforeSemaphore = null;
            _Task = null;
        }

        var task = await Semaphore.GetTaskAsync(FakeSemaphoreState.InfraProject, LastTask, CancellationToken.None);
        var sheets = await _Client.GetDataAsync<IReadOnlyList<ClientDto>>("/api/clients-registry");
        Assert.Multiple(() =>
        {
            Assert.That(job.State, Is.EqualTo(JobState.Error));
            Assert.That(decidedAfter, Is.EqualTo(3), "Semaphore answers done to a rejection that comes too early, and does nothing");
            Assert.That(task.Status, Is.EqualTo(SemaphoreTaskStatus.Stopped), "nobody can confirm it any more");
            Assert.That(sheets.Any(c => c.Code == "rejet"), Is.False);
        });
    }

    [Test]
    public async Task AddPackage_WhenTheChecksumIsWrittenAfterTheEndOfTheTask_ShouldStillReadIt()
    {
        var packages = _Services.Services.GetRequiredService<FakePackagesState>();
        _Log = lines =>
        {
            _Log = null;
            return [.. lines.Take(2)];
        };

        var package = await _Client.PostDataAsync<AppPackageDto>("/api/app-packages",
            new AppPackageRequest { Url = $"{ServicesUrl}/paquets/{FakePackagesState.Windows}?tardif", Sha256 = packages.Sha256(FakePackagesState.Windows) });

        Assert.That(package.Withdrawn, Is.False);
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

    /// <summary>A running VM of this name, in this pool (created if it is missing).</summary>
    private async Task<int> AddVmInPoolAsync(string name, string pool)
    {
        var vmId = _Factory.FakePveState.AddVmForTest("running", name);
        using var pve = _Factory.CreateFakePveClient();
        using (await pve.PostAsync("api2/json/pools", new FormUrlEncodedContent(new Dictionary<string, string> { ["poolid"] = pool })))
        {
        }

        using var placed = await pve.PutAsync($"api2/json/pools/{pool}",
            new FormUrlEncodedContent(new Dictionary<string, string> { ["vms"] = vmId.ToString(System.Globalization.CultureInfo.InvariantCulture), ["allow-move"] = "1" }));
        Assert.That(placed.IsSuccessStatusCode, Is.True, await placed.Content.ReadAsStringAsync());
        return vmId;
    }

    /// <summary>The connector itself, without what the tests put in front of it.</summary>
    private SemaphoreClient Semaphore => _Factory.Services.GetRequiredService<SemaphoreClient>();

    private int LastTask => _Services.Services.GetRequiredService<FakeSemaphoreState>().LaunchedTaskIds.Max();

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

    private sealed class WatchedSemaphore(ISemaphoreClient inner, Func<Func<string, Task>?> before, Func<Func<Task>?> afterLaunch,
        Func<Func<SemaphoreTaskDto, SemaphoreTaskDto>?> task, Func<Func<IReadOnlyList<SemaphoreOutputLine>, IReadOnlyList<SemaphoreOutputLine>>?> log) : ISemaphoreClient
    {
        private Task BeforeAsync(string call) => before()?.Invoke(call) ?? Task.CompletedTask;

        public Task<bool> IsConfiguredAsync(CancellationToken ct) => inner.IsConfiguredAsync(ct);

        public Task<int?> GetDefaultProjectIdAsync(CancellationToken ct) => inner.GetDefaultProjectIdAsync(ct);

        public Task<IReadOnlyList<SemaphoreProjectDto>> GetProjectsAsync(CancellationToken ct) => inner.GetProjectsAsync(ct);

        public Task<IReadOnlyList<SemaphoreTemplateDto>> GetTemplatesAsync(int projectId, CancellationToken ct) => inner.GetTemplatesAsync(projectId, ct);

        public Task<IReadOnlyList<SemaphoreEnvironmentDto>> GetEnvironmentsAsync(int projectId, CancellationToken ct) => inner.GetEnvironmentsAsync(projectId, ct);

        public Task<SemaphoreEnvironmentDto> CreateEnvironmentAsync(int projectId, string name, string extraVarsJson, CancellationToken ct) =>
            inner.CreateEnvironmentAsync(projectId, name, extraVarsJson, ct);

        public Task<SemaphoreEnvironmentDto> UpdateEnvironmentAsync(int projectId, int environmentId, string name, string extraVarsJson, CancellationToken ct) =>
            inner.UpdateEnvironmentAsync(projectId, environmentId, name, extraVarsJson, ct);

        public Task<IReadOnlyList<SemaphoreTaskDto>> GetTasksAsync(int projectId, int? templateId, int limit, CancellationToken ct) =>
            inner.GetTasksAsync(projectId, templateId, limit, ct);

        public async Task<SemaphoreTaskDto> GetTaskAsync(int projectId, int taskId, CancellationToken ct)
        {
            await BeforeAsync(nameof(GetTaskAsync));
            var read = await inner.GetTaskAsync(projectId, taskId, ct);
            return task()?.Invoke(read) ?? read;
        }

        public async Task<IReadOnlyList<SemaphoreOutputLine>> GetTaskOutputAsync(int projectId, int taskId, CancellationToken ct)
        {
            await BeforeAsync(nameof(GetTaskOutputAsync));
            var lines = await inner.GetTaskOutputAsync(projectId, taskId, ct);
            return log()?.Invoke(lines) ?? lines;
        }

        public async Task<SemaphoreTaskDto> StartTaskAsync(int projectId, int templateId, int? environmentId, string? extraVarsJson, CancellationToken ct,
            string? secretVarsJson = null)
        {
            await BeforeAsync(nameof(StartTaskAsync));
            return await inner.StartTaskAsync(projectId, templateId, environmentId, extraVarsJson, ct, secretVarsJson);
        }

        public Task StopTaskAsync(int projectId, int taskId, CancellationToken ct) => inner.StopTaskAsync(projectId, taskId, ct);

        public async Task<SemaphoreTaskDto> StartPlanTaskAsync(int projectId, int templateId, string extraVarsJson, CancellationToken ct)
        {
            await BeforeAsync(nameof(StartPlanTaskAsync));
            var started = await inner.StartPlanTaskAsync(projectId, templateId, extraVarsJson, ct);
            if (afterLaunch() is { } lost)
                await lost();
            return started;
        }

        public async Task DecideTaskAsync(int projectId, int taskId, bool confirm, CancellationToken ct)
        {
            await BeforeAsync(nameof(DecideTaskAsync));
            await inner.DecideTaskAsync(projectId, taskId, confirm, ct);
        }
    }

    private sealed class WatchedTerrakube(ITerrakubeClient inner, Func<Func<Task>?> afterPlan) : ITerrakubeClient
    {
        public Task<bool> IsConfiguredAsync(CancellationToken ct) => inner.IsConfiguredAsync(ct);

        public Task<TerrakubeRead> GetStatesAsync(CancellationToken ct) => inner.GetStatesAsync(ct);

        public Task<string?> CheckLaunchAsync(string organization, string template, CancellationToken ct) => inner.CheckLaunchAsync(organization, template, ct);

        public Task<TerrakubeRun> StartPlanAsync(TerrakubePlanRequest request, CancellationToken ct) => inner.StartPlanAsync(request, ct);

        public async Task<TerrakubeJobRead> GetJobAsync(TerrakubeRun run, CancellationToken ct)
        {
            var read = await inner.GetJobAsync(run, ct);
            if (string.Equals(read.Status, "waitingApproval", StringComparison.OrdinalIgnoreCase) && afterPlan() is { } change)
                await change();
            return read;
        }

        public Task DecideAsync(TerrakubeRun run, bool approve, CancellationToken ct) => inner.DecideAsync(run, approve, ct);
    }
}
