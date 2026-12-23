using System.Text;
using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Portail;
using Wilco.Api.Services;
using Wilco.Api.Tests.Support;
using Wilco.Contrats;

namespace Wilco.Api.Tests.Portail;

[TestFixture]
public sealed class VuesPortailTests
{
    private static readonly DateTimeOffset _Maintenant = new(2026, 11, 2, 12, 0, 0, TimeSpan.Zero);
    private static readonly IdentifiantsOpaques _Ids = new(new byte[32]);

    internal static ClientDto Client(string code, string dc = "dc1", bool actif = true) =>
        new() { Code = code, Name = code.ToUpperInvariant(), DatacenterId = dc, Pool = code, Active = actif };

    internal static GuestSummary Vm(int vmId, string? pool, string dc = "dc1", bool modele = false) => new()
    {
        DatacenterId = dc, DatacenterName = "Prod 1", VmId = vmId, Name = $"srv{vmId - 100}", Node = "pve1", Status = GuestStatuses.Running,
        CpuUsage = 0.25, MemUsed = 1, MemTotal = 4, UptimeSeconds = 60, Pool = pool, IsTemplate = modele,
    };

    internal static (PousseeVues, IReadOnlyDictionary<string, CibleClient>) Construire() =>
        VuesPortail.Construire([
            new ClientPortail(Client("alpha"), [Vm(101, "alpha"), Vm(102, "beta"), Vm(103, "alpha", modele: true), Vm(104, null)]),
            new ClientPortail(Client("beta"), [Vm(101, "alpha"), Vm(102, "beta")]),
            new ClientPortail(Client("gamma", actif: false), [Vm(105, "gamma")]),
        ], _Ids, _Maintenant);

    [Test]
    public void Construire_WhenClientsShareDatacenter_ShouldKeepOnlyOwnPoolWithoutTemplates()
    {
        var (poussee, _) = Construire();

        Assert.Multiple(() =>
        {
            Assert.That(poussee.Vues.Select(v => v.Client), Is.EqualTo(new[] { "alpha", "beta" }));
            Assert.That(poussee.Vues[0].Serveurs.Select(s => s.Nom), Is.EqualTo(new[] { "srv1" }));
            Assert.That(poussee.Vues[1].Serveurs.Select(s => s.Nom), Is.EqualTo(new[] { "srv2" }));
            Assert.That(poussee.Vues[0].Serveurs[0].Cpu, Is.EqualTo(25));
        });
    }

    [Test]
    public void Construire_WhenPushed_ShouldCarryNeitherVmNumberNorDatacenter()
    {
        var (poussee, carte) = Construire();
        var json = Encoding.UTF8.GetString(SerialisationSync.Ecrire(poussee));

        Assert.Multiple(() =>
        {
            Assert.That(json, Does.Not.Contain("dc1").And.Not.Contain("101").And.Not.Contain("vmid").And.Not.Contain("Prod 1").And.Not.Contain("pve1"));
            Assert.That(carte.Keys, Has.All.Matches<string>(RegleSync.EstIdServeur));
            Assert.That(_Ids.Pour("dc1", 101), Is.Not.EqualTo(_Ids.Pour("dc2", 101)));
        });
    }

    [Test]
    public void Construire_WhenServersAreClassedAndMeasured_ShouldPushEnvironmentRoleCapacityAndPartner()
    {
        var classes = new Dictionary<int, Wilco.Api.Services.ServerClass> { [101] = new(ServerEnvironment.Production, ServerRole.Database) };
        var app = Vm(102, "alpha") with { Tags = ["Application"] };
        var (poussee, _) = VuesPortail.Construire([new ClientPortail(Client("alpha"), [Vm(101, "alpha"), app], null, classes,
            vm => vm == 101 ? new ServerCapacity(40, 100, 55, 50, 80, 95,
                [.. Enumerable.Range(0, 60).Select(i => new UsagePoint(_Maintenant.AddMinutes(-i), i, 1))], [new UsagePoint(_Maintenant, 80, 95)]) : null,
            "delta", "Delta Conseil")], _Ids, _Maintenant, seuils: new SeuilsCapacite(85, 95, 90, 100, 80, 95));
        var relue = (PousseeVues)SerialisationSync.Lire(SerialisationSync.Ecrire(poussee))!;
        var vue = relue.Vues.Single();
        var db = vue.Serveurs.Single(s => s.Nom == "srv1");
        var web = vue.Serveurs.Single(s => s.Nom == "srv2");

        Assert.Multiple(() =>
        {
            Assert.That(vue.Partenaire, Is.EqualTo("delta"));
            Assert.That((db.Environnement, db.Role), Is.EqualTo((EnvironnementServeur.Production, RoleServeur.BaseDeDonnees)));
            Assert.That(db.Capacite! with { Points24h = null, Points30j = null }, Is.EqualTo(new CapaciteServeur(40, 100, 55, 50, 80, 95)));
            // Bounded curves (link message size), Health thresholds and partner name pushed with the view.
            Assert.That((db.Capacite!.Points24h!.Count, db.Capacite.Points30j!.Single().Ram), Is.EqualTo((RegleSync.Points24hMax, (double?)95)));
            Assert.That((vue.NomPartenaire, vue.Seuils), Is.EqualTo(("Delta Conseil", new SeuilsCapacite(85, 95, 90, 100, 80, 95))));
            Assert.That((web.Environnement, web.Role, web.Capacite), Is.EqualTo(((EnvironnementServeur?)null, RoleServeur.Application, (CapaciteServeur?)null)));
        });
    }
}

[TestFixture]
public sealed class JugeDemandesTests
{
    private static readonly DateTimeOffset _Maintenant = new(2026, 11, 2, 12, 0, 0, TimeSpan.Zero);
    private static readonly IReadOnlySet<GestePortail> _Tous = JugeDemandes.Permis("demarrer,arreter,redemarrer");

    private static (DemandePortail Demande, IReadOnlyDictionary<string, CibleClient> Carte) Demande(string client, int vm, GestePortail geste = GestePortail.Demarrer,
        DateTimeOffset? emise = null)
    {
        var (_, carte) = VuesPortailTests.Construire();
        var serveur = carte.Single(c => c.Value.VmId == vm).Key;
        return (new DemandePortail(Guid.NewGuid().ToString("D"), client, serveur, geste, "jean@alpha", emise ?? _Maintenant), carte);
    }

    [Test]
    public void Juger_WhenServerBelongsToAnotherClient_ShouldRefuse()
    {
        var (demande, carte) = Demande("alpha", 102);

        var jugement = JugeDemandes.Juger(demande, carte, _Tous, _Maintenant, TimeSpan.FromMinutes(10));

        Assert.Multiple(() =>
        {
            Assert.That(jugement.Issue, Is.EqualTo(new IssueDemande(demande.Id, StatutDemande.Refusee, CodesDemande.ServeurInconnu)));
            Assert.That(jugement.Cible, Is.Null);
        });
    }

    [Test]
    public void Juger_WhenClientUnknownGestureForbiddenExpiredOrMalformed_ShouldRefuseWithCode()
    {
        var (bonne, carte) = Demande("alpha", 101);
        var permisDemarrer = JugeDemandes.Permis("demarrer");

        Assert.Multiple(() =>
        {
            Assert.That(JugeDemandes.Juger(bonne with { Client = "inconnu" }, carte, _Tous, _Maintenant, TimeSpan.FromMinutes(10)).Issue.Code,
                Is.EqualTo(CodesDemande.ClientInconnu));
            Assert.That(JugeDemandes.Juger(bonne with { Geste = GestePortail.Arreter }, carte, permisDemarrer, _Maintenant, TimeSpan.FromMinutes(10)).Issue.Code,
                Is.EqualTo(CodesDemande.GesteInterdit));
            Assert.That(JugeDemandes.Juger(bonne with { Emise = _Maintenant.AddMinutes(-11) }, carte, _Tous, _Maintenant, TimeSpan.FromMinutes(10)).Issue.Code,
                Is.EqualTo(CodesDemande.Expiree));
            Assert.That(JugeDemandes.Juger(bonne with { Serveur = "101" }, carte, _Tous, _Maintenant, TimeSpan.FromMinutes(10)).Issue.Code,
                Is.EqualTo(CodesDemande.Format));
            Assert.That(JugeDemandes.Juger(bonne with { Geste = (GestePortail)99 }, carte, _Tous, _Maintenant, TimeSpan.FromMinutes(10)).Issue.Code,
                Is.EqualTo(CodesDemande.Format));
        });
    }

    [Test]
    public void Juger_WhenRequestValid_ShouldBecomeCatalogGestureNeverWrite()
    {
        var (demande, carte) = Demande("alpha", 101, GestePortail.Redemarrer);

        var jugement = JugeDemandes.Juger(demande, carte, _Tous, _Maintenant, TimeSpan.FromMinutes(10));

        Assert.Multiple(() =>
        {
            Assert.That(jugement.Issue.Statut, Is.EqualTo(StatutDemande.Acceptee));
            Assert.That(jugement.Cible, Is.EqualTo(new CibleClient("alpha", "dc1", 101)));
            Assert.That(jugement.Geste, Is.TypeOf<Geste>().And.Not.InstanceOf<Ecriture>());
            Assert.That(jugement.Geste!.Nom, Is.EqualTo("vm.redemarrer"));
        });
    }

    [Test]
    public void Lire_WhenRequestCarriesFreeField_ShouldBeRefusedByCore()
    {
        const string json = """
            {"type":"demandes","demandes":[{"id":"6f1c1b1e-0000-4000-8000-000000000001","client":"alpha","serveur":"AAAAAAAAAAAAAAAAAAAAAA",
            "geste":"Demarrer","personne":"jean","emise":"2026-11-02T12:00:00Z","arguments":"--force"}]}
            """;
        const string inconnu = """
            {"type":"demandes","demandes":[{"id":"6f1c1b1e-0000-4000-8000-000000000001","client":"alpha","serveur":"AAAAAAAAAAAAAAAAAAAAAA",
            "geste":"Supprimer","personne":"jean","emise":"2026-11-02T12:00:00Z"}]}
            """;

        Assert.Multiple(() =>
        {
            Assert.That(SerialisationSync.Lire(Encoding.UTF8.GetBytes(json)), Is.Null);
            Assert.That(SerialisationSync.Lire(Encoding.UTF8.GetBytes(inconnu)), Is.Null);
        });
    }

    [Test]
    public void Permis_WhenSettingHasUnknownNames_ShouldIgnoreThem()
    {
        Assert.That(JugeDemandes.Permis(" Demarrer , supprimer,,7"), Is.EquivalentTo(new[] { GestePortail.Demarrer }));
    }
}

[TestFixture]
public sealed class CoeurSyncTests
{
    private static readonly IReadOnlySet<GestePortail> _Tous = JugeDemandes.Permis("demarrer,arreter,redemarrer");

    [Test]
    public async Task TraiterAsync_WhenSameRequestComesTwice_ShouldExecuteOnce()
    {
        var executeur = Substitute.For<IExecuteurGestesPortail>();
        var coeur = new CoeurSync(executeur, TimeProvider.System, NullLogger<CoeurSync>.Instance);
        var (_, carte) = VuesPortailTests.Construire();
        var demande = new DemandePortail(Guid.NewGuid().ToString("D"), "alpha", carte.Single(c => c.Value.VmId == 101).Key, GestePortail.Demarrer, "jean",
            DateTimeOffset.UtcNow);

        var premiere = await coeur.TraiterAsync(new DemandesPortail([demande]), carte, _Tous, TimeSpan.FromMinutes(10), CancellationToken.None);
        var seconde = await coeur.TraiterAsync(new DemandesPortail([demande]), carte, _Tous, TimeSpan.FromMinutes(10), CancellationToken.None);

        await executeur.Received(1).ExecuterAsync(demande, new CibleClient("alpha", "dc1", 101), Arg.Is<Geste>(g => g.Nom == "vm.demarrer"),
            Arg.Any<CancellationToken>());
        Assert.That(seconde, Is.EqualTo(premiere).Using<IssuesDemandes>((a, b) => a.Issues.SequenceEqual(b.Issues)));
    }

    [Test]
    public async Task TraiterAsync_WhenOtherClientsServerOrExecutorRefuses_ShouldNotExecuteAndReportRefusal()
    {
        var executeur = Substitute.For<IExecuteurGestesPortail>();
        executeur.ExecuterAsync(default!, default!, default!, default).ReturnsForAnyArgs(CodesDemande.Indisponible);
        var coeur = new CoeurSync(executeur, TimeProvider.System, NullLogger<CoeurSync>.Instance);
        var (_, carte) = VuesPortailTests.Construire();
        var autre = new DemandePortail(Guid.NewGuid().ToString("D"), "alpha", carte.Single(c => c.Value.VmId == 102).Key, GestePortail.Arreter, "jean",
            DateTimeOffset.UtcNow);
        var sienne = autre with { Id = Guid.NewGuid().ToString("D"), Serveur = carte.Single(c => c.Value.VmId == 101).Key };

        var issues = await coeur.TraiterAsync(new DemandesPortail([autre, sienne]), carte, _Tous, TimeSpan.FromMinutes(10), CancellationToken.None);

        Assert.That(issues.Issues.Select(i => (i.Statut, i.Code)),
            Is.EqualTo(new[] { (StatutDemande.Refusee, CodesDemande.ServeurInconnu), (StatutDemande.Refusee, CodesDemande.Indisponible) }));
        await executeur.Received(1).ExecuterAsync(sienne, Arg.Any<CibleClient>(), Arg.Any<Geste>(), Arg.Any<CancellationToken>());
    }

    [Test]
    public async Task EchangerAsync_WhenPortalAnswersWithRequests_ShouldPushViewThenSendIssues()
    {
        var lien = Substitute.For<IPortailSync>();
        var (poussee, carte) = VuesPortailTests.Construire();
        var demande = new DemandePortail(Guid.NewGuid().ToString("D"), "beta", carte.Single(c => c.Value.VmId == 101).Key, GestePortail.Demarrer, "jean",
            DateTimeOffset.UtcNow);
        lien.EnvoyerAsync(poussee, Arg.Any<CancellationToken>()).Returns(new DemandesPortail([demande]));
        lien.EnvoyerAsync(Arg.Any<IssuesDemandes>(), Arg.Any<CancellationToken>()).Returns(new DemandesPortail([]));
        var coeur = new CoeurSync(Substitute.For<IExecuteurGestesPortail>(), TimeProvider.System, NullLogger<CoeurSync>.Instance);

        await SynchroPortail.EchangerAsync(lien, poussee, carte, coeur, _Tous, TimeSpan.FromMinutes(10), CancellationToken.None);

        await lien.Received(1).EnvoyerAsync(Arg.Is<IssuesDemandes>(m => m.Issues.Single().Code == CodesDemande.ServeurInconnu), Arg.Any<CancellationToken>());
    }

    [Test]
    public async Task Pousser_WhenViewUnchanged_ShouldNotSend()
    {
        var lien = Substitute.For<IPortailSync>();
        lien.EnvoyerAsync(Arg.Any<MessageSync>(), Arg.Any<CancellationToken>()).Returns(new DemandesPortail([]));
        var (poussee, carte) = VuesPortailTests.Construire();
        var coeur = new CoeurSync(Substitute.For<IExecuteurGestesPortail>(), TimeProvider.System, NullLogger<CoeurSync>.Instance);
        var filtre = new FiltrePoussee();

        await SynchroPortail.EchangerAsync(lien, poussee, carte, coeur, _Tous, TimeSpan.FromMinutes(10), CancellationToken.None, filtre);
        // Same view, issued later: only the confirmation is sent.
        var plusTard = poussee with { Emise = poussee.Emise.AddSeconds(5) };
        await SynchroPortail.EchangerAsync(lien, plusTard, carte, coeur, _Tous, TimeSpan.FromMinutes(10), CancellationToken.None, filtre);

        await lien.Received(1).EnvoyerAsync(Arg.Any<PousseeVues>(), Arg.Any<CancellationToken>());
        await lien.Received(1).EnvoyerAsync(Arg.Is<IssuesDemandes>(m => m.Issues.Count == 0), Arg.Any<CancellationToken>());
    }

    [Test]
    public void Choisir_WhenUnchangedLongerThanFullPush_ShouldResend()
    {
        var (poussee, _) = VuesPortailTests.Construire();
        var filtre = new FiltrePoussee(() => TimeSpan.FromMinutes(10));
        var avant = poussee with { Emise = poussee.Emise.AddMinutes(9) };
        var apres = poussee with { Emise = poussee.Emise.AddMinutes(10) };

        Assert.Multiple(() =>
        {
            Assert.That(filtre.Choisir(poussee), Is.SameAs(poussee));
            Assert.That(filtre.Choisir(avant), Is.InstanceOf<IssuesDemandes>());
            // 10 min without change: the whole view is sent again ("Powered on since" up to date), then the delay starts over from there.
            Assert.That(filtre.Choisir(apres), Is.SameAs(apres));
            Assert.That(filtre.Choisir(apres with { Emise = apres.Emise.AddMinutes(1) }), Is.InstanceOf<IssuesDemandes>());
        });
    }

    [Test]
    public void Choisir_WhenViewChangesOrNewLink_ShouldSendFullView()
    {
        var (poussee, _) = VuesPortailTests.Construire();
        var filtre = new FiltrePoussee();
        var modifiee = poussee with { Vues = [poussee.Vues[0] with { Nom = "Autre nom" }, .. poussee.Vues.Skip(1)] };

        Assert.Multiple(() =>
        {
            Assert.That(filtre.Choisir(poussee), Is.SameAs(poussee));
            Assert.That(filtre.Choisir(modifiee), Is.SameAs(modifiee));
            Assert.That(new FiltrePoussee().Choisir(modifiee), Is.SameAs(modifiee));
        });
    }

    [Test]
    public async Task TraiterAsync_WhenFirstServerIsSlow_ShouldStillStartOtherServersAndKeepOrder()
    {
        var executeur = Substitute.For<IExecuteurGestesPortail>();
        var barriere = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        executeur.ExecuterAsync(Arg.Any<DemandePortail>(), Arg.Is<CibleClient>(c => c.Client == "alpha"), Arg.Any<Geste>(), Arg.Any<CancellationToken>())
            .Returns(_ => barriere.Task);
        executeur.ExecuterAsync(Arg.Any<DemandePortail>(), Arg.Is<CibleClient>(c => c.Client == "beta"), Arg.Any<Geste>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<string?>(null));
        var coeur = new CoeurSync(executeur, TimeProvider.System, NullLogger<CoeurSync>.Instance);
        var (_, carte) = VuesPortailTests.Construire();
        var lente = new DemandePortail(Guid.NewGuid().ToString("D"), "alpha", carte.Single(c => c.Value is { Client: "alpha", VmId: 101 }).Key,
            GestePortail.Demarrer, "jean", DateTimeOffset.UtcNow);
        var rapide = new DemandePortail(Guid.NewGuid().ToString("D"), "beta", carte.Single(c => c.Value is { Client: "beta", VmId: 102 }).Key,
            GestePortail.Demarrer, "paul", DateTimeOffset.UtcNow);

        var traitement = coeur.TraiterAsync(new DemandesPortail([lente, rapide]), carte, _Tous, TimeSpan.FromMinutes(10), CancellationToken.None);
        for (var i = 0; i < 100 && executeur.ReceivedCalls().Count(c => c.GetMethodInfo().Name == nameof(IExecuteurGestesPortail.ExecuterAsync)) < 2; i++)
            await Task.Delay(20);

        Assert.That(traitement.IsCompleted, Is.False);
        await executeur.Received(1).ExecuterAsync(rapide, Arg.Any<CibleClient>(), Arg.Any<Geste>(), Arg.Any<CancellationToken>());
        barriere.SetResult(CodesDemande.Echec);
        var issues = await traitement;
        Assert.That(issues.Issues.Select(i => (i.Id, i.Code)), Is.EqualTo(new[] { (lente.Id, (string?)CodesDemande.Echec), (rapide.Id, null) }));
    }
}

public sealed class SynchroPortailLienTests
{
    private static SynchroPortail Synchro(Func<OptionsLienPortail, CancellationToken, Task<PortailSyncWebSocket>> ouvrir)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Portail:Adresse"] = "wss://portail.test:8446/sync",
            ["Portail:Certificat"] = "coeur.crt",
            ["Portail:Cle"] = "coeur.key",
            ["Portail:EmpreintesPortail"] = "AA",
            ["Encryption:MasterKey"] = Convert.ToBase64String(new byte[32]),
        }).Build();
        var coeur = new CoeurSync(Substitute.For<IExecuteurGestesPortail>(), TimeProvider.System, NullLogger<CoeurSync>.Instance);
        return new SynchroPortail(configuration, Substitute.For<IClientRegistry>(), Substitute.For<IDatacenterRepository>(),
            Substitute.For<IInventoryService>(), Substitute.For<ISettingsService>(), coeur, TimeProvider.System, NullLogger<SynchroPortail>.Instance,
            Substitute.For<IClientState>()) { Ouvrir = ouvrir };
    }

    [Test]
    public async Task LireClients_WhenOneDatacenterIsUnreachable_ShouldStillPushTheOthersAndKeepItsLastList()
    {
        var registre = Substitute.For<IClientRegistry>();
        registre.GetAllAsync(Arg.Any<CancellationToken>()).Returns([VuesPortailTests.Client("alpha", "dc1"), VuesPortailTests.Client("beta", "dc2")]);
        var dcs = Substitute.For<IDatacenterRepository>();
        var dc1 = TestData.Datacenter("dc1");
        var dc2 = TestData.Datacenter("dc2");
        dcs.GetAsync("dc1", Arg.Any<CancellationToken>()).Returns(dc1);
        dcs.GetAsync("dc2", Arg.Any<CancellationToken>()).Returns(dc2);
        dcs.GetAllAsync(Arg.Any<CancellationToken>()).Returns([dc1, dc2]);
        var inventaire = Substitute.For<IInventoryService>();
        var lus = 0;
        inventaire.GetGuestsAsync(dc1, Arg.Any<CancellationToken>()).Returns(_ => Interlocked.Increment(ref lus) == 1
            ? [VuesPortailTests.Vm(101, "alpha")]
            : throw ApiException.NotFound("injoignable"));
        inventaire.GetGuestsAsync(dc2, Arg.Any<CancellationToken>()).Returns([VuesPortailTests.Vm(201, "beta", "dc2")]);
        var etat = Substitute.For<IClientState>();
        etat.GetCopiesAsync(Arg.Any<DatacenterRecord>(), Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns([]);
        var coeur = new CoeurSync(Substitute.For<IExecuteurGestesPortail>(), TimeProvider.System, NullLogger<CoeurSync>.Instance);
        using var synchro = new SynchroPortail(new ConfigurationBuilder().Build(), registre, dcs, inventaire, Substitute.For<ISettingsService>(), coeur,
            TimeProvider.System, NullLogger<SynchroPortail>.Instance, etat);

        await synchro.LireClientsAsync(CancellationToken.None);
        var seconde = await synchro.LireClientsAsync(CancellationToken.None);

        var alpha = seconde.Single(c => c.Client.Code == "alpha");
        var beta = seconde.Single(c => c.Client.Code == "beta");
        Assert.Multiple(() =>
        {
            Assert.That(beta.Invites.Select(g => g.VmId), Is.EqualTo(new[] { 201 }), "l'autre datacenter est poussé");
            Assert.That(beta.LueLe, Is.Null);
            Assert.That(alpha.Invites.Select(g => g.VmId), Is.EqualTo(new[] { 101 }), "dernière liste connue");
            Assert.That(alpha.LueLe, Is.Not.Null, "marquée pas à jour");
        });
    }

    [Test]
    public async Task ExecuteAsync_WhenTheLinkThrowsOperationCanceledWhileTheHostRuns_ShouldReopenTheLink()
    {
        var seconde = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var essais = 0;
        using var synchro = Synchro(async (_, ct) =>
        {
            if (Interlocked.Increment(ref essais) == 1)
                throw new TaskCanceledException("délai");
            seconde.TrySetResult();
            await Task.Delay(Timeout.Infinite, ct);
            throw new InvalidOperationException();
        });

        await synchro.StartAsync(CancellationToken.None);
        var fini = await Task.WhenAny(seconde.Task, Task.Delay(TimeSpan.FromSeconds(20)));
        var tourne = synchro.ExecuteTask is { IsCompleted: false };
        await synchro.StopAsync(CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(fini, Is.SameAs(seconde.Task), "le lien doit être rouvert");
            Assert.That(tourne, Is.True, "la synchro ne doit pas s'arrêter");
        });
    }

    [Test]
    public async Task ExecuteAsync_WhenTheHostStops_ShouldEndWithoutError()
    {
        var ouvert = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var synchro = Synchro(async (_, ct) =>
        {
            ouvert.TrySetResult();
            await Task.Delay(Timeout.Infinite, ct);
            throw new InvalidOperationException();
        });

        await synchro.StartAsync(CancellationToken.None);
        await ouvert.Task.WaitAsync(TimeSpan.FromSeconds(20));
        await synchro.StopAsync(CancellationToken.None);

        Assert.That(synchro.ExecuteTask!.IsCompleted, Is.True);
        Assert.That(synchro.ExecuteTask.IsFaulted, Is.False);
    }
}
