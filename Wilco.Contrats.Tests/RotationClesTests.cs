using System.Buffers.Text;
using System.Security.Cryptography;

namespace Wilco.Contrats.Tests;

/// <summary>Rotation of the core key (announcement signed by the old one, overlap), revocation, saved keyring.</summary>
[TestFixture]
public sealed class RotationClesTests
{
    private static readonly TimeSpan _Recouvrement = TimeSpan.FromHours(24);
    private HorlogeManuelle _Horloge = null!;
    private ECDsa _Ancienne = null!;
    private ECDsa _Nouvelle = null!;
    private TrousseauCles _Trousseau = null!;
    private VerificateurOrdres _Verificateur = null!;

    [SetUp]
    public void Preparer()
    {
        _Horloge = new HorlogeManuelle(Fabrique.T0);
        _Ancienne = Fabrique.NouvelleCle();
        _Nouvelle = Fabrique.NouvelleCle();
        _Trousseau = new TrousseauCles();
        _Trousseau.Ajouter("k1", _Ancienne.ExportSubjectPublicKeyInfo());
        _Verificateur = new VerificateurOrdres(Fabrique.Connecteur, _Trousseau, new OptionsVerification(), _Horloge);
        _Horloge.Avancer(TimeSpan.FromSeconds(1));
    }

    [TearDown]
    public void Nettoyer()
    {
        _Trousseau.Dispose();
        _Ancienne.Dispose();
        _Nouvelle.Dispose();
    }

    private AnnonceCle Annonce(string kid = "k2", string precedente = "k1", TimeSpan? recouvrement = null) =>
        new(AnnonceCle.NatureAttendue, kid, Base64Url.EncodeToString(_Nouvelle.ExportSubjectPublicKeyInfo()), precedente, _Horloge.GetUtcNow(),
            _Horloge.GetUtcNow() + (recouvrement ?? _Recouvrement));

    private CodeRefus? Refus(ECDsa cle, string kid) =>
        _Verificateur.Verifier(new SignataireOrdres(kid, cle).Signer(Fabrique.Ordre(_Horloge.GetUtcNow()))).Refus;

    [Test]
    public void Accepter_WhenSignedByTheActiveKey_ShouldAcceptNewKeyAndKeepOldOneUntilOverlapEnds()
    {
        var issue = _Trousseau.Accepter(new SignataireOrdres("k1", _Ancienne).Signer(Annonce()), _Horloge.GetUtcNow(), out var annonce);

        Assert.Multiple(() =>
        {
            Assert.That(issue, Is.EqualTo(IssueAnnonce.Acceptee));
            Assert.That(annonce!.Kid, Is.EqualTo("k2"));
            Assert.That(Refus(_Nouvelle, "k2"), Is.Null);
            Assert.That(Refus(_Ancienne, "k1"), Is.Null);
        });
        _Horloge.Avancer(_Recouvrement);
        Assert.Multiple(() =>
        {
            Assert.That(Refus(_Ancienne, "k1"), Is.EqualTo(CodeRefus.CleRevoquee));
            Assert.That(Refus(_Nouvelle, "k2"), Is.Null);
        });
    }

    [Test]
    public void Accepter_WhenSentAgainAtReconnection_ShouldChangeNothing()
    {
        var enveloppe = new SignataireOrdres("k1", _Ancienne).Signer(Annonce());
        _Trousseau.Accepter(enveloppe, _Horloge.GetUtcNow(), out _);

        Assert.That(_Trousseau.Accepter(enveloppe, _Horloge.GetUtcNow(), out _), Is.EqualTo(IssueAnnonce.DejaConnue));
    }

    [Test]
    public void Accepter_WhenAnnouncedKeyAlreadyActiveAndSignerGone_ShouldReturnDejaConnueSilently()
    {
        var enveloppe = new SignataireOrdres("k1", _Ancienne).Signer(Annonce());
        _Trousseau.Accepter(enveloppe, _Horloge.GetUtcNow(), out _);
        _Horloge.Avancer(_Recouvrement + TimeSpan.FromDays(1));

        // Replay at each reconnection after the end of the overlap: k1 is revoked, k2 active; it is not a refused announcement.
        var issue = _Trousseau.Accepter(enveloppe, _Horloge.GetUtcNow(), out var annonce);

        Assert.Multiple(() =>
        {
            Assert.That(issue, Is.EqualTo(IssueAnnonce.DejaConnue));
            Assert.That(annonce, Is.Null);
            Assert.That(_Trousseau.Etat("k2"), Is.EqualTo(EtatCle.Active));
        });
    }

    [Test]
    public void Accepter_WhenForgedAnnouncementOfAnUnknownKeyAfterSignerGone_ShouldRefuse()
    {
        _Trousseau.Accepter(new SignataireOrdres("k1", _Ancienne).Signer(Annonce()), _Horloge.GetUtcNow(), out _);
        _Horloge.Avancer(_Recouvrement + TimeSpan.FromDays(1));

        var issue = _Trousseau.Accepter(new SignataireOrdres("k1", _Ancienne).Signer(Annonce("k9")), _Horloge.GetUtcNow(), out _);

        Assert.Multiple(() =>
        {
            Assert.That(issue, Is.EqualTo(IssueAnnonce.Refusee));
            Assert.That(_Trousseau.Etat("k9"), Is.EqualTo(EtatCle.Inconnue));
        });
    }

    [Test]
    public void Accepter_WhenSignedByASupersededKey_ShouldRefuse()
    {
        var signataire = new SignataireOrdres("k1", _Ancienne);
        Assert.That(_Trousseau.Accepter(signataire.Signer(Annonce()), _Horloge.GetUtcNow(), out _), Is.EqualTo(IssueAnnonce.Acceptee));

        var issue = _Trousseau.Accepter(signataire.Signer(Annonce("k3")), _Horloge.GetUtcNow(), out _);

        Assert.Multiple(() =>
        {
            Assert.That(issue, Is.EqualTo(IssueAnnonce.Refusee));
            Assert.That(_Trousseau.Etat("k3"), Is.EqualTo(EtatCle.Inconnue));
        });
    }

    [Test]
    public void Accepter_WhenSignedByAnUnknownKey_ShouldRefuse()
    {
        using var autre = Fabrique.NouvelleCle();

        var issue = _Trousseau.Accepter(new SignataireOrdres("k1", autre).Signer(Annonce()), _Horloge.GetUtcNow(), out _);

        Assert.Multiple(() =>
        {
            Assert.That(issue, Is.EqualTo(IssueAnnonce.Refusee));
            Assert.That(_Trousseau.Etat("k2"), Is.EqualTo(EtatCle.Inconnue));
        });
    }

    [Test]
    public void Accepter_WhenSignerIsRevoked_ShouldRefuse()
    {
        _Trousseau.Revoquer("k1");

        var issue = _Trousseau.Accepter(new SignataireOrdres("k1", _Ancienne).Signer(Annonce()), _Horloge.GetUtcNow(), out _);

        Assert.Multiple(() =>
        {
            Assert.That(issue, Is.EqualTo(IssueAnnonce.Refusee));
            Assert.That(_Trousseau.Etat("k2"), Is.EqualTo(EtatCle.Inconnue));
        });
    }

    [Test]
    public void Accepter_WhenAnnouncedKeyWasRevoked_ShouldNotBringItBack()
    {
        _Trousseau.Revoquer("k2");

        var issue = _Trousseau.Accepter(new SignataireOrdres("k1", _Ancienne).Signer(Annonce()), _Horloge.GetUtcNow(), out _);

        Assert.Multiple(() =>
        {
            Assert.That(issue, Is.EqualTo(IssueAnnonce.Refusee));
            Assert.That(Refus(_Nouvelle, "k2"), Is.EqualTo(CodeRefus.CleRevoquee));
        });
    }

    [Test]
    public void Accepter_WhenOverlapIsTooLong_ShouldRefuse()
    {
        var annonce = Annonce(recouvrement: AnnonceCle.RecouvrementMax + TimeSpan.FromHours(1));

        Assert.That(_Trousseau.Accepter(new SignataireOrdres("k1", _Ancienne).Signer(annonce), _Horloge.GetUtcNow(), out _),
            Is.EqualTo(IssueAnnonce.Refusee));
    }

    [Test]
    public void Accepter_WhenGivenASignedOrder_ShouldRefuse()
    {
        var ordre = new SignataireOrdres("k1", _Ancienne).Signer(Fabrique.Ordre(_Horloge.GetUtcNow()));

        Assert.That(_Trousseau.Accepter(ordre, _Horloge.GetUtcNow(), out _), Is.EqualTo(IssueAnnonce.Refusee));
    }

    [Test]
    public void Signer_WhenAnnouncementIsForAnotherKey_ShouldThrow() =>
        Assert.Throws<ArgumentException>(() => new SignataireOrdres("k1", _Ancienne).Signer(Annonce(precedente: "k0")));

    [Test]
    public void Charger_WhenStateWasExported_ShouldKeepKeysEndsAndRevocations()
    {
        _Trousseau.Accepter(new SignataireOrdres("k1", _Ancienne).Signer(Annonce()), _Horloge.GetUtcNow(), out _);
        _Trousseau.Revoquer("k0");

        var etat = SerialisationContrat.LireEtatTrousseau(SerialisationContrat.Ecrire(_Trousseau.Exporter()));
        using var relu = TrousseauCles.Charger(etat!);

        Assert.Multiple(() =>
        {
            Assert.That(relu.Etat("k1", _Horloge.GetUtcNow()), Is.EqualTo(EtatCle.Active));
            Assert.That(relu.Etat("k2", _Horloge.GetUtcNow()), Is.EqualTo(EtatCle.Active));
            Assert.That(relu.Etat("k0"), Is.EqualTo(EtatCle.Revoquee));
            Assert.That(relu.Etat("k1", _Horloge.GetUtcNow() + _Recouvrement), Is.EqualTo(EtatCle.Revoquee));
        });
    }
}
