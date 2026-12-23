using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Connecteur.Proxmox;
using Wilco.Connecteur.Zone;
using Wilco.Connecteur.Zone.Passkeys;
using Wilco.Contrats;

namespace Wilco.Api.Tests.Passkeys;

/// <summary>Connector passkeys: scope, challenge and countersignature.</summary>
[TestFixture]
public sealed class PasskeysConnecteurTests
{
    private const string Alice = "oid-alice";
    private const string Bob = "oid-bob";
    private const string Admin = "oid-admin";
    private const string Redemarrer = "1113";

    private Clock _Clock = null!;
    private RegistrePortees _Portees = null!;
    private ServicePasskeys _Service = null!;
    private StockPasskeysMemoire _Stock = null!;
    private DefisPasskey _Defis = null!;

    [SetUp]
    public void SetUp()
    {
        _Clock = new Clock();
        _Portees = new RegistrePortees(_Clock);
        _Stock = new StockPasskeysMemoire();
        _Defis = new DefisPasskey(_Clock);
        _Service = new ServicePasskeys("local", _Stock, new VerificateurSimule(), _Defis, _Portees, _Clock,
            NullLogger.Instance);
    }

    // --- Invariant 5: scope ---

    [Test]
    public void Consommer_WhenScopeCoversTheOrder_ShouldAccept()
    {
        _Portees.Enregistrer(Portee());

        Assert.That(_Portees.Consommer(Ordre(), Reboot(104)), Is.Null);
    }

    [TestCase("oid-bob", "dc-prod", "11131.26A-1")]
    [TestCase("oid-alice", "dc-autre", "11131.26A-1")]
    [TestCase("oid-alice", "dc-prod", "11121.26A-1")]
    [TestCase("oid-alice", "dc-prod", null)]
    public void Consommer_WhenPersonDatacenterOrGestureDiffers_ShouldRefuse(string oid, string datacenter, string? numero)
    {
        _Portees.Enregistrer(Portee());

        Assert.That(_Portees.Consommer(Ordre(oid, datacenter, numero), Reboot(104)), Is.EqualTo(CodesVeto.NonArme));
    }

    [Test]
    public void Consommer_WhenCountIsSpent_ShouldRefuseAsExceededButLetAnAlreadyCountedOperationThrough()
    {
        _Portees.Enregistrer(Portee(nombre: 2));

        Assert.Multiple(() =>
        {
            Assert.That(_Portees.Consommer(Ordre(numero: "11131.26A-1"), Reboot(104)), Is.Null);
            Assert.That(_Portees.Consommer(Ordre(numero: "11131.26A-2"), Reboot(105)), Is.Null);
            Assert.That(_Portees.Consommer(Ordre(numero: "11131.26A-1"), Reboot(104)), Is.Null);
            Assert.That(_Portees.Consommer(Ordre(numero: "11131.26A-3"), Reboot(106)), Is.EqualTo(CodesPasskey.PorteeDepassee));
        });
    }

    [Test]
    public void Consommer_WhenScopeHasEnded_ShouldRefuse()
    {
        _Portees.Enregistrer(Portee());
        _Clock.Avancer(TimeSpan.FromMinutes(31));

        Assert.That(_Portees.Consommer(Ordre(), Reboot(104)), Is.EqualTo(CodesVeto.NonArme));
    }

    [Test]
    public void Consommer_WhenTargetIsOutsideTheScope_ShouldRefuse()
    {
        _Portees.Enregistrer(Portee(cibles: ["qemu/104"]));

        Assert.Multiple(() =>
        {
            Assert.That(_Portees.Consommer(Ordre(numero: "11131.26A-1"), Reboot(105)), Is.EqualTo(CodesVeto.NonArme));
            Assert.That(_Portees.Consommer(Ordre(numero: "11131.26A-2"), null), Is.EqualTo(CodesVeto.NonArme));
            Assert.That(_Portees.Consommer(Ordre(numero: "11131.26A-3"), Reboot(104)), Is.Null);
        });
    }

    [Test]
    public void Annuler_WhenDisarmed_ShouldDropThePersonsScopes()
    {
        _Portees.Enregistrer(Portee());
        _Portees.Annuler(Alice, "dc-prod");

        Assert.That(_Portees.Consommer(Ordre(), Reboot(104)), Is.EqualTo(CodesVeto.NonArme));
    }

    [Test]
    public void Octets_WhenOneFieldChanges_ShouldChange()
    {
        var portee = Portee();

        Assert.Multiple(() =>
        {
            Assert.That(portee.Octets(), Is.EqualTo(Portee().Octets()));
            Assert.That(portee.Octets(), Is.Not.EqualTo((portee with { NombreMax = 4 }).Octets()));
            Assert.That(portee.Octets(), Is.Not.EqualTo((portee with { Datacenter = "dc-pro", Oid = "doid-alice" }).Octets()));
        });
    }

    // --- Invariant 5: challenge ---

    [Test]
    public async Task SignerAsync_WhenTheChallengeIsAnsweredOnce_ShouldRegisterTheScopeOnlyOnce()
    {
        await PasskeyActiveAsync(Alice);
        var defi = (await _Service.DefiArmementAsync(Portee(), TimeSpan.FromMinutes(30), CancellationToken.None)).Valeur!;
        var reponse = await ReponseAsync(defi, Alice);

        var premiere = await _Service.SignerAsync(defi.Id, reponse, Alice, CancellationToken.None);
        var seconde = await _Service.SignerAsync(defi.Id, reponse, Alice, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(premiere.Valeur, Is.Not.Null);
            Assert.That(seconde.Refus, Is.EqualTo(CodesPasskey.DefiInvalide));
            Assert.That(_Portees.Consommer(Ordre(), Reboot(104)), Is.Null);
        });
    }

    [Test]
    public async Task SignerAsync_WhenTheChallengeIsOlderThanTwoMinutes_ShouldRefuse()
    {
        await PasskeyActiveAsync(Alice);
        var defi = (await _Service.DefiArmementAsync(Portee(), TimeSpan.FromMinutes(30), CancellationToken.None)).Valeur!;
        var reponse = await ReponseAsync(defi, Alice);
        _Clock.Avancer(TimeSpan.FromSeconds(121));

        var resultat = await _Service.SignerAsync(defi.Id, reponse, Alice, CancellationToken.None);

        Assert.That(resultat.Refus, Is.EqualTo(CodesPasskey.DefiInvalide));
    }

    [Test]
    public async Task SignerAsync_WhenAnotherPersonAnswers_ShouldRefuse()
    {
        await PasskeyActiveAsync(Alice);
        await PasskeyActiveAsync(Bob);
        var defi = (await _Service.DefiArmementAsync(Portee(), TimeSpan.FromMinutes(30), CancellationToken.None)).Valeur!;

        var resultat = await _Service.SignerAsync(defi.Id, await ReponseAsync(defi, Bob), Bob, CancellationToken.None);

        Assert.That(resultat.Refus, Is.EqualTo(CodesPasskey.DefiInvalide));
    }

    [Test]
    public async Task SignerAsync_WhenTheSignedChallengeDiffers_ShouldRefuse()
    {
        await PasskeyActiveAsync(Alice);
        var defi = (await _Service.DefiArmementAsync(Portee(), TimeSpan.FromMinutes(30), CancellationToken.None)).Valeur!;
        var id = (await _Service.DeAsync(Alice, CancellationToken.None))[0].Id;
        var reponse = new JsonObject { ["simule"] = true, ["id"] = id, ["challenge"] = "AAAA" }.ToJsonString();

        var resultat = await _Service.SignerAsync(defi.Id, reponse, Alice, CancellationToken.None);

        Assert.That(resultat.Refus, Is.EqualTo(CodesPasskey.SignatureRefusee));
    }

    [Test]
    public async Task DefiArmementAsync_WhenScopeIsTooLongOrForAnotherConnector_ShouldRefuse()
    {
        await PasskeyActiveAsync(Alice);

        var longue = await _Service.DefiArmementAsync(Portee() with { Fin = _Clock.GetUtcNow().AddHours(2) }, TimeSpan.FromMinutes(30),
            CancellationToken.None);
        var ailleurs = await _Service.DefiArmementAsync(Portee() with { Connecteur = "autre" }, TimeSpan.FromMinutes(30), CancellationToken.None);
        var trop = await _Service.DefiArmementAsync(Portee(nombre: 101), TimeSpan.FromMinutes(30), CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(longue.Refus, Is.EqualTo(CodesPasskey.PorteeRefusee));
            Assert.That(ailleurs.Refus, Is.EqualTo(CodesPasskey.PorteeRefusee));
            Assert.That(trop.Refus, Is.EqualTo(CodesPasskey.PorteeRefusee));
        });
    }

    [Test]
    public async Task DefiArmementAsync_WhenThePersonHasNoActivePasskey_ShouldSaySo()
    {
        var resultat = await _Service.DefiArmementAsync(Portee(), TimeSpan.FromMinutes(30), CancellationToken.None);

        Assert.That(resultat.Refus, Is.EqualTo(CodesPasskey.AucunePasskey));
    }

    // --- Invariant 12 : contresignature ---

    [Test]
    public async Task EnregistrerAsync_WhenFirstAdminPasskey_ShouldBeTheActiveAnchor()
    {
        var passkey = await EnregistrerAsync(Admin, admin: true);

        Assert.That(passkey.Etat, Is.EqualTo(EtatPasskey.Active));
    }

    [Test]
    public async Task EnregistrerAsync_WhenNotCountersigned_ShouldWaitAndSignNothing()
    {
        await EnregistrerAsync(Admin, admin: true);
        var passkey = await EnregistrerAsync(Alice, admin: false);
        var defi = await _Service.DefiArmementAsync(Portee(), TimeSpan.FromMinutes(30), CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(passkey.Etat, Is.EqualTo(EtatPasskey.EnAttente));
            Assert.That(defi.Refus, Is.EqualTo(CodesPasskey.AucunePasskey));
        });
    }

    [Test]
    public async Task EnregistrerAsync_WhenSecondAdminWithoutCountersignature_ShouldWait()
    {
        await EnregistrerAsync(Admin, admin: true);

        var seconde = await EnregistrerAsync("oid-admin2", admin: true);

        Assert.That(seconde.Etat, Is.EqualTo(EtatPasskey.EnAttente));
    }

    [Test]
    public async Task ContresignerAsync_WhenSignedByAKnownAdmin_ShouldActivate()
    {
        await EnregistrerAsync(Admin, admin: true);
        var attente = await EnregistrerAsync(Alice, admin: false);
        var defi = (await _Service.DefiContresignatureAsync(Admin, attente.Id, CancellationToken.None)).Valeur!;

        var resultat = await _Service.ContresignerAsync(defi.Id, await ReponseAsync(defi, Admin), Admin, CancellationToken.None);

        Assert.That(resultat.Valeur?.Etat, Is.EqualTo(EtatPasskey.Active));
    }

    [Test]
    public async Task DefiContresignatureAsync_WhenTheSignerIsNotAnAdmin_ShouldRefuse()
    {
        await EnregistrerAsync(Admin, admin: true);
        await PasskeyActiveAsync(Bob);
        var attente = await EnregistrerAsync(Alice, admin: false);

        var resultat = await _Service.DefiContresignatureAsync(Bob, attente.Id, CancellationToken.None);

        Assert.That(resultat.Refus, Is.EqualTo(CodesPasskey.ContresignatureRefusee));
    }

    [Test]
    public async Task ContresignerAsync_WhenAnsweredByAnotherPersonsPasskey_ShouldRefuse()
    {
        await EnregistrerAsync(Admin, admin: true);
        await PasskeyActiveAsync(Bob);
        var attente = await EnregistrerAsync(Alice, admin: false);
        var defi = (await _Service.DefiContresignatureAsync(Admin, attente.Id, CancellationToken.None)).Valeur!;

        var resultat = await _Service.ContresignerAsync(defi.Id, await ReponseAsync(defi, Bob), Admin, CancellationToken.None);

        Assert.That(resultat.Refus, Is.EqualTo(CodesPasskey.SignatureRefusee));
    }

    // The passkey's admin flag is frozen; an admin who has lost their role no longer binds a prod, even with a challenge already drawn.
    [Test]
    public async Task LierAsync_WhenAdminRoleLost_ShouldRefuse()
    {
        await EnregistrerAsync(Admin, admin: true);
        var defi = (await _Service.DefiLiaisonAsync(Admin, true, "enr-1", "123456", CancellationToken.None)).Valeur!;
        var reponse = await ReponseAsync(defi, Admin);

        var sansRole = await _Service.DefiLiaisonAsync(Admin, false, "enr-1", "123456", CancellationToken.None);
        var lie = await _Service.LierAsync(defi.Id, reponse, Admin, false, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(sansRole.Valeur, Is.Null);
            Assert.That(lie, Is.Null);
        });
    }

    // Admin with their role, the signed binding goes through.
    [Test]
    public async Task LierAsync_WhenAdminKeepsHisRole_ShouldReturnTheSignedLink()
    {
        await EnregistrerAsync(Admin, admin: true);
        var defi = (await _Service.DefiLiaisonAsync(Admin, true, "enr-1", "123456", CancellationToken.None)).Valeur!;

        var lie = await _Service.LierAsync(defi.Id, await ReponseAsync(defi, Admin), Admin, true, CancellationToken.None);

        Assert.That(lie, Is.EqualTo(("enr-1", "123456")));
    }

    // Invariant 12: an admin does not countersign their own new passkey, even through the API.
    [Test]
    public async Task ContresignerAsync_WhenOwnPasskey_ShouldRefuse()
    {
        await EnregistrerAsync(Admin, admin: true);
        var seconde = await EnregistrerAsync(Admin, admin: true);

        var defi = await _Service.DefiContresignatureAsync(Admin, seconde.Id, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(seconde.Etat, Is.EqualTo(EtatPasskey.EnAttente));
            Assert.That(defi.Refus, Is.EqualTo(CodesPasskey.ContresignatureRefusee));
        });
    }

    // At most EnAttenteMax pending passkeys per person; beyond that, no more registration challenge.
    [Test]
    public async Task DefiEnregistrementAsync_WhenTooManyPending_ShouldRefuse()
    {
        await EnregistrerAsync(Admin, admin: true);
        for (var i = 0; i < ServicePasskeys.EnAttenteMax; i++)
            await EnregistrerAsync(Alice, admin: false);

        var defi = await _Service.DefiEnregistrementAsync(Alice, "alice@example.com", "Clé", false, CancellationToken.None);

        Assert.That(defi.Refus, Is.EqualTo(CodesPasskey.TropEnAttente));
    }

    [Test]
    public async Task RetirerAsync_WhenItIsTheLastActivePasskey_ShouldRefuse()
    {
        var passkey = await EnregistrerAsync(Admin, admin: true);

        Assert.That(await _Service.RetirerAsync(Admin, passkey.Id, CancellationToken.None), Is.EqualTo(CodesPasskey.DernierePasskey));
    }

    [Test]
    public async Task RetirerParAdminAsync_WhenItIsTheLastActivePasskeyOfAnotherPerson_ShouldRemoveIt()
    {
        var passkey = await EnregistrerAsync(Admin, admin: true);

        Assert.That(await _Service.RetirerParAdminAsync(Bob, Admin, passkey.Id, CancellationToken.None), Is.Null);
        Assert.That(await _Service.DeAsync(Admin, CancellationToken.None), Is.Empty);
    }

    [Test]
    public async Task RetirerParAdminAsync_WhenScopesActive_ShouldCancelThem()
    {
        // Stolen key removed by an admin, its signed scopes no longer serve.
        await PasskeyActiveAsync(Alice);
        var passkey = (await _Service.DeAsync(Alice, CancellationToken.None)).Single();
        _Portees.Enregistrer(Portee());
        _Portees.Enregistrer(Portee() with { Datacenter = "dc-autre" });

        await _Service.RetirerParAdminAsync(Admin, Alice, passkey.Id, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(_Portees.Consommer(Ordre(), Reboot(104)), Is.EqualTo(CodesVeto.NonArme));
            Assert.That(_Portees.Actives(Alice, "dc-autre"), Is.Empty, "sur tout datacenter");
        });
    }

    // Two simultaneous removals of the two active passkeys of the same person: the "not the last one" decision is taken under the lock.
    [Test]
    public async Task RetirerAsync_WhenTwoActivePasskeysRemovedTogether_ShouldKeepOneActive()
    {
        await PasskeyActiveAsync(Alice);
        await PasskeyActiveAsync(Alice);
        var deux = await _Service.DeAsync(Alice, CancellationToken.None);
        var service = new ServicePasskeys("local", new StockLent(_Stock), new VerificateurSimule(), _Defis, _Portees, _Clock, NullLogger.Instance);

        var refus = await Task.WhenAll(service.RetirerAsync(Alice, deux[0].Id, CancellationToken.None), service.RetirerAsync(Alice, deux[1].Id, CancellationToken.None));

        Assert.Multiple(async () =>
        {
            Assert.That((await _Stock.ListerAsync(CancellationToken.None)).Count(p => p.Oid == Alice && p.Etat == EtatPasskey.Active), Is.EqualTo(1));
            Assert.That(refus.Count(r => r == CodesPasskey.DernierePasskey), Is.EqualTo(1), "le second retrait est refusé");
        });
    }

    [Test]
    public async Task RetirerAsync_WhenOwnScopesActive_ShouldCancelThem()
    {
        await PasskeyActiveAsync(Alice);
        await PasskeyActiveAsync(Alice);
        var passkey = (await _Service.DeAsync(Alice, CancellationToken.None))[0];
        _Portees.Enregistrer(Portee());
        _Portees.Enregistrer(Portee() with { Oid = Bob });

        var refus = await _Service.RetirerAsync(Alice, passkey.Id, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(refus, Is.Null);
            Assert.That(_Portees.Actives(Alice, "dc-prod"), Is.Empty, "ses portées tombent");
            Assert.That(_Portees.Actives(Bob, "dc-prod"), Has.Count.EqualTo(1), "celles des autres restent");
        });
    }

    [Test]
    public async Task RetirerParAdminAsync_WhenTheAdminTargetsHisOwnPasskey_ShouldRefuse()
    {
        var passkey = await EnregistrerAsync(Admin, admin: true);

        Assert.That(await _Service.RetirerParAdminAsync(Admin, Admin, passkey.Id, CancellationToken.None), Is.EqualTo(CodesPasskey.SignatureRefusee));
        Assert.That(await _Service.DeAsync(Admin, CancellationToken.None), Has.Count.EqualTo(1));
    }

    [Test]
    public async Task VerifierAssertionAsync_WhenTheRealVerifierMeetsASimulatedPasskey_ShouldRefuse()
    {
        var passkey = await EnregistrerAsync(Admin, admin: true);
        var reel = new VerificateurFido2(() => "https://wilco.example.com", NullLogger.Instance);

        Assert.That(await reel.VerifierAssertionAsync("{}", "{}", passkey, CancellationToken.None), Is.Null);
    }

    // --- Read then write in one piece in the store ---

    // A passkey removed by an admin while a signature is being verified does not come back with its counter updated.
    [Test]
    public async Task Verify_WhenPasskeyRemovedMeanwhile_ShouldStayRemoved()
    {
        await EnregistrerAsync(Admin, admin: true);
        await PasskeyActiveAsync(Alice);
        var retiree = (await _Service.DeAsync(Alice, CancellationToken.None)).Single();
        var verificateur = new VerificateurRetarde(() => _Stock.RetirerAsync(retiree.Id, CancellationToken.None));
        var service = new ServicePasskeys("local", _Stock, verificateur, new DefisPasskey(_Clock), _Portees, _Clock, NullLogger.Instance);
        var defi = (await service.DefiArmementAsync(Portee(), TimeSpan.FromMinutes(30), CancellationToken.None)).Valeur!;
        var reponse = await ReponseAsync(defi, Alice);

        var signee = await service.SignerAsync(defi.Id, reponse, Alice, CancellationToken.None);

        var restantes = await _Service.DeAsync(Alice, CancellationToken.None);
        Assert.Multiple(() =>
        {
            Assert.That(restantes, Is.Empty, "retirée, elle le reste");
            Assert.That(signee.Refus, Is.EqualTo(CodesPasskey.SignatureRefusee), "une passkey retirée ne signe plus");
        });
    }

    // Renaming a passkey removed in the meantime does not recreate it.
    [Test]
    public async Task NommerAsync_WhenPasskeyRemovedMeanwhile_ShouldNotRecreateIt()
    {
        await EnregistrerAsync(Admin, admin: true);
        var attente = await EnregistrerAsync(Alice, admin: false);
        var verificateur = new VerificateurRetarde(() => Task.CompletedTask);
        var stock = new StockRetirantALaLecture(_Stock, attente.Id);
        var service = new ServicePasskeys("local", stock, verificateur, new DefisPasskey(_Clock), _Portees, _Clock, NullLogger.Instance);

        var renommee = await service.NommerAsync(Alice, attente.Id, "Nouveau nom", CancellationToken.None);

        var restantes = await _Service.DeAsync(Alice, CancellationToken.None);
        Assert.Multiple(() =>
        {
            Assert.That(restantes, Is.Empty);
            Assert.That(renommee.Valeur, Is.Null);
        });
    }

    // A passkey name never keeps a control character (line break, tab): the label read everywhere would stay broken.
    [TestCase("a\nb", "a b")]
    [TestCase("a\r\nb\tc", "a  b c")]
    [TestCase("\n\u0007", "Passkey")]
    public async Task NommerAsync_WhenNameHasControlCharacters_ShouldReplaceThemWithSpaces(string saisi, string attendu)
    {
        await EnregistrerAsync(Admin, admin: true);
        var passkey = await EnregistrerAsync(Alice, admin: false);

        var renommee = await _Service.NommerAsync(Alice, passkey.Id, saisi, CancellationToken.None);

        Assert.That(renommee.Valeur!.Nom, Is.EqualTo(attendu));
    }

    [Test]
    public async Task DefiEnregistrementAsync_WhenNameHasControlCharacters_ShouldStoreItWithoutThem()
    {
        await EnregistrerAsync(Admin, admin: true);
        var defi = (await _Service.DefiEnregistrementAsync(Alice, "alice@example.com", "x\ny", false, CancellationToken.None)).Valeur!;
        var reponse = new JsonObject { ["simule"] = true, ["challenge"] = JsonNode.Parse(defi.Options)!["challenge"]!.GetValue<string>() };

        var passkey = (await _Service.EnregistrerAsync(defi.Id, reponse.ToJsonString(), Alice, CancellationToken.None)).Valeur!;

        Assert.That(passkey.Nom, Is.EqualTo("x y"));
    }

    // Four tabs open before the first registration: the bound on pending passkeys holds at write time.
    [Test]
    public async Task Register_WhenFourTabsFinish_ShouldKeepMaxPending()
    {
        await EnregistrerAsync(Admin, admin: true);
        var defis = new List<DefiEmis>();
        for (var i = 0; i <= ServicePasskeys.EnAttenteMax; i++)
            defis.Add((await _Service.DefiEnregistrementAsync(Alice, "alice@example.com", "Clé", false, CancellationToken.None)).Valeur!);

        var resultats = new List<ResultatPasskey<PasskeyConnue>>();
        foreach (var defi in defis)
            resultats.Add(await _Service.EnregistrerAsync(defi.Id, Creation(defi), Alice, CancellationToken.None));

        var siennes = await _Service.DeAsync(Alice, CancellationToken.None);
        Assert.Multiple(() =>
        {
            Assert.That(siennes.Count(p => p.Etat == EtatPasskey.EnAttente), Is.EqualTo(ServicePasskeys.EnAttenteMax));
            Assert.That(resultats[^1].Refus, Is.EqualTo(CodesPasskey.TropEnAttente));
        });
    }

    // Two admins without an active passkey registered at the same time: a single anchor, the other waits for the countersignature.
    [Test]
    public async Task Register_WhenTwoAdminsFinishTogether_ShouldMakeOneAnchorOnly()
    {
        var premier = (await _Service.DefiEnregistrementAsync(Admin, "admin@example.com", "Clé", true, CancellationToken.None)).Valeur!;
        var second = (await _Service.DefiEnregistrementAsync("oid-admin2", "admin2@example.com", "Clé", true, CancellationToken.None)).Valeur!;

        var service = new ServicePasskeys("local", new StockLent(_Stock), new VerificateurSimule(), _Defis, _Portees, _Clock, NullLogger.Instance);
        var ensemble = await Task.WhenAll(service.EnregistrerAsync(premier.Id, Creation(premier), Admin, CancellationToken.None),
            service.EnregistrerAsync(second.Id, Creation(second), "oid-admin2", CancellationToken.None));

        // Either one may finish first: a single anchor, the other waits, without fixing which.
        Assert.Multiple(() =>
        {
            Assert.That(ensemble.Count(r => r.Valeur?.Etat == EtatPasskey.Active), Is.EqualTo(1), "une seule ancre");
            Assert.That(ensemble.Count(r => r.Valeur?.Etat == EtatPasskey.EnAttente), Is.EqualTo(1), "sans contre-signature, l'autre attend");
        });
    }

    // Countersignature: the targeted passkey, removed after the service's last read and before the write, is not recreated as active.
    [Test]
    public async Task ContresignerAsync_WhenPasskeyRemovedBeforeTheWrite_ShouldStayRemoved()
    {
        await EnregistrerAsync(Admin, admin: true);
        var attente = await EnregistrerAsync(Alice, admin: false);
        var defi = (await _Service.DefiContresignatureAsync(Admin, attente.Id, CancellationToken.None)).Valeur!;
        var reponse = await ReponseAsync(defi, Admin);
        var service = new ServicePasskeys("local", new StockRetirantAvantEcriture(_Stock, attente.Id), new VerificateurSimule(), _Defis, _Portees, _Clock,
            NullLogger.Instance);

        var resultat = await service.ContresignerAsync(defi.Id, reponse, Admin, CancellationToken.None);

        var restantes = await _Service.DeAsync(Alice, CancellationToken.None);
        Assert.Multiple(() =>
        {
            Assert.That(restantes, Is.Empty, "retirée, elle le reste");
            Assert.That(resultat.Refus, Is.EqualTo(CodesPasskey.ContresignatureRefusee));
        });
    }

    // --- Aides ---

    private PorteePasskey Portee(int nombre = 3, IReadOnlyList<string>? cibles = null) =>
        new("local", "dc-prod", Alice, [Redemarrer], cibles ?? [], nombre, _Clock.GetUtcNow().AddMinutes(30), null);

    private Ordre Ordre(string oid = Alice, string datacenter = "dc-prod", string? numero = "11131.26A-1")
    {
        var now = _Clock.GetUtcNow();
        return new Ordre(VersionsContrat.Courante, NumeroOrdre.Nouveau(), now, now.AddSeconds(30), "local", datacenter,
            new Emetteur(oid, null, NatureEmetteur.Personne, null, numero), null, new Geste(GestesVeto.Armement, []));
    }

    private static ProxmoxWrite Reboot(int vmid) => new(HttpMethod.Post, $"/nodes/pve1/qemu/{vmid}/status/reboot", null);

    private async Task<PasskeyConnue> EnregistrerAsync(string oid, bool admin)
    {
        var defi = (await _Service.DefiEnregistrementAsync(oid, oid + "@example.com", "Clé", admin, CancellationToken.None)).Valeur!;
        var reponse = new JsonObject { ["simule"] = true, ["challenge"] = JsonNode.Parse(defi.Options)!["challenge"]!.GetValue<string>() };
        return (await _Service.EnregistrerAsync(defi.Id, reponse.ToJsonString(), oid, CancellationToken.None)).Valeur!;
    }

    private async Task PasskeyActiveAsync(string oid)
    {
        var passkey = await EnregistrerAsync(oid, admin: false);
        await _Stock.EcrireAsync(passkey with { Etat = EtatPasskey.Active }, CancellationToken.None);
    }

    private async Task<string> ReponseAsync(DefiEmis defi, string oid)
    {
        var id = (await _Service.DeAsync(oid, CancellationToken.None)).First(p => p.Etat == EtatPasskey.Active).Id;
        return new JsonObject
        {
            ["simule"] = true, ["id"] = id, ["challenge"] = JsonNode.Parse(defi.Options)!["challenge"]!.GetValue<string>()
        }.ToJsonString();
    }

    private static string Creation(DefiEmis defi) =>
        new JsonObject { ["simule"] = true, ["challenge"] = JsonNode.Parse(defi.Options)!["challenge"]!.GetValue<string>() }.ToJsonString();

    /// <summary>Simulated verifier that lets a concurrent action (<paramref name="pendant" />) through in the middle of verifying a signature.</summary>
    private sealed class VerificateurRetarde(Func<Task> pendant) : IVerificateurPasskey
    {
        private readonly VerificateurSimule _Simule = new();

        public bool Simule => _Simule.Simule;

        public string OptionsCreation(byte[] userHandle, string upn, byte[] defi, IEnumerable<PasskeyConnue> exclure) => _Simule.OptionsCreation(userHandle, upn, defi, exclure);

        public Task<NouvelleCle?> VerifierCreationAsync(string options, string reponse, CancellationToken ct) => _Simule.VerifierCreationAsync(options, reponse, ct);

        public string OptionsAssertion(byte[] defi, IEnumerable<PasskeyConnue> permises) => _Simule.OptionsAssertion(defi, permises);

        public async Task<uint?> VerifierAssertionAsync(string options, string reponse, PasskeyConnue stockee, CancellationToken ct)
        {
            await pendant();
            return await _Simule.VerifierAssertionAsync(options, reponse, stockee, ct);
        }
    }

    /// <summary>
    ///     Store where the targeted passkey is removed (by an admin) once the signature is verified (first write in one piece, the
    ///     admin's counter): just after the following read, or on entering the next one-piece write, before any decision.
    /// </summary>
    private sealed class StockRetirantAvantEcriture(StockPasskeysMemoire stock, string cible) : IStockPasskeys
    {
        private bool _Verifiee;
        private bool _Retiree;

        public async Task<IReadOnlyList<PasskeyConnue>> ListerAsync(CancellationToken ct)
        {
            var liste = await stock.ListerAsync(ct);
            await RetirerUneFoisAsync(ct);
            return liste;
        }

        public Task EcrireAsync(PasskeyConnue passkey, CancellationToken ct) => stock.EcrireAsync(passkey, ct);

        public Task RetirerAsync(string id, CancellationToken ct) => stock.RetirerAsync(id, ct);

        public Task<string?> RetirerSiAsync(string id, Func<IReadOnlyList<PasskeyConnue>, string?> refus, CancellationToken ct) => stock.RetirerSiAsync(id, refus, ct);

        public async Task<PasskeyConnue?> ChangerAsync(Func<IReadOnlyList<PasskeyConnue>, PasskeyConnue?> choix, CancellationToken ct)
        {
            await RetirerUneFoisAsync(ct);
            var ecrite = await stock.ChangerAsync(choix, ct);
            _Verifiee = true;
            return ecrite;
        }

        private async Task RetirerUneFoisAsync(CancellationToken ct)
        {
            if (!_Verifiee || _Retiree)
                return;
            _Retiree = true;
            await stock.RetirerAsync(cible, ct);
        }
    }

    /// <summary>Store where each read yields before answering: two procedures read the same state before writing.</summary>
    private sealed class StockLent(StockPasskeysMemoire stock) : IStockPasskeys
    {
        public async Task<IReadOnlyList<PasskeyConnue>> ListerAsync(CancellationToken ct)
        {
            var liste = await stock.ListerAsync(ct);
            await Task.Delay(50, ct);
            return liste;
        }

        public Task EcrireAsync(PasskeyConnue passkey, CancellationToken ct) => stock.EcrireAsync(passkey, ct);

        public Task RetirerAsync(string id, CancellationToken ct) => stock.RetirerAsync(id, ct);

        public Task<string?> RetirerSiAsync(string id, Func<IReadOnlyList<PasskeyConnue>, string?> refus, CancellationToken ct) => stock.RetirerSiAsync(id, refus, ct);

        public Task<PasskeyConnue?> ChangerAsync(Func<IReadOnlyList<PasskeyConnue>, PasskeyConnue?> choix, CancellationToken ct) => stock.ChangerAsync(choix, ct);
    }

    /// <summary>Store whose targeted passkey is removed just after the first read (removal by an admin between the read and the write).</summary>
    private sealed class StockRetirantALaLecture(StockPasskeysMemoire stock, string id) : IStockPasskeys
    {
        public async Task<IReadOnlyList<PasskeyConnue>> ListerAsync(CancellationToken ct)
        {
            var liste = await stock.ListerAsync(ct);
            await stock.RetirerAsync(id, ct);
            return liste;
        }

        public Task EcrireAsync(PasskeyConnue passkey, CancellationToken ct) => stock.EcrireAsync(passkey, ct);

        public Task RetirerAsync(string id, CancellationToken ct) => stock.RetirerAsync(id, ct);

        public Task<string?> RetirerSiAsync(string id, Func<IReadOnlyList<PasskeyConnue>, string?> refus, CancellationToken ct) => stock.RetirerSiAsync(id, refus, ct);

        public Task<PasskeyConnue?> ChangerAsync(Func<IReadOnlyList<PasskeyConnue>, PasskeyConnue?> choix, CancellationToken ct) => stock.ChangerAsync(choix, ct);
    }

    private sealed class Clock : TimeProvider
    {
        private DateTimeOffset _Now = new(2026, 11, 2, 14, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => _Now;

        public void Avancer(TimeSpan duree) => _Now += duree;
    }
}
