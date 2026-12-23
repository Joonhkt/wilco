using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Portail;
using Wilco.Api.Proxmox;
using Wilco.Api.Services;
using Wilco.Api.Tests.Support;
using Wilco.Connecteur;
using Wilco.Connecteur.Proxmox;
using Wilco.Connecteur.Zone;
using Wilco.Connecteur.Zone.Passkeys;
using Wilco.Contrats;

namespace Wilco.Api.Tests.Proxmox;

/// <summary>Actions in a VM in the connector catalog.</summary>
[TestFixture]
public sealed class CatalogueVmTests
{
    private static readonly AppUser _User = new("user:alice", "alice@example.com", [], null, null);
    private static readonly IReadOnlyDictionary<string, ServiceVm> _Services = ServicesVm.Lire("application=appsvc|AppSvc");

    // Invariant 13: restarting a service is sent as separate arguments, without a shell, chosen by the system.
    [Test]
    public void Ecriture_WhenRestartingTheApplicationService_ShouldSendSeparateArgumentsWithoutShell()
    {
        var geste = new Geste(GestesVm.RedemarrerService, CatalogueVm.RedemarrerService("pve-1", 104, ServicesVm.Application));

        var linux = CatalogueVm.Ecriture(geste, windows: false, _Services)!;
        var windows = CatalogueVm.Ecriture(geste, windows: true, _Services)!;

        Assert.Multiple(() =>
        {
            Assert.That(linux.Method, Is.EqualTo(HttpMethod.Post));
            Assert.That(linux.Path, Is.EqualTo("nodes/pve-1/qemu/104/agent/exec"));
            Assert.That(linux.Form!.Select(f => f.Value), Is.EqualTo(new[] { "systemctl", "restart", "appsvc" }));
            Assert.That(linux.Form!.All(f => f.Key == "command"), Is.True);
            Assert.That(windows.Form!.Select(f => f.Value).Last(), Is.EqualTo("Restart-Service -Name 'AppSvc'"));
            Assert.That(linux.Form!.Concat(windows.Form!).Select(f => f.Value), Has.None.EqualTo("/bin/sh").And.None.EqualTo("sh").And.None.EqualTo("-c"));
        });
    }

    // Invariant 13: unknown action, service outside the catalog, extra or missing argument, invalid node or VM: refused.
    [TestCase("vm.exec", "application", "pve-1", "104")]
    [TestCase(GestesVm.RedemarrerService, "sshd", "pve-1", "104")]
    [TestCase(GestesVm.RedemarrerService, "application;reboot", "pve-1", "104")]
    [TestCase(GestesVm.RedemarrerService, "application", "../etc", "104")]
    [TestCase(GestesVm.RedemarrerService, "application", "pve-1", "99")]
    [TestCase(GestesVm.RedemarrerService, "application", "pve-1", "104 ")]
    public void Ecriture_WhenOutsideTheCatalogue_ShouldRefuse(string nom, string service, string noeud, string vmid) =>
        Assert.That(CatalogueVm.Ecriture(new Geste(nom,
            [new(GestesVm.Noeud, noeud), new(GestesVm.VmId, vmid), new(GestesVm.Service, service)]), windows: false, _Services), Is.Null);

    [Test]
    public void Ecriture_WhenArgumentsAreNotExactlyTheExpectedOnes_ShouldRefuse()
    {
        var bons = CatalogueVm.RedemarrerService("pve-1", 104, ServicesVm.Application);

        Assert.Multiple(() =>
        {
            Assert.That(CatalogueVm.Ecriture(new Geste(GestesVm.RedemarrerService, [.. bons, new("commande", "id")]), false, _Services), Is.Null);
            Assert.That(CatalogueVm.Ecriture(new Geste(GestesVm.RedemarrerService, bons.Take(2).ToList()), false, _Services), Is.Null);
            Assert.That(CatalogueVm.Ecriture(new Geste(GestesVm.RedemarrerService, [bons[0], bons[1], bons[1]]), false, _Services), Is.Null);
        });
    }

    // File restore and balloon through named, bounded actions.
    [Test]
    public void Ecriture_WhenWritingAFileOrForcingTheBalloon_ShouldTranslateWithinBounds()
    {
        var fichier = CatalogueVm.Ecriture(new Geste(GestesVm.EcrireFichier, CatalogueVm.EcrireFichier("pve-1", 104, "/etc/app.conf", "a=1\n", true)), false, _Services)!;
        var ballon = CatalogueVm.Ecriture(new Geste(GestesVm.Ballon, CatalogueVm.Ballon("pve-1", 104, 2048)), false, _Services)!;

        Assert.Multiple(() =>
        {
            Assert.That(fichier.Path, Is.EqualTo("nodes/pve-1/qemu/104/agent/file-write"));
            Assert.That(fichier.Form, Is.EquivalentTo(new Dictionary<string, string?> { ["file"] = "/etc/app.conf", ["content"] = "a=1\n", ["encode"] = "1" }));
            Assert.That(ballon.Path, Is.EqualTo("nodes/pve-1/qemu/104/monitor"));
            Assert.That(ballon.Form!.Single().Value, Is.EqualTo("balloon 2048"));
            Assert.That(CatalogueVm.Ecriture(new Geste(GestesVm.EcrireFichier,
                CatalogueVm.EcrireFichier("pve-1", 104, "/etc/app.conf", new string('a', CatalogueVm.MaxContenu + 1), false)), false, _Services), Is.Null);
            Assert.That(CatalogueVm.Ecriture(new Geste(GestesVm.EcrireFichier, CatalogueVm.EcrireFichier("pve-1", 104, "/etc/a\nb", "x", false)), false, _Services), Is.Null);
            Assert.That(CatalogueVm.Ecriture(new Geste(GestesVm.Ballon,
                [new(GestesVm.Noeud, "pve-1"), new(GestesVm.VmId, "104"), new(GestesVm.Mo, "1; quit")]), false, _Services), Is.Null);
        });
    }

    // The setting only lets strict names through: nothing that could escape the fixed line of the catalog.
    [TestCase("application=appsvc|AppSvc", 1)]
    [TestCase("application=app svc|AppSvc", 0)]
    [TestCase("application=appsvc|App'; Stop-Computer; '", 0)]
    [TestCase("Application=appsvc|AppSvc ; b=x|X ; c=y", 1)]
    [TestCase("", 0)]
    public void Lire_WhenGivenTheSetting_ShouldKeepOnlyStrictNames(string reglage, int nombre) =>
        Assert.That(ServicesVm.Lire(reglage), Has.Count.EqualTo(nombre));

    [TestCase("win11", true)]
    [TestCase("w2k8", true)]
    [TestCase("l26", false)]
    [TestCase(null, false)]
    public void EstWindows_WhenGivenAnOsType_ShouldReadTheFamily(string? ostype, bool windows) =>
        Assert.That(CatalogueVm.EstWindows(ostype), Is.EqualTo(windows));

    // Reading a file in the VM is a catalog action (GET agent/file-read, path in the query), bounded.
    [Test]
    public void Ecriture_WhenLireFichier_ShouldTargetAgentFileRead()
    {
        var lecture = CatalogueVm.Ecriture(new Geste(GestesVm.LireFichier, CatalogueVm.LireFichier("pve-1", 104, "/etc/app conf")), false, _Services)!;

        Assert.Multiple(() =>
        {
            Assert.That(lecture.Method, Is.EqualTo(HttpMethod.Get));
            Assert.That(lecture.Path, Is.EqualTo("nodes/pve-1/qemu/104/agent/file-read?file=%2Fetc%2Fapp%20conf"));
            Assert.That(ProxmoxPaths.IsSafePath(lecture.Path), Is.True);
            Assert.That(CatalogueVm.Ecriture(new Geste(GestesVm.LireFichier, CatalogueVm.LireFichier("pve-1", 104, "/etc/a\nb")), false, _Services), Is.Null);
            Assert.That(CatalogueVm.Ecriture(new Geste(GestesVm.LireFichier, CatalogueVm.LireFichier("pve-1", 104, new string('a', CatalogueVm.MaxChemin + 1))),
                false, _Services), Is.Null);
        });
    }

    // Reading a file goes through the action veto (arming), like writing it.
    [Test]
    public async Task GesteVmAsync_WhenLireFichier_ShouldAskTheArming()
    {
        var armement = Substitute.For<IArmementZone>();
        armement.VerifierAsync(Arg.Any<Ordre>(), Arg.Any<ProxmoxWrite?>(), Arg.Any<CancellationToken>()).Returns(new RefusArmement(CodesVeto.NonArme, "dc"));
        var geste = new Geste(GestesVm.LireFichier, CatalogueVm.LireFichier("pve-1", 104, "/etc/shadow"));

        var refus = await Veto(armement).GesteVmAsync(Ordre(geste), CatalogueVm.Ecriture(geste, false, _Services)!, CancellationToken.None);

        Assert.That(refus?.Code, Is.EqualTo(CodesVeto.NonArme));
    }

    // Invariant 13: agent/exec, agent/file-write and monitor refused as generic writes.
    [TestCase("nodes/pve-1/qemu/104/agent/exec")]
    [TestCase("/nodes/pve-1/qemu/104/agent/file-write")]
    [TestCase("nodes/pve-1/qemu/104/monitor")]
    [TestCase("nodes/pve-1/qemu/104/agent/EXEC")]
    public async Task EcritureAsync_WhenAGenericWriteTargetsAReservedPath_ShouldRefuse(string chemin)
    {
        var armement = Substitute.For<IArmementZone>();
        var veto = Veto(armement);

        var refus = await veto.EcritureAsync(Ordre(new Ecriture(CibleEcriture.Pve, "POST", chemin, [], 30)), new ProxmoxWrite(HttpMethod.Post, chemin, null),
            CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(refus?.Code, Is.EqualTo(CodesVeto.HorsCatalogue));
            Assert.That(armement.ReceivedCalls(), Is.Empty);
        });
    }

    [Test]
    public async Task EcritureAsync_WhenAGenericWriteTargetsAnOrdinaryPath_ShouldAskTheArming()
    {
        var armement = Substitute.For<IArmementZone>();
        armement.VerifierAsync(Arg.Any<Ordre>(), Arg.Any<ProxmoxWrite?>(), Arg.Any<CancellationToken>()).Returns((RefusArmement?)null);

        var refus = await Veto(armement).EcritureAsync(Ordre(new Ecriture(CibleEcriture.Pve, "POST", "nodes/pve-1/qemu/104/status/reboot", [], 30)),
            new ProxmoxWrite(HttpMethod.Post, "nodes/pve-1/qemu/104/status/reboot", null), CancellationToken.None);

        Assert.That(refus, Is.Null);
    }

    // Under "Production arming by passkey", each free command is signed by passkey, the exact command in the scope.
    [Test]
    public async Task CommandeAsync_WhenAFreeCommandIsNotSigned_ShouldRefuseWithItsExactFingerprint()
    {
        var armement = Substitute.For<IArmementZone>();
        armement.CommandeLibreAsync(Arg.Any<Ordre>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(new RefusArmement(CodesVeto.CommandeNonSignee, "dc-prod"));

        var settings = Substitute.For<IConnecteurSettings>();
        settings.GetBoolean(ZoneSettings.ProductionPasskey).Returns(true);

        var refus = await new Veto(null!, armement, settings, NullLogger.Instance).CommandeAsync(Ordre(GuestRun("id")), NodeSshCommand.GuestRun,
            CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(refus?.Code, Is.EqualTo(CodesVeto.CommandeNonSignee));
            armement.Received(1).CommandeLibreAsync(Arg.Any<Ordre>(), CatalogueVm.EmpreinteCommande("id"), "qemu/104", Arg.Any<CancellationToken>());
            armement.DidNotReceiveWithAnyArgs().VerifierAsync(default!, default, default);
        });
    }

    // WILCO_SCRIPTS_AUTO exempts the script update only, by the system user "wilco (démarrage)" only.
    [Test]
    public async Task CommandeAsync_WhenTheStartupScriptUpdateIsConsented_ShouldPassOnlyThatCommandFromThatAuthor()
    {
        var armement = Substitute.For<IArmementZone>();
        armement.VerifierAsync(Arg.Any<Ordre>(), Arg.Any<ProxmoxWrite?>(), Arg.Any<CancellationToken>()).Returns(new RefusArmement(CodesVeto.NonArme, "dc-prod"));
        var settings = Substitute.For<IConnecteurSettings>();
        var auto = Ordre(new CommandeNoeud(NodeSshRules.Wire(NodeSshCommand.SelfUpdate), "pve1", [])) with
        {
            Emetteur = new Emetteur(ArmingExemptions.ScriptsAutoPrincipal, "wilco (démarrage)", NatureEmetteur.Systeme, null, null)
        };

        var consented = await new Veto(null!, armement, settings, NullLogger.Instance, scriptsAuto: true).CommandeAsync(auto, NodeSshCommand.SelfUpdate, CancellationToken.None);
        var notConsented = await new Veto(null!, armement, settings, NullLogger.Instance).CommandeAsync(auto, NodeSshCommand.SelfUpdate, CancellationToken.None);
        var otherCommand = await new Veto(null!, armement, settings, NullLogger.Instance, scriptsAuto: true).CommandeAsync(auto, NodeSshCommand.Governor, CancellationToken.None);
        var person = await new Veto(null!, armement, settings, NullLogger.Instance, scriptsAuto: true).CommandeAsync(
            auto with { Emetteur = auto.Emetteur with { Nature = NatureEmetteur.Personne } }, NodeSshCommand.SelfUpdate, CancellationToken.None);
        var otherSystem = await new Veto(null!, armement, settings, NullLogger.Instance, scriptsAuto: true).CommandeAsync(
            auto with { Emetteur = auto.Emetteur with { Oid = "system" } }, NodeSshCommand.SelfUpdate, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(consented, Is.Null);
            Assert.That(new[] { notConsented, otherCommand, person, otherSystem }.Select(r => r?.Code), Is.All.EqualTo(CodesVeto.NonArme));
        });
    }

    [Test]
    public async Task CommandeAsync_WhenTheFixedErrorsReadRuns_ShouldNeedOnlyTheArming()
    {
        var armement = Substitute.For<IArmementZone>();
        armement.VerifierAsync(Arg.Any<Ordre>(), Arg.Any<ProxmoxWrite?>(), Arg.Any<CancellationToken>()).Returns((RefusArmement?)null);

        var linux = await Veto(armement).CommandeAsync(Ordre(GuestRun(GuestErrorsRules.Command(false, 50))), NodeSshCommand.GuestRun, CancellationToken.None);
        var windows = await Veto(armement).CommandeAsync(Ordre(GuestRun(GuestErrorsRules.Command(true, 7))), NodeSshCommand.GuestRun, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(linux, Is.Null);
            Assert.That(windows, Is.Null);
            armement.DidNotReceiveWithAnyArgs().CommandeLibreAsync(default!, default!, default, default);
            Assert.That(CatalogueVm.EstLectureErreurs(GuestErrorsRules.Command(false, 50) + "; reboot"), Is.False);
            Assert.That(CatalogueVm.EstLectureErreurs("journalctl -p err -n 5; reboot --no-pager 2>&1"), Is.False);
        });
    }

    // Invariant 5: the scope only covers the command whose fingerprint it carries, for its person and its datacenter.
    [Test]
    public void ConsommerCommande_WhenTheScopeCarriesTheFingerprintAndTheVm_ShouldAcceptOnlyThatCommandOnThatVm()
    {
        var registre = new RegistrePortees(TimeProvider.System);
        var empreinte = CatalogueVm.EmpreinteCommande("systemctl status appsvc");
        var portee = new PorteePasskey("local", "dc-prod", _User.Id, ["1192"], [PorteePasskey.PrefixeCommande + empreinte, "qemu/104"], 1,
            DateTimeOffset.UtcNow.AddMinutes(5), null);
        registre.Enregistrer(portee);
        var ordre = Ordre(GuestRun("systemctl status appsvc"));

        Assert.Multiple(() =>
        {
            Assert.That(portee.EstBienFormee(), Is.True);
            Assert.That(registre.ConsommerCommande(ordre, CatalogueVm.EmpreinteCommande("systemctl stop appsvc"), "qemu/104"), Is.EqualTo(CodesVeto.CommandeNonSignee));
            // One VM per command; the same command signed for VM 104 is not sent to 105, nor without a readable VM.
            Assert.That(registre.ConsommerCommande(ordre, empreinte, "qemu/105"), Is.EqualTo(CodesVeto.CommandeNonSignee));
            Assert.That(registre.ConsommerCommande(ordre, empreinte, null), Is.EqualTo(CodesVeto.CommandeNonSignee));
            Assert.That(GuestCommandRules.GuestOf(GuestCommandRules.Argument(GuestType.Lxc, 201, 30, 1000, "id")), Is.EqualTo("lxc/201"));
            Assert.That(registre.ConsommerCommande(ordre with { Emetteur = ordre.Emetteur with { Oid = "user:bob" } }, empreinte, "qemu/104"),
                Is.EqualTo(CodesVeto.CommandeNonSignee));
            Assert.That(registre.ConsommerCommande(ordre, empreinte, "qemu/104"), Is.Null);
            Assert.That(registre.ConsommerCommande(ordre with { Emetteur = ordre.Emetteur with { NumeroOperation = "11921.26A-2" } }, empreinte, "qemu/104"),
                Is.EqualTo(CodesPasskey.PorteeDepassee));
            Assert.That(portee.Couvre(ordre, new ProxmoxWrite(HttpMethod.Post, "nodes/pve-1/qemu/104/status/stop", null), DateTimeOffset.UtcNow), Is.False);
            Assert.That((portee with { Cibles = ["commande/ABC"] }).EstBienFormee(), Is.False);
        });
    }

    // Without a passkey, a free command is refused even when armed by code, on any datacenter.
    [Test]
    public async Task CommandeLibreAsync_WhenOnlyArmedByCode_ShouldRefuse()
    {
        var settings = Substitute.For<ISettingsService>();
        settings.GetInteger(SecuritySettings.ArmingMinutes).Returns(30);
        var arming = new ArmingService(TimeProvider.System, settings);
        var test = TestData.Datacenter("dc-prod") with { Protection = DatacenterProtection.Test };
        var datacenters = Substitute.For<IDatacenterRepository>();
        datacenters.GetAsync("dc-prod", Arg.Any<CancellationToken>()).Returns(test);
        var armement = new ArmementCoeur(arming, Substitute.For<ITokenArmingGrants>(), datacenters, Substitute.For<IPbsServerRepository>(), null,
            new RegistrePortees(TimeProvider.System), settings);
        arming.Arm(_User.Id, test);
        using var ouverte = armement.Ouvrir(_User, test);

        var refus = await armement.CommandeLibreAsync(Ordre(GuestRun("id")) with { Portee = ouverte.Id }, CatalogueVm.EmpreinteCommande("id"), "qemu/104",
            CancellationToken.None);

        Assert.That(refus?.Code, Is.EqualTo(CodesVeto.CommandeNonSignee));
    }

    // Invariants 22 and 23: the portal's service restart becomes a catalog action, service set by the core.
    [Test]
    public void VersGeste_WhenThePortalAsksToRestartTheService_ShouldBuildTheCatalogueGesture()
    {
        var geste = JugeDemandes.VersGeste(GestePortail.RedemarrerService, new CibleClient("alpha", "dc-prod", 104));

        Assert.Multiple(() =>
        {
            Assert.That(geste.Nom, Is.EqualTo(GestesVm.RedemarrerService));
            Assert.That(geste.Arguments.Single(a => a.Nom == GestesVm.Service).Valeur, Is.EqualTo(ServicesVm.Application));
            Assert.That(JugeDemandes.Permis("redemarrerservice"), Is.EquivalentTo(new[] { GestePortail.RedemarrerService }));
        });
    }

    private static Veto Veto(IArmementZone armement) =>
        new(null!, armement, Substitute.For<IConnecteurSettings>(), NullLogger.Instance);

    private static CommandeNoeud GuestRun(string commande) =>
        new(NodeSshRules.Wire(NodeSshCommand.GuestRun), "pve-1", [GuestCommandRules.Argument(GuestType.Qemu, 104, 30, 1000, commande)!]);

    private static Ordre Ordre(CorpsOrdre corps)
    {
        var now = DateTimeOffset.UtcNow;
        return new Ordre(VersionsContrat.Courante, NumeroOrdre.Nouveau(), now, now.AddSeconds(30), "local", "dc-prod",
            new Emetteur(_User.Id, _User.Email, NatureEmetteur.Personne, null, "11921.26A-1"), "portee-1", corps);
    }
}
