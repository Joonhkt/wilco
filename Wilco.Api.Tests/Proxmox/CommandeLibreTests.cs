using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Mcp;
using Wilco.Api.Proxmox;
using Wilco.Api.Services;
using Wilco.Api.Tests.Support;
using Wilco.Connecteur.Proxmox;
using Wilco.Connecteur.Zone;
using Wilco.Connecteur.Zone.Passkeys;
using Wilco.Contrats;

namespace Wilco.Api.Tests.Proxmox;

/// <summary>
///     Free command in a VM: with the "Production arming by passkey" setting off, it follows ordinary arming;
///     on, only the signed scope that carries the fingerprint of the exact command covers it, and MCP refuses it.
/// </summary>
[TestFixture]
public sealed class CommandeLibreTests
{
    private static readonly AppUser _User = new("user:alice", "alice@example.com", [], null, null);

    [Test]
    public async Task CommandeAsync_WhenPasskeyArmingIsOff_ShouldFollowTheArmingLikeBefore()
    {
        var armement = Substitute.For<IArmementZone>();
        armement.VerifierAsync(Arg.Any<Ordre>(), Arg.Any<ProxmoxWrite?>(), Arg.Any<CancellationToken>()).Returns((RefusArmement?)null);

        var refus = await Veto(armement, passkey: false).CommandeAsync(Ordre(GuestRun("systemctl restart appsvc")), NodeSshCommand.GuestRun,
            CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(refus, Is.Null);
            armement.Received(1).VerifierAsync(Arg.Any<Ordre>(), null, Arg.Any<CancellationToken>());
            armement.DidNotReceiveWithAnyArgs().CommandeLibreAsync(default!, default!, default, default);
        });
    }

    [Test]
    public async Task CommandeAsync_WhenPasskeyArmingIsOffAndTheDatacenterIsNotArmed_ShouldRefuse()
    {
        var armement = Substitute.For<IArmementZone>();
        armement.VerifierAsync(Arg.Any<Ordre>(), Arg.Any<ProxmoxWrite?>(), Arg.Any<CancellationToken>())
            .Returns(new RefusArmement(CodesVeto.NonArme, "dc-prod"));

        var refus = await Veto(armement, passkey: false).CommandeAsync(Ordre(GuestRun("id")), NodeSshCommand.GuestRun, CancellationToken.None);

        Assert.That(refus?.Code, Is.EqualTo(CodesVeto.NonArme));
    }

    [Test]
    public async Task CommandeAsync_WhenPasskeyArmingIsOn_ShouldAskTheSignedScopeOfTheExactCommand()
    {
        var armement = Substitute.For<IArmementZone>();
        armement.CommandeLibreAsync(Arg.Any<Ordre>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(new RefusArmement(CodesVeto.CommandeNonSignee, "dc-prod"));

        var refus = await Veto(armement, passkey: true).CommandeAsync(Ordre(GuestRun("id")), NodeSshCommand.GuestRun, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(refus?.Code, Is.EqualTo(CodesVeto.CommandeNonSignee));
            armement.Received(1).CommandeLibreAsync(Arg.Any<Ordre>(), GuestCommandRules.Fingerprint("id"), "qemu/104", Arg.Any<CancellationToken>());
            armement.DidNotReceiveWithAnyArgs().VerifierAsync(default!, default, default);
        });
    }

    // Invariant 5, end to end: the scope the interface has signed (PasskeyPlan) covers the signed command, never another.
    [Test]
    public async Task CommandeAsync_WhenTheInterfaceSignedTheCommand_ShouldPassItAndRefuseADifferentOne()
    {
        var settings = Settings(passkey: true);
        var arming = new ArmingService(TimeProvider.System, settings);
        var test = TestData.Datacenter("dc-prod") with { Protection = DatacenterProtection.Test };
        var datacenters = Substitute.For<IDatacenterRepository>();
        datacenters.GetAsync("dc-prod", Arg.Any<CancellationToken>()).Returns(test);
        var registre = new RegistrePortees(TimeProvider.System);
        var armement = new ArmementCoeur(arming, Substitute.For<ITokenArmingGrants>(), datacenters, Substitute.For<IPbsServerRepository>(), null,
            registre, settings);
        var plan = PasskeyPlan.ForGuestCommand(GuestType.Qemu, 104, "systemctl status appsvc");
        registre.Enregistrer(new PorteePasskey("local", "dc-prod", _User.Id, plan.Gestures, plan.Targets, plan.Count, DateTimeOffset.UtcNow.AddMinutes(5),
            null));
        using var ouverte = armement.Ouvrir(_User, test);
        var veto = new Veto(null!, armement, settings, NullLogger.Instance);

        var autre = await veto.CommandeAsync(Ordre(GuestRun("systemctl stop appsvc"), ouverte.Id), NodeSshCommand.GuestRun, CancellationToken.None);
        var signee = await veto.CommandeAsync(Ordre(GuestRun("systemctl status appsvc"), ouverte.Id), NodeSshCommand.GuestRun, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(autre?.Code, Is.EqualTo(CodesVeto.CommandeNonSignee));
            Assert.That(signee, Is.Null);
        });
    }

    // Installing a template under passkey: the signed scope carries the fingerprint of each command of the plan and the VM; bound to the job,
    // the veto lets these exact commands through, all under the job number, and refuses another command or another VM, veto core unchanged.
    [Test]
    public async Task CommandeAsync_WhenAnAppInstallPlanIsSignedAndBoundToItsJob_ShouldPassItsExactCommandsOnItsVmOnly()
    {
        var settings = Settings(passkey: true);
        var arming = new ArmingService(TimeProvider.System, settings);
        var prod = TestData.Datacenter("dc-prod") with { Protection = DatacenterProtection.Production };
        var datacenters = Substitute.For<IDatacenterRepository>();
        datacenters.GetAsync("dc-prod", Arg.Any<CancellationToken>()).Returns(prod);
        var registre = new RegistrePortees(TimeProvider.System);
        var armement = new ArmementCoeur(arming, Substitute.For<ITokenArmingGrants>(), datacenters, Substitute.For<IPbsServerRepository>(), null,
            registre, settings);
        string[] scripts = ["contrôles", "source avec lien", "installation", "nettoyage"];
        var plan = PasskeyPlan.ForAppInstall(104, scripts);
        var numero = plan.Gestures[0] + "1.26A-1";
        registre.Enregistrer(new PorteePasskey("local", "dc-prod", _User.Id, plan.Gestures, plan.Targets, plan.Count, DateTimeOffset.UtcNow.AddMinutes(5),
            null));
        var lie = registre.LierAuJob(_User.Id, "dc-prod", numero, "job-1", DateTimeOffset.UtcNow.AddHours(1));
        using var ouverte = armement.Ouvrir(_User, prod);
        var veto = new Veto(null!, armement, settings, NullLogger.Instance);
        Ordre DuJob(string commande, int vmId = 104) =>
            Ordre(new CommandeNoeud(NodeSshRules.Wire(NodeSshCommand.GuestRun), "pve-1", [GuestCommandRules.Argument(GuestType.Qemu, vmId, 30, 1000, commande)!]),
                ouverte.Id) with { Emetteur = new Emetteur(_User.Id, _User.Email, NatureEmetteur.Personne, "job-1", numero) };

        var signees = new List<RefusArmement?>();
        foreach (var script in scripts)
            signees.Add(await veto.CommandeAsync(DuJob(script), NodeSshCommand.GuestRun, CancellationToken.None));
        var autre = await veto.CommandeAsync(DuJob("installation modifiée"), NodeSshCommand.GuestRun, CancellationToken.None);
        var autreVm = await veto.CommandeAsync(DuJob("installation", 105), NodeSshCommand.GuestRun, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(lie, Is.Null, "le job se lie à la portée signée");
            Assert.That(signees, Has.All.Null, "chaque commande signée passe");
            Assert.That(autre?.Code, Is.EqualTo(CodesVeto.CommandeNonSignee));
            Assert.That(autreVm?.Code, Is.EqualTo(CodesVeto.CommandeNonSignee));
        });
    }

    [Test]
    public void ForGuestCommand_WhenBuiltForAVmAndAContainer_ShouldSignTheGuestGestureTheCommandFingerprintAndTheGuest()
    {
        var vm = PasskeyPlan.ForGuestCommand(GuestType.Qemu, 104, "uptime");
        var ct = PasskeyPlan.ForGuestCommand(GuestType.Lxc, 201, "uptime");
        var portee = new PorteePasskey("local", "dc-prod", _User.Id, vm.Gestures, vm.Targets, vm.Count, DateTimeOffset.UtcNow.AddMinutes(5), null);

        Assert.Multiple(() =>
        {
            Assert.That(vm.Gestures, Is.EqualTo(new[] { "1192" }));
            Assert.That(ct.Gestures, Is.EqualTo(new[] { "1292" }));
            Assert.That(vm.Targets, Is.EqualTo(new[] { PorteePasskey.PrefixeCommande + CatalogueVm.EmpreinteCommande("uptime"), "qemu/104" }));
            Assert.That(ct.Targets[1], Is.EqualTo("lxc/201"));
            Assert.That(vm.Count, Is.EqualTo(1));
            Assert.That(portee.EstBienFormee(), Is.True);
            Assert.That(GuestCommandRules.Fingerprint("uptime "), Is.Not.EqualTo(GuestCommandRules.Fingerprint("uptime")));
        });
    }

    [Test]
    public async Task RunGuestCommandAsync_WhenPasskeyArmingIsOn_ShouldRefuseAndAskToSignInTheInterface()
    {
        var commands = Substitute.For<IGuestCommandService>();
        var mcp = new InfraMcpCommands(null!, commands, Substitute.For<IDockerService>(), Settings(passkey: true), NullLogger<InfraMcpCommands>.Instance);

        var ex = await Assert.ThrowsAsync<McpException>(() => mcp.RunGuestCommandAsync("dc-prod", 104, "id"));

        Assert.Multiple(() =>
        {
            Assert.That(ex!.Message, Is.EqualTo(Messages.Mcp_Command_SignInUi));
            commands.DidNotReceiveWithAnyArgs().RunAsync(default!, default, default!, default!, default);
        });
    }

    // "Same refusal": the command in a Docker container is a free command like any other, refused under the same conditions.
    [TestCase("run_guest_command", true)]
    [TestCase("run_docker_command", true)]
    [TestCase("run_guest_command", false)]
    [TestCase("run_docker_command", false)]
    public async Task RunCommandTools_WhenPasskeyArmingIsOnOrOff_ShouldRefuseExactlyTheSameWay(string tool, bool passkey)
    {
        var commands = Substitute.For<IGuestCommandService>();
        var docker = Substitute.For<IDockerService>();
        var mcp = new InfraMcpCommands(null!, commands, docker, Settings(passkey), NullLogger<InfraMcpCommands>.Instance);

        var ex = await Assert.CatchAsync(() => tool == "run_guest_command"
            ? mcp.RunGuestCommandAsync("dc-prod", 104, "id")
            : mcp.RunDockerCommandAsync("dc-prod", 104, "web", "id"));

        Assert.Multiple(() =>
        {
            if (passkey)
            {
                Assert.That(ex, Is.InstanceOf<McpException>());
                Assert.That(ex!.Message, Is.EqualTo(Messages.Mcp_Command_SignInUi));
            }
            else
                Assert.That(ex!.Message, Is.Not.EqualTo(Messages.Mcp_Command_SignInUi), "sans passkey : la suite des contrôles (jeton, droits, armement)");
            commands.DidNotReceiveWithAnyArgs().RunAsync(default!, default, default!, default!, default);
            docker.DidNotReceiveWithAnyArgs().ExecAsync(default!, default, default!, default!, default!, default);
        });
    }

    private static ISettingsService Settings(bool passkey)
    {
        var settings = Substitute.For<ISettingsService>();
        settings.GetInteger(SecuritySettings.ArmingMinutes).Returns(30);
        settings.GetBoolean(ZoneSettings.ProductionPasskey).Returns(passkey);
        return settings;
    }

    private static Veto Veto(IArmementZone armement, bool passkey) => new(null!, armement, Settings(passkey), NullLogger.Instance);

    private static CommandeNoeud GuestRun(string commande) =>
        new(NodeSshRules.Wire(NodeSshCommand.GuestRun), "pve-1", [GuestCommandRules.Argument(GuestType.Qemu, 104, 30, 1000, commande)!]);

    private static Ordre Ordre(CorpsOrdre corps, string portee = "portee-1")
    {
        var now = DateTimeOffset.UtcNow;
        return new Ordre(VersionsContrat.Courante, NumeroOrdre.Nouveau(), now, now.AddSeconds(30), "local", "dc-prod",
            new Emetteur(_User.Id, _User.Email, NatureEmetteur.Personne, null, "11921.26A-1"), portee, corps);
    }
}
