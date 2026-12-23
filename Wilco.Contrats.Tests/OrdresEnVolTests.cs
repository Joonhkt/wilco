using System.Security.Cryptography;

namespace Wilco.Contrats.Tests;

/// <summary>Invariant 15: an order in flight at the time of a disconnection is never replayed.</summary>
[TestFixture]
public sealed class OrdresEnVolTests
{
    private static Resultat Ok(string id) => new(id, StatutResultat.Ok, null, null, null, null, null, 1);

    [Test]
    public void Couper_WhenOrdersAreInFlight_ShouldMarkThemUnknownAndReturnTheirNumbers()
    {
        HorlogeManuelle horloge = new(Fabrique.T0);
        OrdresEnVol suivi = new(horloge);
        Assert.That(suivi.Envoyer("a"), Is.True);
        Assert.That(suivi.Envoyer("b"), Is.True);
        Assert.That(suivi.Terminer(Ok("b")), Is.True);

        IReadOnlyList<string> inconnus = suivi.Couper();

        Assert.Multiple(() =>
        {
            Assert.That(inconnus, Is.EqualTo(new[] { "a" }));
            Assert.That(suivi.Etat("a"), Is.EqualTo(EtatOrdreEnVol.IssueInconnue));
            Assert.That(suivi.Etat("b"), Is.EqualTo(EtatOrdreEnVol.Termine));
        });
    }

    [Test]
    public void Envoyer_WhenLecture_ShouldNotTrack()
    {
        OrdresEnVol suivi = new(new HorlogeManuelle(Fabrique.T0));

        bool envoye = suivi.Envoyer("l", lecture: true);

        Assert.Multiple(() =>
        {
            Assert.That(envoye, Is.True);
            Assert.That(suivi.Etat("l"), Is.Null);
            Assert.That(suivi.Terminer(Ok("l")), Is.False, "aucune donnée gardée 15 min");
            Assert.That(suivi.ResultatDe("l"), Is.Null);
        });
    }

    [Test]
    public void Couper_WhenOnlySomeOrdersBelongToTheReplacedSession_ShouldMarkOnlyThose()
    {
        OrdresEnVol suivi = new(new HorlogeManuelle(Fabrique.T0));
        suivi.Envoyer("a");
        suivi.Envoyer("b");

        IReadOnlyList<string> inconnus = suivi.Couper(["a"]);

        Assert.Multiple(() =>
        {
            Assert.That(inconnus, Is.EqualTo(new[] { "a" }));
            Assert.That(suivi.Etat("a"), Is.EqualTo(EtatOrdreEnVol.IssueInconnue));
            Assert.That(suivi.Etat("b"), Is.EqualTo(EtatOrdreEnVol.EnVol));
            Assert.That(suivi.Envoyer("a"), Is.False, "jamais renvoyé");
        });
    }

    [Test]
    public void Envoyer_WhenOrderWasInFlightAtCut_ShouldNeverSendItAgain()
    {
        OrdresEnVol suivi = new(new HorlogeManuelle(Fabrique.T0));
        suivi.Envoyer("a");
        suivi.Couper();

        Assert.That(suivi.Envoyer("a"), Is.False);
    }

    [Test]
    public void Terminer_WhenIssueIsAskedAgainAfterReconnection_ShouldRecordTheResultOnce()
    {
        OrdresEnVol suivi = new(new HorlogeManuelle(Fabrique.T0));
        suivi.Envoyer("a");
        suivi.Couper();

        Assert.Multiple(() =>
        {
            Assert.That(suivi.Terminer(Ok("a")), Is.True);
            Assert.That(suivi.Etat("a"), Is.EqualTo(EtatOrdreEnVol.Termine));
            Assert.That(suivi.ResultatDe("a")!.Statut, Is.EqualTo(StatutResultat.Ok));
            Assert.That(suivi.Terminer(Ok("a")), Is.False);
            Assert.That(suivi.Terminer(Ok("inconnu")), Is.False);
        });
    }

    [Test]
    public void Etat_WhenIssueIsOlderThanRetention_ShouldBeForgotten()
    {
        HorlogeManuelle horloge = new(Fabrique.T0);
        OrdresEnVol suivi = new(horloge);
        suivi.Envoyer("a");
        suivi.Couper();
        horloge.Avancer(TimeSpan.FromMinutes(15) + TimeSpan.FromSeconds(1));

        suivi.Envoyer("b");

        Assert.That(suivi.Etat("a"), Is.Null);
    }

    [Test]
    public void Purger_WhenLongOrderStillRunning_ShouldKeepIt()
    {
        HorlogeManuelle horloge = new(Fabrique.T0);
        OrdresEnVol suivi = new(horloge);
        suivi.Envoyer("long");
        suivi.Envoyer("coupe");
        horloge.Avancer(TimeSpan.FromMinutes(59));
        suivi.Couper(["coupe"]);
        horloge.Avancer(TimeSpan.FromMinutes(1));

        suivi.Envoyer("autre");

        Assert.Multiple(() =>
        {
            Assert.That(suivi.Etat("long"), Is.EqualTo(EtatOrdreEnVol.EnVol), "ordre de 60 min encore en cours : gardé");
            Assert.That(suivi.Etat("coupe"), Is.EqualTo(EtatOrdreEnVol.IssueInconnue), "issue inconnue gardée 15 min depuis la coupure");
            Assert.That(suivi.Envoyer("long"), Is.False, "un numéro en vol ne repart jamais");
            Assert.That(suivi.Terminer(Ok("long")), Is.True, "son résultat tardif est encore reçu");
        });
    }

    [Test]
    public void Verifier_WhenEnvelopeInFlightAtCutIsResentAfterReconnection_ShouldRefuseTheReplay()
    {
        HorlogeManuelle horloge = new(Fabrique.T0);
        using ECDsa cle = Fabrique.NouvelleCle();
        using TrousseauCles trousseau = new();
        trousseau.Ajouter("k1", cle.ExportSubjectPublicKeyInfo());
        VerificateurOrdres connecteur = new(Fabrique.Connecteur, trousseau, new OptionsVerification(), horloge);
        horloge.Avancer(TimeSpan.FromSeconds(1));
        EnveloppeSignee enveloppe = new SignataireOrdres("k1", cle).Signer(Fabrique.Ordre(horloge.GetUtcNow()));
        Assert.That(connecteur.Verifier(enveloppe).EstAccepte, Is.True);

        // Disconnection after reception, before the result; reconnection, then the same envelope comes back.
        horloge.Avancer(TimeSpan.FromSeconds(5));

        Assert.That(connecteur.Verifier(enveloppe).Refus, Is.EqualTo(CodeRefus.NumeroDejaVu));
    }
}
