using Wilco.Connecteur.Zone;
using Wilco.Contrats;

namespace Wilco.Api.Tests.Tunnel;

[TestFixture]
public sealed class JournalOrdresTests
{
    private sealed class Horloge : TimeProvider
    {
        public DateTimeOffset Maintenant { get; set; } = DateTimeOffset.UtcNow;

        public override DateTimeOffset GetUtcNow() => Maintenant;
    }

    private static Resultat Ok(string id) => new(id, StatutResultat.Ok, null, null, null, null, null, 1);

    private static Resultat Refus(string id, string code) => new(id, StatutResultat.Refuse, code, null, null, null, null, 1);

    private static List<LigneJournal> Trois(JournalOrdres journal) =>
    [
        journal.Noter("a1", "dc1", "ecriture", Ok("a1")),
        journal.Noter("", "", "ecriture", Refus("", "SignatureFausse")),
        journal.Noter("a3", "dc1", "autoriser", Refus("a3", "non-arme"))
    ];

    [Test]
    public void Noter_WhenLecture_ShouldNotKeepIssue()
    {
        var journal = new JournalOrdres(TimeProvider.System);

        var ligne = journal.Noter("l1", "dc1", "lecture", Ok("l1"));
        journal.Noter("e1", "dc1", "ecriture", Ok("e1"));

        Assert.Multiple(() =>
        {
            Assert.That(ligne.Ordre, Is.EqualTo("l1"), "la lecture reste dans la chaîne");
            Assert.That(journal.Issue("l1"), Is.Null);
            Assert.That(journal.Issue("e1"), Is.Not.Null);
        });
    }

    [Test]
    public void Noter_WhenOrdersAcceptedAndRefused_ShouldChainEveryLine()
    {
        var journal = new JournalOrdres(TimeProvider.System);

        var lignes = Trois(journal);

        Assert.Multiple(() =>
        {
            Assert.That(lignes.Select(l => l.Statut), Is.EqualTo(new[] { StatutResultat.Ok, StatutResultat.Refuse, StatutResultat.Refuse }));
            Assert.That(JournalOrdres.VerifierChaine(lignes), Is.True);
            Assert.That(journal.Tete, Is.EqualTo(lignes[^1].Empreinte));
        });
    }

    [Test]
    public void VerifierChaine_WhenLineModifiedRemovedOrInserted_ShouldDetectIt()
    {
        var lignes = Trois(new JournalOrdres(TimeProvider.System));
        var modifiee = lignes.ToList();
        modifiee[1] = modifiee[1] with { Code = "" };
        var retiree = new List<LigneJournal> { lignes[0], lignes[2] };
        var inseree = new List<LigneJournal> { lignes[0], lignes[0] with { Numero = 2 }, lignes[1], lignes[2] };

        Assert.Multiple(() =>
        {
            Assert.That(JournalOrdres.VerifierChaine(modifiee), Is.False);
            Assert.That(JournalOrdres.VerifierChaine(retiree), Is.False);
            Assert.That(JournalOrdres.VerifierChaine(inseree), Is.False);
        });
    }

    [Test]
    public void Issue_WhenAskedWithinFifteenMinutes_ShouldGiveResultThenForgetIt()
    {
        var temps = new Horloge();
        var journal = new JournalOrdres(temps);
        journal.Noter("a1", "dc1", "ecriture", Ok("a1"));

        var avant = journal.Issue("a1");
        temps.Maintenant += TimeSpan.FromMinutes(16);

        Assert.Multiple(() =>
        {
            Assert.That(avant?.Statut, Is.EqualTo(StatutResultat.Ok));
            Assert.That(journal.Issue("a1"), Is.Null);
            Assert.That(journal.Issue(""), Is.Null, "un refus sans numéro authentique n'est jamais une issue");
        });
    }
}
