using Wilco.Connecteur.Proxmox;
using System.Net;
using Entities.Models;
using Entities.Resources;
using Entities.Settings;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using Wilco.Api.Services;
using Wilco.Api.Tests.Support;

namespace Wilco.Api.Tests.Proxmox;

/// <summary>
///     Arming veto of the write client: it reads the saved protection again before each modification, so that a datacenter (or a
///     PBS server) switched from test to production during a long job does not stay armed by default.
/// </summary>
[TestFixture]
public sealed class ProxmoxClientFactoryTests
{
    private static readonly AppUser _User = new("alice", "alice@example.com", [], null, null);

    private IDatacenterRepository _Datacenters = null!;
    private IPbsServerRepository _PbsServers = null!;
    private Counter _Handler = null!;
    private ProxmoxClientFactory _Factory = null!;

    [SetUp]
    public void SetUp()
    {
        _Datacenters = Substitute.For<IDatacenterRepository>();
        _PbsServers = Substitute.For<IPbsServerRepository>();
        _Handler = new Counter();
        var handlers = Substitute.For<IProxmoxHttpHandlerFactory>();
        handlers.Create(Arg.Any<ProxmoxConnection>(), Arg.Any<CertificateCapture?>()).Returns(_ => new CountingHandler(_Handler));
        var settings = Substitute.For<ISettingsService>();
        settings.GetInteger(SecuritySettings.ArmingMinutes).Returns(30);
        settings.GetInteger(ProxmoxSettings.CallTimeoutSeconds).Returns(20);
        var arming = new ArmingService(TimeProvider.System, settings);
        _Factory = new ProxmoxClientFactory(handlers, arming, Substitute.For<ITokenArmingGrants>(), _Datacenters, _PbsServers, settings, TimeProvider.System,
            NullLoggerFactory.Instance);
    }

    [TearDown]
    public void TearDown()
    {
        _Factory.Dispose();
    }

    [Test]
    public async Task EnterStepArming_WhenTheLauncherRepairsHaFromAFailedStep_ShouldWriteUnderTheJobArmingForThatVmOnly()
    {
        // "Repair the HA service" from a maintenance step, personal arming expired: the real veto lets the step's VM through for its
        // person, traced "under the job's arming"; another VM, another person or outside the job: refused.
        var time = new ManualTimeProvider(new DateTimeOffset(2026, 11, 2, 8, 0, 0, TimeSpan.Zero));
        var settings = CatalogSettings.With();
        var handlers = Substitute.For<IProxmoxHttpHandlerFactory>();
        handlers.Create(Arg.Any<ProxmoxConnection>(), Arg.Any<CertificateCapture?>()).Returns(_ => new CountingHandler(_Handler));
        var arming = new ArmingService(time, settings);
        var audit = Substitute.For<IAuditService>();
        using var factory = new ProxmoxClientFactory(handlers, arming, Substitute.For<ITokenArmingGrants>(), _Datacenters, _PbsServers, settings, time,
            NullLoggerFactory.Instance, audit);
        var runner = new JobRunner(Substitute.For<ITaskTracker>(), arming, Substitute.For<ITokenArmingGrants>(), audit, Substitute.For<IHubNotifier>(),
            Substitute.For<IJobRepository>(), Substitute.For<INotificationService>(), Substitute.For<INotificationEvents>(), settings, time,
            new HealthAfterChange(Substitute.For<IServiceProvider>()), NullLogger<JobRunner>.Instance);
        var datacenter = TestData.Datacenter(protection: DatacenterProtection.Production);
        _Datacenters.GetAsync(datacenter.Id, Arg.Any<CancellationToken>()).Returns(datacenter);
        var user = new AppUser("user:alice", "alice@example.com", [], null, "corr-1");
        var bob = new AppUser("user:bob", "bob@example.com", [], null, "corr-2");
        arming.Arm(user.Id, datacenter);
        JobPhase[] phases =
        [
            JobPhase.Of("Vider", [new JobStep("Migrer la VM 100", _ => throw ApiException.InvalidState("command 'ha-manager migrate vm:100 n2' failed: exit code 255"))]),
            JobPhase.Of("Mettre à jour", [JobStep.ManualAction("Mettre à jour", new JobManualAction("Mettez à jour"))])
        ];
        var started = await runner.StartPhasesAsync(ToolIds.Maintenance, "Maintenance", datacenter, user, phases);
        for (var i = 0; i < 100 && !runner.GetRecent().First(j => j.Id == started.Id).Steps.Any(s => s.State == JobState.Error); i++)
            await Task.Delay(50);
        time.Advance(TimeSpan.FromMinutes(45));
        var writer = factory.CreateWriter(datacenter, user);

        using (runner.EnterStepArming(started.Id, datacenter.Id, 100, user))
            await writer.PostAsync("cluster/ha/resources", new Dictionary<string, string?> { ["sid"] = "vm:100" });
        var otherVm = runner.EnterStepArming(started.Id, datacenter.Id, 101, user);
        var otherPerson = runner.EnterStepArming(started.Id, datacenter.Id, 100, bob);
        var outside = await Assert.ThrowsAsync<ApiException>(async () => await writer.PostAsync("cluster/ha/resources", new Dictionary<string, string?> { ["sid"] = "vm:100" }));
        runner.Cancel(started.Id);

        Assert.Multiple(() =>
        {
            Assert.That(otherVm, Is.Null, "seulement la VM de l'étape");
            Assert.That(otherPerson, Is.Null, "seulement la personne qui a lancé le job");
            Assert.That(outside!.Code, Is.EqualTo(ApiErrorCodes.DatacenterLocked), "Fiche VM, Santé : armement demandé");
        });
        await audit.Received(1).LogAsync(user, AuditActions.RunTool, AuditEntityTypes.Job, started.Id,
            Arg.Is<AuditContext>(c => c.Detail != null && c.Detail.Parts.Any(p => p.Key == nameof(Messages.AuditText_Job_ArmedWrite))));
    }

    [Test]
    public async Task CreateWriter_WhenTheArmingExpiresMidJob_ShouldLetTheJobFinishAuditedAndRefuseAnyOtherWrite()
    {
        // Maintenance started armed, personal arming expired midway: the job still writes, traced; the person outside the job does not.
        var time = new ManualTimeProvider(new DateTimeOffset(2026, 11, 2, 8, 0, 0, TimeSpan.Zero));
        var settings = Substitute.For<ISettingsService>();
        settings.GetInteger(SecuritySettings.ArmingMinutes).Returns(30);
        settings.GetInteger(SecuritySettings.JobArmingMaxHours).Returns(24);
        settings.GetInteger(ProxmoxSettings.CallTimeoutSeconds).Returns(20);
        var handlers = Substitute.For<IProxmoxHttpHandlerFactory>();
        handlers.Create(Arg.Any<ProxmoxConnection>(), Arg.Any<CertificateCapture?>()).Returns(_ => new CountingHandler(_Handler));
        var arming = new ArmingService(time, settings);
        var audit = Substitute.For<IAuditService>();
        using var factory = new ProxmoxClientFactory(handlers, arming, Substitute.For<ITokenArmingGrants>(), _Datacenters, _PbsServers, settings, time,
            NullLoggerFactory.Instance, audit);
        var datacenter = TestData.Datacenter(protection: DatacenterProtection.Production);
        _Datacenters.GetAsync(datacenter.Id, Arg.Any<CancellationToken>()).Returns(datacenter);
        var user = new AppUser("user:alice", "alice@example.com", [], null, "corr-1");
        arming.Arm(user.Id, datacenter);
        var writer = factory.CreateWriter(datacenter, user);
        using (arming.EnterJob("job-1"))
        {
            arming.HoldForJob("job-1", user.Id, datacenter);
            await writer.PostAsync("nodes/n1/qemu/100/migrate", new Dictionary<string, string?> { ["target"] = "n2" });
            time.Advance(TimeSpan.FromMinutes(45));
            await writer.PostAsync("nodes/n1/qemu/101/migrate", new Dictionary<string, string?> { ["target"] = "n2" });
        }

        var other = await Assert.ThrowsAsync<ApiException>(async () => await writer.PostAsync("nodes/n1/qemu/200/status/stop"));
        arming.ReleaseJob("job-1");
        ApiException? afterEnd;
        using (arming.EnterJob("job-1"))
            afterEnd = await Assert.ThrowsAsync<ApiException>(async () => await writer.PostAsync("nodes/n1/qemu/102/migrate"));

        Assert.Multiple(() =>
        {
            Assert.That(other!.Code, Is.EqualTo(ApiErrorCodes.DatacenterLocked), "autre écriture de la même personne : refusée");
            Assert.That(afterEnd!.Code, Is.EqualTo(ApiErrorCodes.DatacenterLocked), "job fini : plus d'autorisation");
        });
        // A single entry: the 2nd write, made under the job's authorization alone.
        await audit.Received(1).LogAsync(user, AuditActions.RunTool, AuditEntityTypes.Job, "job-1",
            Arg.Is<AuditContext>(c => c.Detail != null && c.Detail.Parts.Any(p => p.Key == nameof(Messages.AuditText_Job_ArmedWrite))));
    }

    // Write refused for lack of a Proxmox account (identities active): never the shared token, one run started, clear message.
    [Test]
    public async Task CreateWriter_WhenIdentitiesAreActiveAndThePersonHasNoAccount_ShouldRefuseAndAskForAPass()
    {
        var settings = Substitute.For<ISettingsService>();
        settings.GetInteger(SecuritySettings.ArmingMinutes).Returns(30);
        settings.GetInteger(ProxmoxSettings.CallTimeoutSeconds).Returns(20);
        var handlers = Substitute.For<IProxmoxHttpHandlerFactory>();
        handlers.Create(Arg.Any<ProxmoxConnection>(), Arg.Any<CertificateCapture?>()).Returns(_ => new CountingHandler(_Handler));
        var arming = new ArmingService(TimeProvider.System, settings);
        var datacenter = TestData.Datacenter(protection: DatacenterProtection.Production);
        _Datacenters.GetAsync(datacenter.Id, Arg.Any<CancellationToken>()).Returns(datacenter);
        var coffre = Substitute.For<Wilco.Connecteur.Coffre.ICoffreSecrets>();
        coffre.Lire(Wilco.Connecteur.Coffre.CleSecret.DuProvisionnement(datacenter.Id)).Returns("provision");
        var trigger = Substitute.For<Wilco.Api.Services.Connexion.IProxmoxIdentityTrigger>();
        var services = Substitute.For<IServiceProvider>();
        services.GetService(typeof(Wilco.Api.Services.Connexion.IProxmoxIdentityTrigger)).Returns(trigger);
        using var factory = new ProxmoxClientFactory(handlers, arming, Substitute.For<ITokenArmingGrants>(), _Datacenters, _PbsServers, settings,
            TimeProvider.System, NullLoggerFactory.Instance, coffre: coffre, missingIdentity: new Wilco.Api.Services.Connexion.MissingIdentitySignal(services));
        var user = new AppUser("oid-marie", "marie@example.com", [], null, null);
        arming.Arm(user.Id, datacenter);

        var error = await Assert.ThrowsAsync<ApiException>(async () => await factory.CreateWriter(datacenter, user).PostAsync("nodes/n1/qemu/100/status/start"));

        Assert.Multiple(() =>
        {
            Assert.That(_Handler.Requests, Is.Zero, "rien ne part avec le jeton partagé");
            Assert.That(error!.Message, Is.EqualTo(string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.Error_Identity_Missing, datacenter.Name)));
        });
        trigger.Received(1).TriggerForMissing("marie@example.com", "oid-marie");
    }

    [Test]
    public async Task AllRules()
    {
        await Scenarios.RunEachAsync(
            SetUp,
            TearDown,
            ("CreateWriter_WhenProductionIsNotArmed_ShouldLetTheWhitelistedWritesThrough", CreateWriter_WhenProductionIsNotArmed_ShouldLetTheWhitelistedWritesThrough),
            ("CreateWriter_WhenDatacenterBecomesProductionDuringTheJob_ShouldVetoTheNextWrite", CreateWriter_WhenDatacenterBecomesProductionDuringTheJob_ShouldVetoTheNextWrite),
            ("CreateWriter_WhenDatacenterWasDeleted_ShouldVetoTheWrite", CreateWriter_WhenDatacenterWasDeleted_ShouldVetoTheWrite),
            ("CreateWriter_WhenPbsServerBecomesTest_ShouldAllowTheWriteWithoutArming", CreateWriter_WhenPbsServerBecomesTest_ShouldAllowTheWriteWithoutArming),
            ("CreateReader_WhenWriteIsWhitelisted_ShouldStillRefuseIt", CreateReader_WhenWriteIsWhitelisted_ShouldStillRefuseIt));

        async Task CreateWriter_WhenProductionIsNotArmed_ShouldLetTheWhitelistedWritesThrough()
        {
            var datacenter = TestData.Datacenter(protection: DatacenterProtection.Production);
            _Datacenters.GetAsync(datacenter.Id, Arg.Any<CancellationToken>()).Returns(datacenter);
            var writer = _Factory.CreateWriter(datacenter, _User);

            await writer.PostAsync("nodes/n1/qemu/100/vncproxy", new Dictionary<string, string?> { ["websocket"] = "1" });
            await writer.PostAsync("nodes/n1/vzdump", new Dictionary<string, string?> { ["vmid"] = "100", ["storage"] = "pbs", ["mode"] = "snapshot", ["remove"] = "0" });
            var error = await Assert.ThrowsAsync<ApiException>(async () => await writer.PostAsync("nodes/n1/vzdump",
                new Dictionary<string, string?> { ["all"] = "1", ["storage"] = "pbs" }));

            Assert.Multiple(() =>
            {
                Assert.That(_Handler.Requests, Is.EqualTo(2), "console et sauvegarde d'une VM parties sans armement");
                Assert.That(error!.Code, Is.EqualTo(ApiErrorCodes.DatacenterLocked), "sauvegarde de tout le nœud : armement demandé");
            });
        }

        async Task CreateWriter_WhenDatacenterBecomesProductionDuringTheJob_ShouldVetoTheNextWrite()
        {
            var datacenter = TestData.Datacenter(protection: DatacenterProtection.Test);
            _Datacenters.GetAsync(datacenter.Id, Arg.Any<CancellationToken>()).Returns(datacenter);
            var writer = _Factory.CreateWriter(datacenter, _User);

            await writer.PostAsync("nodes/n1/qemu/100/status/start");
            _Datacenters.GetAsync(datacenter.Id, Arg.Any<CancellationToken>()).Returns(datacenter with { Protection = DatacenterProtection.Production });
            var error = await Assert.ThrowsAsync<ApiException>(async () => await writer.PostAsync("nodes/n1/qemu/100/status/stop"));

            Assert.Multiple(() =>
            {
                Assert.That(error!.Code, Is.EqualTo(ApiErrorCodes.DatacenterLocked));
                Assert.That(_Handler.Requests, Is.EqualTo(1), "la seconde modification n'est pas partie");
            });
        }

        async Task CreateWriter_WhenDatacenterWasDeleted_ShouldVetoTheWrite()
        {
            var datacenter = TestData.Datacenter(protection: DatacenterProtection.Test);
            _Datacenters.GetAsync(datacenter.Id, Arg.Any<CancellationToken>()).Returns((DatacenterRecord?)null);

            var error = await Assert.ThrowsAsync<ApiException>(async () => await _Factory.CreateWriter(datacenter, _User).PostAsync("nodes/n1/qemu/100/status/start"));

            Assert.Multiple(() =>
            {
                Assert.That(error!.Code, Is.EqualTo(ApiErrorCodes.DatacenterLocked));
                Assert.That(_Handler.Requests, Is.Zero);
            });
        }

        async Task CreateWriter_WhenPbsServerBecomesTest_ShouldAllowTheWriteWithoutArming()
        {
            var server = TestData.Datacenter("pbs1") with { Kind = EndpointKind.Pbs };
            _PbsServers.GetAsync(server.Id, Arg.Any<CancellationToken>()).Returns(server with { Protection = DatacenterProtection.Test });

            await _Factory.CreateWriter(server, _User).PostAsync("admin/datastore/store1/gc");

            Assert.That(_Handler.Requests, Is.EqualTo(1));
            await _Datacenters.DidNotReceiveWithAnyArgs().GetAsync(default!, default);
        }

        async Task CreateReader_WhenWriteIsWhitelisted_ShouldStillRefuseIt()
        {
            var reader = _Factory.CreateReader(TestData.Datacenter(protection: DatacenterProtection.Test));

            await Assert.ThatAsync(async () => await reader.PostAsync("nodes/n1/qemu/100/vncproxy"), Throws.InvalidOperationException);
            Assert.That(_Handler.Requests, Is.Zero);
        }
    }

    /// <summary>Sends received by the fake Proxmox.</summary>
    private sealed class Counter
    {
        private int _Requests;

        public int Requests => Volatile.Read(ref _Requests);

        public void Add() => Interlocked.Increment(ref _Requests);
    }

    /// <summary>Proxmox that answers a UPID to any request, and counts the sends.</summary>
    private sealed class CountingHandler(Counter counter) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            counter.Add();
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"data\":\"UPID:n1:00000001:00000001:00000001:qmstart:100:root@pam:\"}"), RequestMessage = request
            });
        }
    }
}
