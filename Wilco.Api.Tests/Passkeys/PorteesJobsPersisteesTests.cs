using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Connecteur.Proxmox;
using Wilco.Connecteur.Zone;
using Wilco.Connecteur.Zone.Passkeys;
using Wilco.Contrats;

namespace Wilco.Api.Tests.Passkeys;

/// <summary>
///     Persisted scope of a scheduled job, a recurrence or an API token (PO decision: nothing in prod without it): signed once,
///     kept, checked again by the connector at each execution, bounded by its end and its number (series).
/// </summary>
[TestFixture]
public sealed class PorteesJobsPersisteesTests
{
    private const string Alice = "oid-alice";
    private const string Reference = "plan:12";
    private Clock _Clock = null!;
    private RegistrePortees _Portees = null!;
    private StockPasskeysMemoire _Stock = null!;
    private ServicePasskeys _Service = null!;

    [SetUp]
    public async Task SetUp()
    {
        _Clock = new Clock();
        _Portees = new RegistrePortees(_Clock);
        _Stock = new StockPasskeysMemoire();
        _Service = new ServicePasskeys("local", _Stock, new VerificateurSimule(), new DefisPasskey(_Clock), _Portees, _Clock, NullLogger.Instance);
        var defi = (await _Service.DefiEnregistrementAsync(Alice, "alice@example.com", "Clé", false, CancellationToken.None)).Valeur!;
        var reponse = new JsonObject { ["simule"] = true, ["challenge"] = JsonNode.Parse(defi.Options)!["challenge"]!.GetValue<string>() };
        var passkey = (await _Service.EnregistrerAsync(defi.Id, reponse.ToJsonString(), Alice, CancellationToken.None)).Valeur!;
        await _Stock.EcrireAsync(passkey with { Etat = EtatPasskey.Active }, CancellationToken.None);
    }

    [Test]
    public async Task RearmerAsync_WhenProofIsValid_ShouldCoverOnlyThisRunOfTheJob()
    {
        var preuve = await SignerAsync(Portee(runs: 3));

        var refus = await _Service.RearmerAsync(preuve, Reference, "job-a", _Clock.GetUtcNow().AddHours(2), CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(refus, Is.Null);
            Assert.That(_Portees.Consommer(Ordre("11131.26A-1", "job-a"), Reboot(104)), Is.Null, "le lancement armé");
            Assert.That(_Portees.Consommer(Ordre("11131.26A-2", "job-b"), Reboot(104)), Is.EqualTo(CodesVeto.NonArme), "un autre job");
            Assert.That(_Portees.Consommer(Ordre("11131.26A-3", null), Reboot(104)), Is.EqualTo(CodesVeto.NonArme), "hors job");
        });
    }

    [Test]
    public async Task SignerPreuveAsync_WhenScopeHasNoJobReference_ShouldRefuseAndArmNothing()
    {
        var defi = (await _Service.DefiArmementAsync(Portee(runs: 1) with { Job = null }, TimeSpan.FromDays(30), CancellationToken.None)).Valeur!;

        var resultat = await _Service.SignerPreuveAsync(defi.Id, Reponse(defi), Alice, CancellationToken.None);

        Assert.That(resultat.Refus, Is.EqualTo(CodesPasskey.DefiInvalide));
    }

    [Test]
    public async Task RearmerAsync_WhenSeriesExhausted_ShouldRefuse()
    {
        var preuve = await SignerAsync(Portee(runs: 2));
        var fin = _Clock.GetUtcNow().AddHours(1);

        Assert.Multiple(async () =>
        {
            Assert.That(await _Service.RearmerAsync(preuve, Reference, "job-c1", fin, CancellationToken.None), Is.Null);
            Assert.That(await _Service.RearmerAsync(preuve, Reference, "job-c2", fin, CancellationToken.None), Is.Null);
            Assert.That(await _Service.RearmerAsync(preuve, Reference, "job-c3", fin, CancellationToken.None), Is.EqualTo(CodesPasskey.PorteeDepassee));
        });
    }

    [Test]
    public async Task RearmerAsync_WhenConnectorRestartsOnSameDataFile_ShouldKeepItsOwnRunCount()
    {
        var fichier = Path.Combine(Path.GetTempPath(), "wilco-compteur-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            using var compteur = new CompteurPorteesFichier(fichier, _Clock);
            _Service = new ServicePasskeys("local", _Stock, new VerificateurSimule(), new DefisPasskey(_Clock), _Portees, _Clock, NullLogger.Instance, compteur);
            var preuve = await SignerAsync(Portee(runs: 1));
            var fin = _Clock.GetUtcNow().AddHours(1);
            var premier = await _Service.RearmerAsync(preuve, Reference, "job-r1", fin, CancellationToken.None);
            using var relu = new CompteurPorteesFichier(fichier, _Clock);
            var redemarre = new ServicePasskeys("local", _Stock, new VerificateurSimule(), new DefisPasskey(_Clock), _Portees, _Clock, NullLogger.Instance, relu);

            Assert.Multiple(async () =>
            {
                Assert.That(premier, Is.Null);
                Assert.That(await redemarre.RearmerAsync(preuve, Reference, "job-r2", fin, CancellationToken.None), Is.EqualTo(CodesPasskey.PorteeDepassee),
                    "le compte vient du connecteur, pas du cœur");
            });
        }
        finally
        {
            File.Delete(fichier);
        }
    }

    [Test]
    public async Task RearmerAsync_WhenProofIsForged_ShouldNotUseTheSeries()
    {
        var preuve = await SignerAsync(Portee(runs: 1));
        var fausse = preuve with { Reponse = preuve.Reponse.Replace("\"simule\":true", "\"simule\":false", StringComparison.Ordinal) };
        var fin = _Clock.GetUtcNow().AddHours(1);

        var refus = await _Service.RearmerAsync(fausse, Reference, "job-x", fin, CancellationToken.None);

        Assert.Multiple(async () =>
        {
            Assert.That(refus, Is.EqualTo(CodesPasskey.SignatureRefusee));
            Assert.That(await _Service.RearmerAsync(preuve, Reference, "job-y", fin, CancellationToken.None), Is.Null, "la vraie preuve garde sa série");
        });
    }

    [Test]
    public async Task LierAuJobParent_WhenParentJobIsCovered_ShouldCoverTheChildForSignedGesturesOnly()
    {
        var preuve = await SignerAsync(Portee(runs: 1));
        await _Service.RearmerAsync(preuve, Reference, "plan-run", _Clock.GetUtcNow().AddHours(1), CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(_Portees.LierAuJobParent("plan-run", Alice, "dc-prod", "11131.26A-9", "enfant"), Is.Null);
            Assert.That(_Portees.Consommer(Ordre("11131.26A-9", "enfant"), Reboot(104)), Is.Null, "l'enfant écrit sous la portée du parent");
            Assert.That(_Portees.Consommer(Ordre("11131.26A-9", "enfant"), Reboot(105)), Is.EqualTo(CodesVeto.NonArme), "cible non signée");
            Assert.That(_Portees.LierAuJobParent("plan-run", Alice, "dc-prod", "11731.26A-9", "autre"), Is.EqualTo(CodesVeto.NonArme), "geste non signé");
            Assert.That(_Portees.LierAuJobParent("plan-run", "bob", "dc-prod", "11131.26A-9", "autre"), Is.EqualTo(CodesVeto.NonArme), "autre personne");
            Assert.That(_Portees.LierAuJobParent("inconnu", Alice, "dc-prod", "11131.26A-9", "autre"), Is.EqualTo(CodesVeto.NonArme), "parent sans portée");
        });
    }

    [Test]
    public async Task RearmerAsync_WhenSignedWindowIsOver_ShouldRefuse()
    {
        var preuve = await SignerAsync(Portee(runs: 5));
        _Clock.Avancer(TimeSpan.FromDays(8));

        Assert.That(await _Service.RearmerAsync(preuve, Reference, "job-d", _Clock.GetUtcNow().AddHours(1), CancellationToken.None),
            Is.EqualTo(CodesPasskey.PorteeRefusee));
    }

    /// <summary>A schedule judged here is signed once: neither a date nor a number of runs stops it.</summary>
    [Test]
    public async Task RearmerAsync_WhenTheScopeHasNoEnd_ShouldAcceptMoreThanAHundredRunsYearsLater()
    {
        var preuve = await SignerAsync(Portee(runs: 1) with { Fin = PorteePasskey.SansFin });
        _Clock.Avancer(TimeSpan.FromDays(800));

        var refus = new List<string?>();
        for (var i = 0; i < 120; i++)
            refus.Add(await _Service.RearmerAsync(preuve, Reference, "job-" + i, _Clock.GetUtcNow().AddHours(1), CancellationToken.None));

        Assert.That(refus, Is.All.Null);
        _Clock.Avancer(TimeSpan.FromHours(2));
        Assert.That(_Portees.Actives(Alice, "dc-prod"), Is.Empty, "chaque passage a sa fin");
    }

    /// <summary>An API key, and a connector outside the stack, keep a signature with an end.</summary>
    [TestCase("jeton:12", "local")]
    [TestCase(Reference, "site-b")]
    public async Task DefiArmementAsync_WhenAScopeWithoutEndIsNotOneOfOurSchedules_ShouldRefuse(string job, string connecteur)
    {
        var defi = await _Service.DefiArmementAsync(Portee(runs: 1) with { Fin = PorteePasskey.SansFin, Job = job, Connecteur = connecteur }, TimeSpan.FromDays(365),
            CancellationToken.None, "site-b");

        Assert.That(defi.Refus, Is.EqualTo(CodesPasskey.PorteeRefusee));
    }

    [Test]
    public async Task RearmerAsync_WhenStoredScopeIsTampered_ShouldRefuseTheSignature()
    {
        var preuve = await SignerAsync(Portee(runs: 1));
        var elargie = preuve with { Portee = preuve.Portee with { NombreMax = 50, Cibles = [] } };
        var autreGeste = preuve with { Portee = preuve.Portee with { Gestes = ["1173"] } };

        Assert.Multiple(async () =>
        {
            Assert.That(await _Service.RearmerAsync(elargie, Reference, "job-e", _Clock.GetUtcNow().AddHours(1), CancellationToken.None),
                Is.EqualTo(CodesPasskey.SignatureRefusee));
            Assert.That(await _Service.RearmerAsync(autreGeste, Reference, "job-e", _Clock.GetUtcNow().AddHours(1), CancellationToken.None),
                Is.EqualTo(CodesPasskey.SignatureRefusee));
        });
    }

    [Test]
    public async Task RearmerAsync_WhenProofUsedForAnotherReference_ShouldRefuse()
    {
        var preuve = await SignerAsync(Portee(runs: 1));

        Assert.That(await _Service.RearmerAsync(preuve, "plan:13", "job-f", _Clock.GetUtcNow().AddHours(1), CancellationToken.None),
            Is.EqualTo(CodesPasskey.PorteeRefusee));
    }

    [Test]
    public async Task RearmerAsync_WhenPasskeyNoLongerActive_ShouldRefuse()
    {
        var preuve = await SignerAsync(Portee(runs: 1));
        var passkey = (await _Service.DeAsync(Alice, CancellationToken.None)).Single();
        await _Stock.EcrireAsync(passkey with { Etat = EtatPasskey.EnAttente }, CancellationToken.None);

        Assert.That(await _Service.RearmerAsync(preuve, Reference, "job-g", _Clock.GetUtcNow().AddHours(1), CancellationToken.None),
            Is.EqualTo(CodesPasskey.SignatureRefusee));
    }

    [Test]
    public async Task PreuvePortee_WhenSerializedAndRead_ShouldStillVerify()
    {
        var preuve = await SignerAsync(Portee(runs: 1));
        var relue = JsonSerializer.Deserialize<PreuvePortee>(JsonSerializer.Serialize(preuve))!;

        Assert.Multiple(async () =>
        {
            Assert.That(await _Service.RearmerAsync(relue, Reference, "job-h", _Clock.GetUtcNow().AddHours(1), CancellationToken.None), Is.Null);
            Assert.That(relue.ToString(), Does.Not.Contain(relue.Reponse).And.Not.Contain(relue.D));
        });
    }

    [TestCase("1173")]
    [TestCase("1273")]
    [TestCase("2373")]
    public void EstBienFormee_WhenCriticalGestureWithoutTarget_ShouldRefuse(string geste)
    {
        var portee = Portee(runs: 1) with { Gestes = [geste], Cibles = [] };

        Assert.Multiple(() =>
        {
            Assert.That(portee.EstBienFormee(), Is.False, "jamais tout le datacenter");
            Assert.That((portee with { Cibles = ["qemu/104"] }).EstBienFormee(), Is.True);
        });
    }

    private PorteePasskey Portee(int runs) =>
        new("local", "dc-prod", Alice, ["1113"], ["qemu/104"], runs, _Clock.GetUtcNow().AddDays(7), Reference);

    private async Task<PreuvePortee> SignerAsync(PorteePasskey portee)
    {
        var defi = (await _Service.DefiArmementAsync(portee, TimeSpan.FromDays(30), CancellationToken.None)).Valeur!;
        var resultat = await _Service.SignerPreuveAsync(defi.Id, Reponse(defi), Alice, CancellationToken.None);
        Assert.That(resultat.Refus, Is.Null);
        Assert.That(_Portees.Actives(Alice, "dc-prod"), Is.Empty, "signer une programmation n'arme rien maintenant");
        return resultat.Valeur!;
    }

    private string Reponse(DefiEmis defi)
    {
        var id = _Service.DeAsync(Alice, CancellationToken.None).Result.First(p => p.Etat == EtatPasskey.Active).Id;
        return new JsonObject
        {
            ["simule"] = true, ["id"] = id, ["challenge"] = JsonNode.Parse(defi.Options)!["challenge"]!.GetValue<string>()
        }.ToJsonString();
    }

    private Ordre Ordre(string numero, string? job)
    {
        var now = _Clock.GetUtcNow();
        return new Ordre(VersionsContrat.Courante, NumeroOrdre.Nouveau(), now, now.AddSeconds(30), "local", "dc-prod",
            new Emetteur(Alice, null, NatureEmetteur.Personne, job, numero), null, new Geste(GestesVeto.Armement, []));
    }

    private static ProxmoxWrite Reboot(int vmid) => new(HttpMethod.Post, $"/nodes/pve1/qemu/{vmid}/status/reboot", null);

    private sealed class Clock : TimeProvider
    {
        private DateTimeOffset _Now = new(2026, 11, 2, 14, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => _Now;

        public void Avancer(TimeSpan duree) => _Now += duree;
    }
}
