using Entities.Models;
using Entities.Settings;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using Wilco.Api.Services;
using Wilco.Api.Tests.Support;
using Wilco.Connecteur.Proxmox;
using Wilco.Connecteur.Zone;
using Wilco.Connecteur.Zone.Passkeys;
using Wilco.Contrats;

namespace Wilco.Api.Tests.Passkeys;

/// <summary>Production arming by passkey seen from the veto in the all-in-one core.</summary>
[TestFixture]
public sealed class ArmementPasskeyTests
{
    private static readonly AppUser _User = new("oid-alice", "alice@example.com", [], null, null);

    private ISettingsService _Settings = null!;
    private ITokenArmingGrants _Grants = null!;
    private ArmingService _Arming = null!;
    private RegistrePortees _Portees = null!;
    private ArmementCoeur _Armement = null!;
    private DatacenterRecord _Prod = null!;

    [SetUp]
    public void SetUp()
    {
        _Settings = Substitute.For<ISettingsService>();
        _Settings.GetInteger(SecuritySettings.ArmingMinutes).Returns(30);
        _Settings.GetBoolean(ZoneSettings.ProductionPasskey).Returns(true);
        _Portees = new RegistrePortees(TimeProvider.System);
        _Arming = new ArmingService(TimeProvider.System, _Settings, _Portees);
        _Prod = TestData.Datacenter("dc-prod");
        var datacenters = Substitute.For<IDatacenterRepository>();
        datacenters.GetAsync("dc-prod", Arg.Any<CancellationToken>()).Returns(_Prod);
        _Grants = Substitute.For<ITokenArmingGrants>();
        _Armement = new ArmementCoeur(_Arming, _Grants, datacenters, Substitute.For<IPbsServerRepository>(), null,
            _Portees, _Settings);
    }

    [Test]
    public async Task VerifierAsync_WhenPasskeyModeAndOnlyArmedByCode_ShouldRefuse()
    {
        _Arming.Arm(_User.Id, _Prod);

        Assert.That((await VerifierAsync())?.Code, Is.EqualTo(CodesVeto.NonArme));
    }

    [Test]
    public async Task VerifierAsync_WhenPasskeyModeAndASignedScopeCovers_ShouldAccept()
    {
        _Portees.Enregistrer(Portee());

        Assert.That(await VerifierAsync(), Is.Null);
    }

    [Test]
    public async Task VerifierAsync_WhenTheScopeIsSpent_ShouldRefuseAsExceeded()
    {
        _Portees.Enregistrer(Portee(nombre: 1));
        await VerifierAsync("11131.26A-1");

        Assert.That((await VerifierAsync("11131.26A-2"))?.Code, Is.EqualTo(CodesPasskey.PorteeDepassee));
    }

    [Test]
    public async Task Disarm_WhenAScopeIsSigned_ShouldDropIt()
    {
        _Portees.Enregistrer(Portee());
        _Arming.Disarm(_User.Id, _Prod);

        Assert.That((await VerifierAsync())?.Code, Is.EqualTo(CodesVeto.NonArme));
    }

    [Test]
    public async Task VerifierAsync_WhenPasskeyModeIsOff_ShouldKeepTheCodeArming()
    {
        _Settings.GetBoolean(ZoneSettings.ProductionPasskey).Returns(false);
        _Arming.Arm(_User.Id, _Prod);

        Assert.That(await VerifierAsync(), Is.Null);
    }

    // --- The signed scope bounds everything in passkey mode ---

    [Test]
    public async Task PasskeyAsync_WhenJobHoldsWithoutScope_ShouldRefuse()
    {
        _Arming.Arm(_User.Id, _Prod);
        _Arming.HoldForJob("job-1", _User.Id, _Prod);
        using var job = _Arming.EnterJob("job-1");

        Assert.That((await VerifierAsync())?.Code, Is.EqualTo(CodesVeto.NonArme));
    }

    [Test]
    public async Task PasskeyAsync_WhenScopeCountExhaustedInsideJob_ShouldRefuseSecondWrite()
    {
        _Portees.Enregistrer(Portee(nombre: 1));
        _Arming.Arm(_User.Id, _Prod);
        _Arming.HoldForJob("job-1", _User.Id, _Prod);
        using var job = _Arming.EnterJob("job-1");

        var premiere = await VerifierAsync("11131.26A-1");
        var seconde = await VerifierAsync("11131.26A-2");

        Assert.Multiple(() =>
        {
            Assert.That(premiere, Is.Null, "la portée couvre la première opération du job");
            Assert.That(seconde?.Code, Is.EqualTo(CodesPasskey.PorteeDepassee), "la garde du job ne prolonge pas la portée");
        });
    }

    [Test]
    public async Task PasskeyAsync_WhenJobRunsUnderACoveringScope_ShouldAccept()
    {
        _Portees.Enregistrer(Portee());
        _Arming.Arm(_User.Id, _Prod);
        _Arming.HoldForJob("job-1", _User.Id, _Prod);
        using var job = _Arming.EnterJob("job-1");

        Assert.That(await VerifierAsync(), Is.Null);
    }

    [Test]
    public async Task PasskeyAsync_WhenTokenGrantOnly_ShouldRefuse()
    {
        _Grants.AllowsAsync(Arg.Any<AppUser>(), Arg.Any<DatacenterRecord>(), Arg.Any<ProxmoxWrite>(), Arg.Any<CancellationToken>()).Returns(true);

        Assert.That((await VerifierAsync())?.Code, Is.EqualTo(CodesVeto.NonArme));
    }

    [Test]
    public async Task PasskeyAsync_WhenScheduledJobWithoutJobScope_ShouldRefuse()
    {
        _Arming.HoldForScheduledJob("job-programme", _User.Id, _Prod);
        using var job = _Arming.EnterJob("job-programme");

        Assert.That((await VerifierAsync())?.Code, Is.EqualTo(CodesVeto.NonArme));
    }

    [Test]
    public async Task PasskeyAsync_WhenToolGrantOnly_ShouldRefuse()
    {
        using (_Arming.EnterToolGrant(_User.Id, _Prod, DateTimeOffset.UtcNow.AddMinutes(10)))
            _Arming.HoldForJob("job-outil", _User.Id, _Prod);
        using var job = _Arming.EnterJob("job-outil");

        Assert.That((await VerifierAsync())?.Code, Is.EqualTo(CodesVeto.NonArme));
    }

    [Test]
    public async Task VerifierAsync_WhenPasskeyDisabled_ShouldBehaveAsPlainArming()
    {
        _Settings.GetBoolean(ZoneSettings.ProductionPasskey).Returns(false);
        var nonArme = await VerifierAsync("11131.26A-1");
        _Arming.Arm(_User.Id, _Prod);
        var arme = await VerifierAsync("11131.26A-2");
        _Arming.Disarm(_User.Id, _Prod);
        _Arming.HoldForScheduledJob("job-programme", _User.Id, _Prod);
        RefusArmement? programme;
        using (_Arming.EnterJob("job-programme"))
            programme = await VerifierAsync("11131.26A-3");

        Assert.Multiple(() =>
        {
            Assert.That(nonArme?.Code, Is.EqualTo(CodesVeto.NonArme), "non armé : refusé");
            Assert.That(arme, Is.Null, "armé par code : accepté");
            Assert.That(programme, Is.Null, "job programmé : garde du job, comme sans passkey");
        });
    }

    [Test]
    public async Task PasskeyAsync_WhenOneOperationWritesOnASecondGuest_ShouldCountASecondExecution()
    {
        var (portees, armement) = Veto(TimeProvider.System);
        portees.Enregistrer(Portee(nombre: 1));
        var premier = await VerifierAsync(armement, "11131.26A-1", null);
        var memeInvite = await VerifierAsync(armement, "11131.26A-1", null);
        var autreInvite = await VerifierAsync(armement, "11131.26A-1", null, new ProxmoxWrite(HttpMethod.Post, "/nodes/pve1/qemu/105/status/reboot", null));

        Assert.Multiple(() =>
        {
            Assert.That(premier, Is.Null);
            Assert.That(memeInvite, Is.Null, "appel suivant de la même opération sur le même invité : pas recompté");
            Assert.That(autreInvite?.Code, Is.EqualTo(CodesPasskey.PorteeDepassee), "même n° sur un autre invité : une exécution de plus (n° 10)");
        });
    }

    [Test]
    public async Task PasskeyAsync_WhenOperationNumberClaimsAnotherGesture_ShouldRefuse()
    {
        _Portees.Enregistrer(Portee());

        // A "reboot" number (1113) on a VM deletion: the real action is not in the scope.
        using var portee = _Armement.Ouvrir(_User, _Prod);
        var now = DateTimeOffset.UtcNow;
        var ordre = new Ordre(VersionsContrat.Courante, NumeroOrdre.Nouveau(), now, now.AddSeconds(30), "local", _Prod.Id,
            new Emetteur(_User.Id, _User.Email, NatureEmetteur.Personne, null, "11131.26A-1"), portee.Id, new Geste(GestesVeto.Armement, []));
        var refus = await _Armement.VerifierAsync(ordre, new ProxmoxWrite(HttpMethod.Delete, "/nodes/pve1/qemu/104", null), CancellationToken.None);

        Assert.That(refus?.Code, Is.EqualTo(CodesVeto.NonArme));
    }

    [Test]
    public async Task ArmChallengeAsync_WhenGestureUnknownInNumeros_ShouldRefuse()
    {
        var connecteur = new ServicePasskeys("local", new StockPasskeysMemoire(), new VerificateurSimule(), new DefisPasskey(TimeProvider.System),
            _Portees, TimeProvider.System, NullLogger.Instance);
        var service = new PasskeyService(connecteur, _Portees, Repository(), Substitute.For<IPbsServerRepository>(), _Arming, Substitute.For<IAuditService>(), Substitute.For<IHubNotifier>(),
            _Settings, TimeProvider.System);

        var inconnu = await Assert.ThrowsAsync<ApiException>(() =>
            service.ArmChallengeAsync(_User, "dc-prod", new PasskeyScopeRequest { Gestures = ["7713"], Count = 1 }, CancellationToken.None));
        var connu = await Assert.ThrowsAsync<ApiException>(() =>
            service.ArmChallengeAsync(_User, "dc-prod", new PasskeyScopeRequest { Gestures = ["1113"], Count = 1 }, CancellationToken.None));

        Assert.Multiple(() =>
        {
            Assert.That(inconnu!.StatusCode, Is.EqualTo(StatusCodes.Status400BadRequest), "geste hors de docs/numeros.md : portée refusée");
            Assert.That(connu!.StatusCode, Is.EqualTo(StatusCodes.Status403Forbidden), "geste connu : va jusqu'au connecteur (aucune passkey)");
        });
    }

    // --- Job bound to its scope, PBS, removal of a passkey, console of the day ---

    [Test]
    public async Task PasskeyAsync_WhenJobOutlivesTheSignedScope_ShouldAcceptUnderJobScope()
    {
        var temps = new TempsManuel();
        var (portees, armement) = Veto(temps);
        portees.Enregistrer(Portee(nombre: 1) with { Fin = temps.GetUtcNow().AddMinutes(30) });
        var lie = portees.LierAuJob(_User.Id, "dc-prod", "11131.26A-1", "job-1", temps.GetUtcNow().AddHours(4));
        temps.Avancer(TimeSpan.FromHours(1));

        RefusArmement? dansLeJob, horsDuJob;
        using (new ArmingService(temps, _Settings, portees).EnterJob("job-1"))
            dansLeJob = await VerifierAsync(armement, "11131.26A-1", EmetteurOrdres.EmetteurDe(_User).Job);
        horsDuJob = await VerifierAsync(armement, "11131.26A-1", null);

        Assert.Multiple(() =>
        {
            Assert.That(lie, Is.Null, "la portée signée couvre le geste du job");
            Assert.That(dansLeJob, Is.Null, "après les 30 min, le job écrit encore sous sa portée");
            Assert.That(horsDuJob?.Code, Is.EqualTo(CodesVeto.NonArme), "hors du job, la portée échue ne sert plus");
        });
    }

    [Test]
    public void LierAuJob_WhenNoCoveringScope_ShouldRefuse()
    {
        _Portees.Enregistrer(Portee() with { Gestes = ["1114"] });
        _Portees.Enregistrer(Portee() with { Oid = "oid-bob" });

        Assert.That(_Portees.LierAuJob(_User.Id, "dc-prod", "11131.26A-1", "job-1", DateTimeOffset.UtcNow.AddHours(4)), Is.EqualTo(CodesVeto.NonArme));
    }

    [Test]
    public async Task Couvre_WhenJobScopeAndOrderOutsideTheJob_ShouldRefuse()
    {
        // Signed scope used up by the job: the derived scope only serves the job's orders.
        _Portees.Enregistrer(Portee(nombre: 1));
        _Portees.LierAuJob(_User.Id, "dc-prod", "11131.26A-1", "job-1", DateTimeOffset.UtcNow.AddHours(4));

        Assert.That((await VerifierAsync(_Armement, "11131.26A-2", "job-2"))?.Code, Is.EqualTo(CodesPasskey.PorteeDepassee));
    }

    [Test]
    public async Task ReleaseJob_ShouldDropTheJobScope()
    {
        var temps = new TempsManuel();
        var (portees, armement) = Veto(temps);
        portees.Enregistrer(Portee(nombre: 1) with { Fin = temps.GetUtcNow().AddMinutes(30) });
        var arming = new ArmingService(temps, _Settings, portees);
        arming.BindJobScope("job-1", _User.Id, _Prod, "11131.26A-1", temps.GetUtcNow().AddHours(4));
        temps.Avancer(TimeSpan.FromHours(1));
        arming.ReleaseJob("job-1");

        Assert.That((await VerifierAsync(armement, "11131.26A-1", "job-1"))?.Code, Is.EqualTo(CodesVeto.NonArme));
    }

    [Test]
    public void BindJobScope_WhenAParentJobHasAScope_ShouldUseItWithoutCountingThePersonalScope()
    {
        _Portees.Enregistrer(Portee(nombre: 2));
        _Portees.EnregistrerPourJob(Portee(nombre: 1), "parent", DateTimeOffset.UtcNow.AddHours(24));
        string? refus;
        using (_Arming.EnterJob("parent"))
        using (_Arming.EnterJob("enfant"))
            refus = _Arming.BindJobScope("enfant", _User.Id, _Prod, "11131.26A-1", DateTimeOffset.UtcNow.AddHours(24));

        Assert.Multiple(() =>
        {
            Assert.That(refus, Is.Null);
            Assert.That(_Portees.Actives(_User.Id, "dc-prod").Single(p => p.Portee.Job is null).Faites, Is.EqualTo(0),
                "la portée de la personne n'est pas comptée");
        });
    }

    [Test]
    public void BindJobScope_WhenPasskeyDisabled_ShouldDoNothing()
    {
        _Settings.GetBoolean(ZoneSettings.ProductionPasskey).Returns(false);

        Assert.Multiple(() =>
        {
            Assert.That(_Arming.BindJobScope("job-1", _User.Id, _Prod, "11131.26A-1", DateTimeOffset.UtcNow.AddHours(4)), Is.Null);
            Assert.That(_Portees.Actives(_User.Id, "dc-prod"), Is.Empty, "aucune portée créée hors mode passkey");
        });
    }

    [Test]
    public async Task VerifierAsync_WhenConsoleDailyPasskeyOnlyAndScopeSigned_ShouldAcceptUntilMidnight()
    {
        _Settings.GetBoolean(ZoneSettings.ProductionPasskey).Returns(false);
        _Settings.GetBoolean(ZoneSettings.ConsoleDailyPasskey).Returns(true);
        var console = new ProxmoxWrite(HttpMethod.Post, "/nodes/pve1/qemu/104/vncproxy", null);
        _Arming.Arm(_User.Id, _Prod);
        var parCode = await VerifierAsync(_Armement, "11911.26A-1", null, console);
        _Arming.Disarm(_User.Id, _Prod);
        _Portees.Enregistrer(new PorteePasskey("local", "dc-prod", _User.Id, ["1191"], [], PorteePasskey.NombreLimite, DateTimeOffset.UtcNow.AddHours(8), null));
        var parPortee = await VerifierAsync(_Armement, "11911.26A-2", null, console);
        var reboot = await VerifierAsync(_Armement, "11131.26A-3", null);

        Assert.Multiple(() =>
        {
            Assert.That(parCode?.Code, Is.EqualTo(CodesVeto.NonArme), "le code à 4 chiffres n'ouvre plus la console de prod");
            Assert.That(parPortee, Is.Null, "la portée du jour couvre la console, armement par passkey éteint");
            Assert.That(reboot?.Code, Is.EqualTo(CodesVeto.NonArme), "hors console : armement par code, comme avant");
        });
    }

    [Test]
    public async Task ArmChallengeAsync_WhenProductionPbs_ShouldBuildScopeForIt()
    {
        var pbs = TestData.Datacenter("pbs-prod") with { Kind = EndpointKind.Pbs };
        var pbsServers = Substitute.For<IPbsServerRepository>();
        pbsServers.GetAsync("pbs-prod", Arg.Any<CancellationToken>()).Returns(pbs);
        var stock = new StockPasskeysMemoire();
        await stock.EcrireAsync(Cle("pk-1"), CancellationToken.None);
        var service = Service(pbsServers: pbsServers, stock: stock);

        var defi = await service.ArmChallengeAsync(_User, "pbs-prod", new PasskeyScopeRequest { Gestures = ["1113"], Count = 1 }, CancellationToken.None);

        Assert.That(defi.ChallengeId, Does.Match("^[0-9a-f]{32}$"), "le PBS de production se résout, le défi est tiré");
    }

    [Test]
    public async Task RemoveForAsync_ShouldDisarmTheOwner()
    {
        var admin = new AppUser("oid-admin", "admin@example.com", [global::Entities.Constants.UserRoles.DevOps], null, null);
        var stock = new StockPasskeysMemoire();
        await stock.EcrireAsync(Cle("pk-1"), CancellationToken.None);
        _Portees.Enregistrer(Portee());
        _Arming.Arm(_User.Id, _Prod);
        var service = Service(stock: stock);

        await service.RemoveForAsync(admin, _User.Id, "pk-1", CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(_Arming.IsArmed(_User.Id, _Prod), Is.False, "la personne est désarmée");
            Assert.That(_Portees.Actives(_User.Id, "dc-prod"), Is.Empty, "ses portées tombent");
        });
    }

    private static PasskeyConnue Cle(string id) =>
        new(id, _User.Id, "clé", [], [], 0, false, EtatPasskey.Active, DateTimeOffset.UtcNow, null, true);

    private IDatacenterRepository Repository()
    {
        var datacenters = Substitute.For<IDatacenterRepository>();
        datacenters.GetAsync("dc-prod", Arg.Any<CancellationToken>()).Returns(_Prod);
        return datacenters;
    }

    private PasskeyService Service(IPbsServerRepository? pbsServers = null, IStockPasskeys? stock = null)
    {
        var datacenters = Substitute.For<IDatacenterRepository>();
        datacenters.GetAsync("dc-prod", Arg.Any<CancellationToken>()).Returns(_Prod);
        datacenters.GetAllAsync(Arg.Any<CancellationToken>()).Returns([_Prod]);
        var pbs = pbsServers ?? Substitute.For<IPbsServerRepository>();
        pbs.GetAllAsync(Arg.Any<CancellationToken>()).Returns([]);
        var connecteur = new ServicePasskeys("local", stock ?? new StockPasskeysMemoire(), new VerificateurSimule(), new DefisPasskey(TimeProvider.System),
            _Portees, TimeProvider.System, NullLogger.Instance);
        return new PasskeyService(connecteur, _Portees, datacenters, pbs, _Arming, Substitute.For<IAuditService>(), Substitute.For<IHubNotifier>(),
            _Settings, TimeProvider.System);
    }

    private (RegistrePortees Portees, ArmementCoeur Armement) Veto(TimeProvider temps)
    {
        var portees = new RegistrePortees(temps);
        var datacenters = Substitute.For<IDatacenterRepository>();
        datacenters.GetAsync("dc-prod", Arg.Any<CancellationToken>()).Returns(_Prod);
        return (portees, new ArmementCoeur(new ArmingService(temps, _Settings, portees), _Grants, datacenters, Substitute.For<IPbsServerRepository>(),
            null, portees, _Settings));
    }

    private static async Task<RefusArmement?> VerifierAsync(ArmementCoeur armement, string numero, string? job, ProxmoxWrite? ecriture = null)
    {
        using var portee = armement.Ouvrir(_User, TestData.Datacenter("dc-prod"));
        var now = DateTimeOffset.UtcNow;
        var ordre = new Ordre(VersionsContrat.Courante, NumeroOrdre.Nouveau(), now, now.AddSeconds(30), "local", "dc-prod",
            new Emetteur(_User.Id, _User.Email, NatureEmetteur.Personne, job, numero), portee.Id, new Geste(GestesVeto.Armement, []));
        return await armement.VerifierAsync(ordre, ecriture ?? new ProxmoxWrite(HttpMethod.Post, "/nodes/pve1/qemu/104/status/reboot", null), CancellationToken.None);
    }

    private sealed class TempsManuel : TimeProvider
    {
        private DateTimeOffset _Maintenant = DateTimeOffset.UtcNow;

        public override DateTimeOffset GetUtcNow() => _Maintenant;

        public void Avancer(TimeSpan duree) => _Maintenant += duree;
    }

    private static PorteePasskey Portee(int nombre = 3) =>
        new("local", "dc-prod", _User.Id, ["1113"], [], nombre, DateTimeOffset.UtcNow.AddMinutes(30), null);

    private async Task<RefusArmement?> VerifierAsync(string numero = "11131.26A-1")
    {
        using var portee = _Armement.Ouvrir(_User, _Prod);
        var now = DateTimeOffset.UtcNow;
        var ordre = new Ordre(VersionsContrat.Courante, NumeroOrdre.Nouveau(), now, now.AddSeconds(30), "local", _Prod.Id,
            new Emetteur(_User.Id, _User.Email, NatureEmetteur.Personne, null, numero), portee.Id, new Geste(GestesVeto.Armement, []));
        return await _Armement.VerifierAsync(ordre, new ProxmoxWrite(HttpMethod.Post, "/nodes/pve1/qemu/104/status/reboot", null), CancellationToken.None);
    }
}
