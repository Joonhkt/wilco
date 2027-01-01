using Entities.Localization;
using Entities.Models;
using Entities.Settings;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;
using Wilco.Api.Tests.Support;
using Wilco.Connecteur;
using Wilco.Connecteur.Proxmox;
using Wilco.Connecteur.Zone;
using Wilco.Connecteur.Zone.Passkeys;
using Wilco.Contrats;
using static Wilco.Api.Tests.Passkeys.PasskeysDistantTests;

namespace Wilco.Api.Tests.Passkeys;

/// <summary>
///     Remote connector: revocation of scopes by the core, offline window, scopes of scheduled jobs.
/// </summary>
[TestFixture]
public sealed class RevocationsDistantTests
{
    private const string Alice = "oid-alice";
    private StockPasskeysMemoire _Confiance = null!;
    private IConnecteurSettings _Reglages = null!;
    private Horloge _Temps = null!;
    private string _Dossier = null!;

    [SetUp]
    public async Task SetUp()
    {
        _Confiance = new StockPasskeysMemoire();
        await _Confiance.EcrireAsync(Passkey("pk-alice", Alice, false), CancellationToken.None);
        _Reglages = Substitute.For<IConnecteurSettings>();
        _Reglages.GetBoolean(ZoneSettings.ProductionPasskey).Returns(true);
        _Reglages.GetInteger(ZoneSettings.PasskeyOfflineMinutes).Returns(60);
        _Temps = new Horloge(DateTimeOffset.UtcNow);
        _Dossier = Directory.CreateTempSubdirectory("wilco-revocations-").FullName;
    }

    [TearDown]
    public void TearDown() => Directory.Delete(_Dossier, true);

    // Setting off, a received revocation makes nothing acceptable (any non-exempt write refused, as before).
    [Test]
    public async Task VerifierAsync_WhenSwitchOffAndRevocationReceived_ShouldStillRefuseAsBefore()
    {
        _Reglages.GetBoolean(ZoneSettings.ProductionPasskey).Returns(false);
        using var armement = Armement();
        var preuve = Preuve(Portee());

        await armement.RevoquerAsync([new PorteeRevoquee(new string('a', 64), _Temps.GetUtcNow().AddHours(1))], CancellationToken.None);
        var refus = await armement.VerifierAsync(Ordre(preuve), Reboot(104), CancellationToken.None);

        Assert.That(refus?.Code, Is.EqualTo(CodesVeto.NonArme));
    }

    // Disarming revokes the scopes signed on screen (not the series of a job); the person gone, everything (series included).
    [Test]
    public void Annuler_WhenCoreDisarmsOrPersonLeaves_ShouldRaiseTheSignedScopesToRevoke()
    {
        var registre = new RegistrePortees(_Temps);
        var revoquees = new List<PorteePasskey>();
        registre.Revoquees += revoquees.AddRange;
        var ecran = PreuvePortee.De(Preuve(Portee()));
        var serie = PreuvePortee.De(Preuve(Portee(job: "plan:1")));
        registre.Enregistrer(ecran.Portee, ecran);
        registre.EnregistrerPourJob(serie.Portee, "job-1", _Temps.GetUtcNow().AddMinutes(10), serie);

        registre.Annuler(Alice, "dc-prod");
        var apresDesarmement = revoquees.ToList();
        registre.EnregistrerPourJob(serie.Portee, "job-2", _Temps.GetUtcNow().AddMinutes(10), serie);
        registre.RevoquerPersonne(Alice);

        Assert.Multiple(() =>
        {
            Assert.That(apresDesarmement, Is.EqualTo(new[] { ecran.Portee }));
            Assert.That(revoquees.Skip(1), Is.EqualTo(new[] { serie.Portee }), "personne partie : la série du job est révoquée aussi");
        });
    }

    // Revoked scope refused (screen, token, job), and still after a restart (file).
    [Test]
    public async Task VerifierAsync_WhenScopeIsRevoked_ShouldRefuseEveryKindEvenAfterRestart()
    {
        var ecran = Preuve(Portee());
        var jeton = Preuve(Portee(job: "jeton:abc", gestes: ["11"]));
        var job = Preuve(Portee(job: "plan:abc"));
        var avant = Armement(fichier: true);
        await avant.RevoquerAsync([.. new[] { ecran, jeton, job }.Select(p => Revoquee(p))], CancellationToken.None);
        avant.Dispose();

        using var apres = Armement(fichier: true);
        var refusEcran = await apres.VerifierAsync(Ordre(ecran), Reboot(104), CancellationToken.None);
        var refusJeton = await apres.VerifierAsync(Ordre(jeton), Reboot(104), CancellationToken.None);
        var refusJob = await apres.VerifierAsync(Ordre(job, run: "job-1"), Reboot(104), CancellationToken.None);
        var autre = await apres.VerifierAsync(Ordre(Preuve(Portee(nombre: 2))), Reboot(104), CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(refusEcran?.Code, Is.EqualTo(CodesPasskey.PorteeRevoquee));
            Assert.That(refusJeton?.Code, Is.EqualTo(CodesPasskey.PorteeRevoquee));
            Assert.That(refusJob?.Code, Is.EqualTo(CodesPasskey.PorteeRevoquee));
            Assert.That(autre, Is.Null, "une portée non révoquée passe");
        });
    }

    // Outage longer than the offline window, every scope seen before is revoked; short outage, nothing.
    [Test]
    public async Task LienOuvertAsync_WhenOfflineLongerThanTheWindow_ShouldRevokeEveryScopeSeenBefore()
    {
        using var armement = Armement(fichier: true);
        var courte = Preuve(Portee(job: "jeton:court", gestes: ["11"], nombre: 5, fin: _Temps.GetUtcNow().AddDays(1)));
        var longue = Preuve(Portee(job: "jeton:long", gestes: ["11"], nombre: 5, fin: _Temps.GetUtcNow().AddDays(1)));
        await armement.LienOuvertAsync(CancellationToken.None);
        Assert.That(await armement.VerifierAsync(Ordre(courte, numero: "11131.26A-1"), Reboot(104), CancellationToken.None), Is.Null);
        await armement.LienFermeAsync(CancellationToken.None);
        _Temps.Avancer(TimeSpan.FromMinutes(30));
        await armement.LienOuvertAsync(CancellationToken.None);
        var apresCourte = await armement.VerifierAsync(Ordre(courte, numero: "11131.26A-2"), Reboot(104), CancellationToken.None);
        Assert.That(await armement.VerifierAsync(Ordre(longue, numero: "11131.26A-1"), Reboot(104), CancellationToken.None), Is.Null);
        await armement.LienFermeAsync(CancellationToken.None);
        _Temps.Avancer(TimeSpan.FromMinutes(61));
        await armement.LienOuvertAsync(CancellationToken.None);
        var apresLongue = await armement.VerifierAsync(Ordre(longue, numero: "11131.26A-2"), Reboot(104), CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(apresCourte, Is.Null);
            Assert.That(apresLongue?.Code, Is.EqualTo(CodesPasskey.PorteeRevoquee));
        });
    }

    // Contact noted during the link; a sudden stop after 3 h of open link is not a long outage.
    [Test]
    public async Task LienOuvertAsync_WhenConnectorCrashesAfterALongOpenLink_ShouldNotRevokeTheSeenScopes()
    {
        var preuve = Preuve(Portee(job: "jeton:long", gestes: ["11"], nombre: 5, fin: _Temps.GetUtcNow().AddDays(1)));
        using (var avant = Armement(fichier: true))
        {
            await avant.LienOuvertAsync(CancellationToken.None);
            Assert.That(await avant.VerifierAsync(Ordre(preuve, numero: "11131.26A-1"), Reboot(104), CancellationToken.None), Is.Null);
            for (var i = 0; i < 18; i++)
            {
                _Temps.Avancer(TimeSpan.FromMinutes(10));
                _Temps.Battre();
                await avant.DernierBattement;
            }
        }

        // Sudden stop: neither LienFermeAsync nor end contact; back 2 min later.
        _Temps.Avancer(TimeSpan.FromMinutes(2));
        using var apres = Armement(fichier: true);
        await apres.LienOuvertAsync(CancellationToken.None);

        Assert.That(await apres.VerifierAsync(Ordre(preuve, numero: "11131.26A-2"), Reboot(104), CancellationToken.None), Is.Null);
    }

    // Scope of a scheduled job: orders of a job only, launches counted under the signed number, refused after its signed end.
    [Test]
    public async Task VerifierAsync_WhenProgrammedJobProof_ShouldCountRunsAndRefuseOutsideItsWindow()
    {
        using var armement = Armement();
        var job = Preuve(Portee(nombre: 2, job: "plan:abc"));

        var horsJob = await armement.VerifierAsync(Ordre(job), Reboot(104), CancellationToken.None);
        var un = await armement.VerifierAsync(Ordre(job, run: "job-1"), Reboot(104), CancellationToken.None);
        var memeLancement = await armement.VerifierAsync(Ordre(job, run: "job-1", numero: "11131.26A-2"), Reboot(105), CancellationToken.None);
        var deux = await armement.VerifierAsync(Ordre(job, run: "job-2"), Reboot(104), CancellationToken.None);
        var trois = await armement.VerifierAsync(Ordre(job, run: "job-3"), Reboot(104), CancellationToken.None);
        var horsGeste = await armement.VerifierAsync(Ordre(Preuve(Portee(nombre: 2, job: "plan:def")), run: "job-4"),
            new ProxmoxWrite(HttpMethod.Delete, "/nodes/pve1/qemu/104", null), CancellationToken.None);
        _Temps.Avancer(TimeSpan.FromMinutes(31));
        var apresFin = await armement.VerifierAsync(Ordre(Preuve(Portee(nombre: 2, job: "plan:ghi", fin: _Temps.GetUtcNow().AddMinutes(-1))), run: "job-5"),
            Reboot(104), CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(horsJob?.Code, Is.EqualTo(CodesVeto.NonArme));
            Assert.That(un, Is.Null);
            Assert.That(memeLancement, Is.Null, "un lancement compte une fois");
            Assert.That(deux, Is.Null);
            Assert.That(trois?.Code, Is.EqualTo(CodesPasskey.PorteeDepassee));
            Assert.That(horsGeste?.Code, Is.EqualTo(CodesVeto.NonArme));
            Assert.That(apresFin?.Code, Is.EqualTo(CodesPasskey.PorteeRefusee));
        });
    }

    // The core re-arms a job of a remote datacenter with ITS proof, which goes in the launch orders; another connector, refused.
    [Test]
    public async Task RearmerAsync_WhenScopeNamesTheRemoteConnector_ShouldKeepTheProofForTheRunOrders()
    {
        var registre = new RegistrePortees(_Temps);
        var service = new ServicePasskeys("local", _Confiance, new VerificateurSimule(), new DefisPasskey(_Temps), registre, _Temps, NullLogger.Instance);
        var job = Preuve(Portee(job: "plan:abc"));

        var sansDistant = await service.RearmerAsync(PreuvePortee.De(job), "plan:abc", "job-1", _Temps.GetUtcNow().AddMinutes(10), CancellationToken.None);
        var avecDistant = await service.RearmerAsync(PreuvePortee.De(job), "plan:abc", "job-1", _Temps.GetUtcNow().AddMinutes(10), CancellationToken.None,
            "prod1");
        var portee = registre.PreuvePour(Ordre(job, run: "job-1") with { Preuve = null }, Reboot(104));
        var autreRun = registre.PreuvePour(Ordre(job, run: "job-9") with { Preuve = null }, Reboot(104));

        Assert.Multiple(() =>
        {
            Assert.That(sansDistant, Is.EqualTo(CodesPasskey.PorteeRefusee));
            Assert.That(avecDistant, Is.Null);
            Assert.That(portee?.Contrat(), Is.EqualTo(job).Using<PreuvePasskey>((a, b) => a.D == b.D && a.Reponse == b.Reponse));
            Assert.That(autreRun, Is.Null);
        });
    }

    // A schedule has an approval of its own: disarming leaves its kept proof. Person gone, all of theirs, also while the setting is off.
    [Test]
    public async Task Disarm_WhenPersonDisarmsThenLeaves_ShouldRevokeTheKeptJobProofsOnlyOnceGone()
    {
        var settings = Substitute.For<ISettingsService>();
        settings.GetBoolean(ZoneSettings.ProductionPasskey).Returns(true);
        var registre = new RegistrePortees(_Temps);
        var arming = new ArmingService(_Temps, settings, registre);
        var store = Substitute.For<IPasskeyJobScopeStore>();
        var gardee = PreuvePortee.De(Preuve(Portee(job: "plan:abc")));
        store.RevokeAsync(Alice, Arg.Any<string?>(), Arg.Any<CancellationToken>()).Returns([gardee]);
        var revoquees = new List<PorteePasskey>();
        registre.Revoquees += revoquees.AddRange;
        var service = new PasskeyJobRevocations(store, registre, NullLogger<PasskeyJobRevocations>.Instance);
        await service.StartAsync(CancellationToken.None);

        arming.Disarm(Alice, TestData.Datacenter("dc-prod"));
        registre.RevoquerPersonne(Alice);
        settings.GetBoolean(ZoneSettings.ProductionPasskey).Returns(false);
        registre.RevoquerPersonne(Alice);
        await service.StopAsync(CancellationToken.None);

        Assert.Multiple(async () =>
        {
            await store.DidNotReceive().RevokeAsync(Alice, "dc-prod", Arg.Any<CancellationToken>());
            await store.Received(2).RevokeAsync(Alice, null, Arg.Any<CancellationToken>());
            Assert.That(revoquees, Is.EqualTo(new[] { gardee.Portee, gardee.Portee }), "révoquées au connecteur distant par le chemin des portées");
        });
    }

    // Run of a schedule with a revoked proof or whose person is gone: refused before any order, audited, nothing counted.
    [Test]
    public async Task RearmAsync_WhenProofRevokedOrPersonGone_ShouldRefuseAuditAndCountNothing()
    {
        var settings = Substitute.For<ISettingsService>();
        settings.GetBoolean(ZoneSettings.ProductionPasskey).Returns(true);
        var registre = new RegistrePortees(_Temps);
        var arming = new ArmingService(_Temps, settings, registre);
        var store = Substitute.For<IPasskeyJobScopeStore>();
        store.GetAsync("plan:1", Arg.Any<CancellationToken>()).Returns(((PreuvePortee, int)?)null);
        store.RevokedAsync("plan:1", Arg.Any<CancellationToken>()).Returns(true);
        store.PersonGoneAsync("user:bob", Arg.Any<CancellationToken>()).Returns(true);
        var audit = Substitute.For<IAuditService>();
        var connecteur = new ServicePasskeys("local", _Confiance, new VerificateurSimule(), new DefisPasskey(_Temps), registre, _Temps, NullLogger.Instance);
        var passkeys = new PasskeyService(connecteur, registre, Substitute.For<IDatacenterRepository>(), Substitute.For<IPbsServerRepository>(), arming,
            audit, Substitute.For<IHubNotifier>(), settings, _Temps, store);
        var prod = TestData.Datacenter("dc-prod");
        var alice = new AppUser(Alice, "alice@example.com", [], null, null);
        var bob = new AppUser("user:bob", "bob@example.com", [], null, null);
        var fin = _Temps.GetUtcNow().AddHours(1);

        var revoquee = await Assert.ThrowsAsync<ApiException>(() => PasskeyScheduling.RearmAsync(passkeys, arming, "plan:1", alice, prod, "job-1", fin, CancellationToken.None));
        var partie = await Assert.ThrowsAsync<ApiException>(() => PasskeyScheduling.RearmAsync(passkeys, arming, "plan:1", bob, prod, "job-2", fin, CancellationToken.None));

        Assert.Multiple(async () =>
        {
            Assert.That(revoquee?.Message, Does.Contain(PasskeyRefusalTexts.Of(CodesPasskey.PorteeRevoquee)));
            Assert.That(partie?.Message, Does.Contain(PasskeyRefusalTexts.Of(CodesPasskey.PersonneInactive)));
            await audit.Received(2).LogAsync(Arg.Any<AppUser>(), AuditActions.Arm, AuditEntityTypes.Security, "dc-prod",
                Arg.Is<AuditContext>(c => c.Success == false));
            await store.DidNotReceive().CountRunAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
            Assert.That(registre.LancementDe("job-1"), Is.Null, "rien d'armé");
        });
    }

    // Child job (schedule → maintenance): its orders carry the parent's launch, counted under it (signed number 1).
    [Test]
    public async Task LancementDe_WhenChildJobOfAProgrammedRun_ShouldCountUnderTheParentRunWithCapOne()
    {
        var registre = new RegistrePortees(_Temps);
        var preuve = Preuve(Portee(nombre: 1, job: "plan:abc"));
        registre.EnregistrerPourJob(PreuvePortee.De(preuve).Portee, "job-1", _Temps.GetUtcNow().AddMinutes(10), PreuvePortee.De(preuve));
        var lie = registre.LierAuJobParent("job-1", Alice, "dc-prod", "11131.26A-1", "job-2");
        var petitEnfant = registre.LierAuJobParent("job-2", Alice, "dc-prod", "11131.26A-1", "job-3");
        using var armement = Armement();

        var parent = await armement.VerifierAsync(Ordre(preuve, run: registre.LancementDe("job-1")), Reboot(104), CancellationToken.None);
        var enfant = await armement.VerifierAsync(Ordre(preuve, run: registre.LancementDe("job-2"), numero: "11131.26A-2"), Reboot(105), CancellationToken.None);
        var sansParent = await armement.VerifierAsync(Ordre(preuve, run: "job-2", numero: "11131.26A-3"), Reboot(106), CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(lie, Is.Null);
            Assert.That(petitEnfant, Is.Null);
            Assert.That(registre.LancementDe("job-2"), Is.EqualTo("job-1"));
            Assert.That(registre.LancementDe("job-3"), Is.EqualTo("job-1"), "petit-enfant : toujours le lancement racine");
            Assert.That(parent, Is.Null);
            Assert.That(enfant, Is.Null, "pas un lancement de plus");
            Assert.That(sansParent?.Code, Is.EqualTo(CodesPasskey.PorteeDepassee), "un autre lancement aurait dépassé le nombre signé");
        });
    }

    // --- Aides ---

    private ArmementDistant Armement(bool fichier = false) =>
        new("prod1", ["dc-prod"], _Confiance, new VerificateurSimule(), _Reglages,
            fichier ? new CompteurPorteesFichier(Path.Combine(_Dossier, "portees-comptees.json"), _Temps) : new CompteurPorteesMemoire(),
            _Temps, NullLogger.Instance, fichier ? new RevocationsPortees(Path.Combine(_Dossier, "portees-revoquees.json"), _Temps) : null);

    private PorteePasskey Portee(int nombre = 3, string? job = null, IReadOnlyList<string>? gestes = null, DateTimeOffset? fin = null) =>
        new("prod1", "dc-prod", Alice, gestes ?? ["1113"], [], nombre, fin ?? _Temps.GetUtcNow().AddMinutes(30), job);

    internal static PorteeRevoquee Revoquee(PreuvePasskey preuve) =>
        new(CleCompteur.De(PreuvePortee.De(preuve).Portee), preuve.Fin);

    private Ordre Ordre(PreuvePasskey preuve, string? run = null, string numero = "11131.26A-1")
    {
        var maintenant = _Temps.GetUtcNow();
        return new Ordre(VersionsContrat.Courante, NumeroOrdre.Nouveau(), maintenant, maintenant.AddSeconds(30), "prod1", "dc-prod",
            new Emetteur(Alice, null, run is null ? NatureEmetteur.Personne : NatureEmetteur.Auto, run, numero), null,
            new Geste(GestesVeto.Armement, []), preuve);
    }

    private static ProxmoxWrite Reboot(int vmid) => new(HttpMethod.Post, $"/nodes/pve1/qemu/{vmid}/status/reboot", null);

    private sealed class Horloge(DateTimeOffset depart) : TimeProvider
    {
        private DateTimeOffset _Maintenant = depart;
        private readonly List<Minuterie> _Minuteries = [];

        public override DateTimeOffset GetUtcNow() => _Maintenant;

        public void Avancer(TimeSpan duree) => _Maintenant += duree;

        /// <summary>Fires the timers still active (link heartbeat).</summary>
        public void Battre()
        {
            foreach (var minuterie in _Minuteries.Where(m => !m.Arretee).ToList())
                minuterie.Rappel(null);
        }

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var minuterie = new Minuterie(callback);
            _Minuteries.Add(minuterie);
            return minuterie;
        }

        private sealed class Minuterie(TimerCallback rappel) : ITimer
        {
            public TimerCallback Rappel { get; } = rappel;

            public bool Arretee { get; private set; }

            public bool Change(TimeSpan dueTime, TimeSpan period) => true;

            public void Dispose() => Arretee = true;

            public ValueTask DisposeAsync()
            {
                Dispose();
                return ValueTask.CompletedTask;
            }
        }
    }
}
