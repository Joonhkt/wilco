using Microsoft.Extensions.Configuration;
using Wilco.Contrats;

namespace Wilco.Portail.Tests;

/// <summary>Screen settings pushed by the core: taken within bounds, kept when a push has none, on the first page only.</summary>
[TestFixture]
public sealed class ReglagesPoussesPortailTests
{
    private static readonly ReglagesPortail _Base = ReglagesPortail.Lire(new ConfigurationBuilder().Build());

    [Test]
    public void Sur_WhenTheCoreNeverPushed_ShouldKeepThePortalDefaults()
    {
        var courant = new ReglagesPoussesPortail().Sur(_Base);

        Assert.That(courant, Is.EqualTo(_Base));
    }

    [Test]
    public void Sur_WhenTheCorePushedSettings_ShouldReplaceThresholdStaleAgeAndSupport()
    {
        var pousses = new ReglagesPoussesPortail();
        pousses.Recevoir(new ReglagesEcransPortail(80, 120, "  https://aide.example.com  "));

        var courant = pousses.Sur(_Base);

        Assert.Multiple(() =>
        {
            Assert.That(courant.SeuilAlertePourcent, Is.EqualTo(80));
            Assert.That(courant.DonneesAnciennesSecondes, Is.EqualTo(120));
            Assert.That(courant.ContactSupport, Is.EqualTo("https://aide.example.com"));
            Assert.That(courant.SessionMinutes, Is.EqualTo(_Base.SessionMinutes), "le reste ne bouge pas");
        });
    }

    [TestCase(0, 30)]
    [TestCase(101, 30)]
    [TestCase(90, 0)]
    [TestCase(90, 86401)]
    public void Recevoir_WhenOutOfBounds_ShouldKeepThePreviousOnes(int seuil, int age)
    {
        var pousses = new ReglagesPoussesPortail();
        pousses.Recevoir(new ReglagesEcransPortail(70, 60, null));

        pousses.Recevoir(new ReglagesEcransPortail(seuil, age, null));
        pousses.Recevoir(null);

        Assert.That(pousses.Sur(_Base).SeuilAlertePourcent, Is.EqualTo(70));
    }

    [Test]
    public void Sur_WhenSupportIsBlank_ShouldShowNoContact()
    {
        var pousses = new ReglagesPoussesPortail();
        pousses.Recevoir(new ReglagesEcransPortail(90, 30, "   "));

        Assert.That(pousses.Sur(_Base with { ContactSupport = "ancien@example.com" }).ContactSupport, Is.Null);
    }

    [Test]
    public void Recevoir_WhenTheCoreSyncsAWholePush_ShouldApplySettingsFromTheFirstPageOnly()
    {
        var dossier = Path.Combine(Path.GetTempPath(), "portail-reglages-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dossier);
        try
        {
            var magasin = new MagasinPortail(Path.Combine(dossier, "portail.db"));
            var pousses = new ReglagesPoussesPortail();
            var sync = new ServeurSync(magasin, TimeProvider.System, reglagesPousses: pousses);
            var reglages = new ReglagesEcransPortail(75, 45, null);
            var emise = DateTimeOffset.UnixEpoch;

            sync.Recevoir(new PousseeVues(RegleSync.Version, emise, [], Partie: 1, Parties: 2, Reglages: reglages));
            var avantFin = pousses.Sur(_Base).SeuilAlertePourcent;
            sync.Recevoir(new PousseeVues(RegleSync.Version, emise, [], Partie: 2, Parties: 2));

            Assert.Multiple(() =>
            {
                Assert.That(avantFin, Is.EqualTo(_Base.SeuilAlertePourcent), "rien n'est pris avant la dernière page");
                Assert.That(pousses.Sur(_Base).SeuilAlertePourcent, Is.EqualTo(75));
            });
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            Directory.Delete(dossier, true);
        }
    }

    [Test]
    public void Decouper_WhenThePushIsSplit_ShouldPutTheSettingsOnTheFirstPageOnly()
    {
        var t = DateTimeOffset.UnixEpoch;
        var vues = Enumerable.Range(0, 40).Select(i => new VueClient("c" + i, "Client " + i, [])).ToList();
        var poussee = new PousseeVues(RegleSync.Version, t, vues, Reglages: new ReglagesEcransPortail(90, 30, "https://aide.example.com"));

        var decoupe = DecoupageSync.Decouper(poussee, 1200);

        Assert.Multiple(() =>
        {
            Assert.That(decoupe.Pages.Count, Is.GreaterThan(1));
            Assert.That(decoupe.Pages[0].Reglages, Is.Not.Null);
            Assert.That(decoupe.Pages.Skip(1).Select(p => p.Reglages), Is.All.Null);
            Assert.That(decoupe.Pages.All(p => SerialisationSync.Ecrire(p).Length <= 1200), Is.True);
        });
    }
}
