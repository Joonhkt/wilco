using System.Text.Json.Nodes;
using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Proxmox;
using Wilco.Api.Services;
using Wilco.Api.Tests.Support;
using Wilco.Connecteur.Proxmox;
using Wilco.Connecteur.Zone;
using Wilco.Connecteur.Zone.Passkeys;
using Wilco.Contrats;

namespace Wilco.Api.Tests.Passkeys;

/// <summary>
///     API tokens signed by passkey at creation: each write of the token is checked again by the connector against the signed
///     scope (action families, targets, end, passkey still active); out of scope refused and audited; a read token has nothing to sign.
/// </summary>
[TestFixture]
public sealed class JetonsSignesTests
{
    private const string Alice = "oid-alice";
    private const string Reference = "jeton:abc";
    private Clock _Clock = null!;
    private StockPasskeysMemoire _Stock = null!;
    private ServicePasskeys _Service = null!;

    [SetUp]
    public async Task SetUp()
    {
        _Clock = new Clock();
        _Stock = new StockPasskeysMemoire();
        _Service = new ServicePasskeys("local", _Stock, new VerificateurSimule(), new DefisPasskey(_Clock), new RegistrePortees(_Clock), _Clock,
            NullLogger.Instance);
        var defi = (await _Service.DefiEnregistrementAsync(Alice, "alice@example.com", "Clé", false, CancellationToken.None)).Valeur!;
        var reponse = new JsonObject { ["simule"] = true, ["challenge"] = JsonNode.Parse(defi.Options)!["challenge"]!.GetValue<string>() };
        var passkey = (await _Service.EnregistrerAsync(defi.Id, reponse.ToJsonString(), Alice, CancellationToken.None)).Valeur!;
        await _Stock.EcrireAsync(passkey with { Etat = EtatPasskey.Active }, CancellationToken.None);
    }

    [Test]
    public async Task VerifierJetonAsync_WhenWriteInSignedFamilies_ShouldCountEachOperationUnderTheSignedCap()
    {
        var preuve = await SignerAsync(["11", "12"]);

        Assert.Multiple(async () =>
        {
            // An operation (same number) counts once, whatever its number of calls (signed cap).
            for (var i = 0; i < 5; i++)
                Assert.That(await _Service.VerifierJetonAsync(preuve, Reference, Ordre("11131.26A-1"), Reboot(100 + i), CancellationToken.None), Is.Null);
            for (var n = 2; n <= PorteePasskey.NombreLimite; n++)
                Assert.That(await _Service.VerifierJetonAsync(preuve, Reference, Ordre($"11131.26A-{n}"), Reboot(104), CancellationToken.None), Is.Null);
            Assert.That(await _Service.VerifierJetonAsync(preuve, Reference, Ordre("11131.26A-999"), Reboot(104), CancellationToken.None),
                Is.EqualTo(CodesPasskey.PorteeDepassee), "au-delà du nombre signé");
        });
    }

    [Test]
    public async Task VerifierJetonAsync_WhenGestureOutsideSignedFamilies_ShouldRefuse()
    {
        var preuve = await SignerAsync(["12"]);

        Assert.That(await _Service.VerifierJetonAsync(preuve, Reference, Ordre("11131.26A-1"), Reboot(104), CancellationToken.None),
            Is.EqualTo(CodesVeto.NonArme));
    }

    [Test]
    public async Task VerifierJetonAsync_WhenOtherDatacenterOrPerson_ShouldRefuse()
    {
        var preuve = await SignerAsync(["11"]);

        Assert.Multiple(async () =>
        {
            Assert.That(await _Service.VerifierJetonAsync(preuve, Reference, Ordre("11131.26A-1") with { Datacenter = "dc-autre" }, Reboot(104),
                CancellationToken.None), Is.EqualTo(CodesVeto.NonArme), "autre datacenter");
            Assert.That(await _Service.VerifierJetonAsync(preuve, Reference, Ordre("11131.26A-1", "oid-bob"), Reboot(104), CancellationToken.None),
                Is.EqualTo(CodesVeto.NonArme), "autre personne");
        });
    }

    [Test]
    public async Task VerifierJetonAsync_WhenSignedScopeIsOver_ShouldRefuse()
    {
        var preuve = await SignerAsync(["11"]);
        _Clock.Avancer(TimeSpan.FromDays(8));

        Assert.That(await _Service.VerifierJetonAsync(preuve, Reference, Ordre("11131.26A-1"), Reboot(104), CancellationToken.None),
            Is.EqualTo(CodesPasskey.PorteeRefusee));
    }

    [Test]
    public async Task VerifierJetonAsync_WhenPasskeyRevoked_ShouldRefuse()
    {
        var preuve = await SignerAsync(["11"]);
        var passkey = (await _Service.DeAsync(Alice, CancellationToken.None)).Single();
        await _Stock.RetirerAsync(passkey.Id, CancellationToken.None);

        Assert.That(await _Service.VerifierJetonAsync(preuve, Reference, Ordre("11131.26A-1"), Reboot(104), CancellationToken.None),
            Is.EqualTo(CodesPasskey.SignatureRefusee));
    }

    [Test]
    public async Task VerifierJetonAsync_WhenStoredScopeWidenedOrMovedToAnotherToken_ShouldRefuse()
    {
        var preuve = await SignerAsync(["12"]);
        var elargie = preuve with { Portee = preuve.Portee with { Gestes = ["11", "12"] } };

        Assert.Multiple(async () =>
        {
            Assert.That(await _Service.VerifierJetonAsync(elargie, Reference, Ordre("11131.26A-1"), Reboot(104), CancellationToken.None),
                Is.EqualTo(CodesPasskey.SignatureRefusee));
            Assert.That(await _Service.VerifierJetonAsync(preuve, "jeton:autre", Ordre("12131.26A-1"), Reboot(104), CancellationToken.None),
                Is.EqualTo(CodesPasskey.PorteeRefusee));
        });
    }

    [Test]
    public void Couvre_WhenFamilyAndCriticalGesture_ShouldNeverCoverIt()
    {
        var now = _Clock.GetUtcNow();
        var famille = new PorteePasskey("local", "dc-prod", Alice, ["11"], [], PorteePasskey.NombreLimite, now.AddDays(1), null);
        var suppression = new ProxmoxWrite(HttpMethod.Delete, "/nodes/pve1/qemu/104", null);

        Assert.Multiple(() =>
        {
            Assert.That(famille.EstBienFormee(), Is.True);
            Assert.That(famille.Couvre(Ordre("11731.26A-1"), suppression, now), Is.False, "supprimer une VM n'est jamais dans une famille");
            Assert.That((famille with { Gestes = ["1173"], Cibles = ["qemu/104"] }).Couvre(Ordre("11731.26A-1"), suppression, now), Is.True);
        });
    }

    [Test]
    public async Task VerifierAsync_WhenTokenWriteOnPasskeyProduction_ShouldUseOnlyTheTokenScopeAndAuditARefusal()
    {
        var (armement, scopes, audit) = Veto();
        var jeton = new AppUser(Alice, "alice@example.com", [], null, null) { TokenId = 7 };
        scopes.VerifyAsync(7, "dc-prod", Arg.Any<Ordre>(), Arg.Any<ProxmoxWrite?>(), Arg.Any<CancellationToken>()).Returns(CodesVeto.NonArme, (string?)null);

        var refus = await VerifierAsync(armement, jeton);
        var accepte = await VerifierAsync(armement, jeton);

        Assert.Multiple(async () =>
        {
            Assert.That(refus?.Code, Is.EqualTo(CodesVeto.NonArme));
            Assert.That(accepte, Is.Null, "couverte par la portée signée du jeton, sans portée signée à l'écran");
            await audit.Received(1).LogAsync(jeton, AuditActions.Arm, AuditEntityTypes.Security, "dc-prod",
                Arg.Is<AuditContext>(c => !c.Success));
        });
    }

    /// <summary>A question takes the number of the action asked, signed on screen or by the token, never the one of another action.</summary>
    [TestCase("1392", 1392, "1392")]
    [TestCase("1392", 3254, null)]
    [TestCase("1392", 0, null, TestName = "NumeroterAsync_WhenTheQuestionNamesNoAction_ShouldGiveNoNumber")]
    [TestCase("1392", 1397, "1397")]
    public async Task NumeroterAsync_WhenTheCoreOnlyAsks_ShouldGiveTheNumberOfThatActionOnly(string premier, int demande, string? attendu)
    {
        var (armement, scopes, audit) = Veto();
        var jeton = new AppUser(Alice, "alice@example.com", [], null, null) { TokenId = 7 };
        scopes.GesturesAsync(7, Arg.Any<Ordre>(), Arg.Any<ProxmoxWrite?>(), Arg.Any<CancellationToken>()).Returns([premier, "1397"]);
        audit.ReserveNumberAsync(Arg.Any<OperationCode>(), Arg.Any<DatacenterRecord>(), Arg.Any<CancellationToken>()).Returns(c => $"{c.Arg<OperationCode>()}1.26A-1");
        OperationScope.Direct = new DirectNumbers();
        var ordre = Ordre("") with { Emetteur = new Emetteur(Alice, null, NatureEmetteur.Personne, null, null) };

        var numerote = await armement.NumeroterAsync(jeton, TestData.Datacenter("dc-prod"), ordre,
            demande == 0 ? null : new OperationCode(demande / 100, demande % 100), CancellationToken.None);

        Assert.That(numerote.Emetteur.NumeroOperation?[..4], Is.EqualTo(attendu));
    }

    [Test]
    public async Task VerifierAsync_WhenPersonNotByToken_ShouldNotAskTheTokenScope()
    {
        var (armement, scopes, _) = Veto();

        var refus = await VerifierAsync(armement, new AppUser(Alice, "alice@example.com", [], null, null));

        Assert.Multiple(async () =>
        {
            Assert.That(refus?.Code, Is.EqualTo(CodesVeto.NonArme), "sans portée signée à l'écran");
            await scopes.DidNotReceiveWithAnyArgs().VerifyAsync(default, default!, default!, default, default);
        });
    }

    [TestCase(ApiTokenScopes.ReadAll)]
    [TestCase("vms:r,nodes:r")]
    public void Families_WhenTokenIsReadOnly_ShouldSignNothing(string scope) =>
        Assert.Multiple(() =>
        {
            Assert.That(ApiTokenGestures.Writes(scope), Is.False);
            Assert.That(ApiTokenGestures.Families(scope), Is.Empty);
        });

    [Test]
    public void Families_WhenTokenWrites_ShouldListItsObjectFamilies() =>
        Assert.Multiple(() =>
        {
            Assert.That(ApiTokenGestures.Families("vms:w,nodes:r"), Is.EqualTo(new[] { "11", "12", "14" }));
            Assert.That(ApiTokenGestures.Families(ApiTokenScopes.WriteAll), Does.Contain("23").And.Contain("31"));
            Assert.That(ApiTokenGestures.Writes(null), Is.True, "jeton d'avant : tous les droits");
            Assert.That(ApiTokenGestures.Families(ApiTokenScopes.WriteAll).All(ApiTokenGestures.IsFamily), Is.True);
        });

    private async Task<PreuvePortee> SignerAsync(IReadOnlyList<string> familles)
    {
        var portee = new PorteePasskey("local", "dc-prod", Alice, familles, [], PorteePasskey.NombreLimite, _Clock.GetUtcNow().AddDays(7), Reference);
        var defi = (await _Service.DefiArmementAsync(portee, TimeSpan.FromDays(30), CancellationToken.None)).Valeur!;
        var id = (await _Service.DeAsync(Alice, CancellationToken.None)).First(p => p.Etat == EtatPasskey.Active).Id;
        var reponse = new JsonObject { ["simule"] = true, ["id"] = id, ["challenge"] = JsonNode.Parse(defi.Options)!["challenge"]!.GetValue<string>() };
        var resultat = await _Service.SignerPreuveAsync(defi.Id, reponse.ToJsonString(), Alice, CancellationToken.None);
        Assert.That(resultat.Refus, Is.Null);
        return resultat.Valeur!;
    }

    private Ordre Ordre(string numero, string oid = Alice)
    {
        var now = _Clock.GetUtcNow();
        return new Ordre(VersionsContrat.Courante, NumeroOrdre.Nouveau(), now, now.AddSeconds(30), "local", "dc-prod",
            new Emetteur(oid, null, NatureEmetteur.Personne, null, numero), null, new Geste(GestesVeto.Armement, []));
    }

    private static ProxmoxWrite Reboot(int vmid) => new(HttpMethod.Post, $"/nodes/pve1/qemu/{vmid}/status/reboot", null);

    private static (ArmementCoeur Armement, IPasskeyTokenScopes Scopes, IAuditService Audit) Veto()
    {
        var settings = Substitute.For<ISettingsService>();
        settings.GetInteger(SecuritySettings.ArmingMinutes).Returns(30);
        settings.GetBoolean(ZoneSettings.ProductionPasskey).Returns(true);
        var portees = new RegistrePortees(TimeProvider.System);
        var datacenters = Substitute.For<IDatacenterRepository>();
        datacenters.GetAsync("dc-prod", Arg.Any<CancellationToken>()).Returns(TestData.Datacenter("dc-prod"));
        var scopes = Substitute.For<IPasskeyTokenScopes>();
        var audit = Substitute.For<IAuditService>();
        return (new ArmementCoeur(new ArmingService(TimeProvider.System, settings, portees), Substitute.For<ITokenArmingGrants>(), datacenters,
            Substitute.For<IPbsServerRepository>(), audit, portees, settings, scopes), scopes, audit);
    }

    private static async Task<RefusArmement?> VerifierAsync(ArmementCoeur armement, AppUser user)
    {
        using var portee = armement.Ouvrir(user, TestData.Datacenter("dc-prod"));
        var now = DateTimeOffset.UtcNow;
        var ordre = new Ordre(VersionsContrat.Courante, NumeroOrdre.Nouveau(), now, now.AddSeconds(30), "local", "dc-prod",
            new Emetteur(user.Id, user.Email, NatureEmetteur.Personne, null, "11131.26A-1"), portee.Id, new Geste(GestesVeto.Armement, []));
        return await armement.VerifierAsync(ordre, new ProxmoxWrite(HttpMethod.Post, "/nodes/pve1/qemu/104/status/reboot", null), CancellationToken.None);
    }

    private sealed class Clock : TimeProvider
    {
        private DateTimeOffset _Now = new(2026, 11, 2, 14, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => _Now;

        public void Avancer(TimeSpan duree) => _Now += duree;
    }
}
