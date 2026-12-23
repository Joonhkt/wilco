using System.Buffers.Text;
using System.Security.Cryptography;

namespace Wilco.Contrats.Tests;

/// <summary>Invariant 3: refused if bad signature, unknown or revoked kid, other recipient, expired, issued before startup, number already seen, version outside N/N-1.</summary>
[TestFixture]
public sealed class VerificateurOrdresTests
{
    private HorlogeManuelle _Horloge = null!;
    private ECDsa _Cle = null!;
    private TrousseauCles _Trousseau = null!;
    private SignataireOrdres _Signataire = null!;
    private VerificateurOrdres _Verificateur = null!;

    [SetUp]
    public void Preparer()
    {
        _Horloge = new HorlogeManuelle(Fabrique.T0);
        _Cle = Fabrique.NouvelleCle();
        _Trousseau = new TrousseauCles();
        _Trousseau.Ajouter("k1", _Cle.ExportSubjectPublicKeyInfo());
        _Signataire = new SignataireOrdres("k1", _Cle);
        _Verificateur = new VerificateurOrdres(Fabrique.Connecteur, _Trousseau, new OptionsVerification(), _Horloge);
        _Horloge.Avancer(TimeSpan.FromSeconds(1));
    }

    [TearDown]
    public void Nettoyer()
    {
        _Trousseau.Dispose();
        _Cle.Dispose();
    }

    private EnveloppeSignee Signer(Ordre ordre) => _Signataire.Signer(ordre);

    private CodeRefus? Refus(EnveloppeSignee enveloppe) => _Verificateur.Verifier(enveloppe).Refus;

    [Test]
    public void Verifier_WhenOrderIsValid_ShouldReturnTheSignedOrder()
    {
        Ordre ordre = Fabrique.Ordre(_Horloge.GetUtcNow());

        VerificationOrdre verification = _Verificateur.Verifier(Signer(ordre));

        Assert.Multiple(() =>
        {
            Assert.That(verification.EstAccepte, Is.True);
            Assert.That(verification.Refus, Is.Null);
            Assert.That(verification.Ordre!.Id, Is.EqualTo(ordre.Id));
            Assert.That(verification.Ordre.Corps, Is.TypeOf<Ecriture>());
            Assert.That(((Ecriture)verification.Ordre.Corps).Formulaire, Is.EqualTo(((Ecriture)ordre.Corps).Formulaire));
        });
    }

    [Test]
    public void Verifier_WhenChargeIsTampered_ShouldRefuseBadSignature()
    {
        EnveloppeSignee enveloppe = Signer(Fabrique.Ordre(_Horloge.GetUtcNow()));
        string json = System.Text.Encoding.UTF8.GetString(Base64Url.DecodeFromChars(enveloppe.Charge));
        string falsifie = json.Replace("/status/start", "/status/stop", StringComparison.Ordinal);
        Assert.That(falsifie, Is.Not.EqualTo(json));

        CodeRefus? refus = Refus(enveloppe with { Charge = Base64Url.EncodeToString(System.Text.Encoding.UTF8.GetBytes(falsifie)) });

        Assert.That(refus, Is.EqualTo(CodeRefus.SignatureFausse));
    }

    [Test]
    public void Verifier_WhenSignatureIsAltered_ShouldRefuseBadSignature()
    {
        EnveloppeSignee enveloppe = Signer(Fabrique.Ordre(_Horloge.GetUtcNow()));
        byte[] sig = Base64Url.DecodeFromChars(enveloppe.Sig);
        sig[10] ^= 0x01;

        Assert.That(Refus(enveloppe with { Sig = Base64Url.EncodeToString(sig) }), Is.EqualTo(CodeRefus.SignatureFausse));
    }

    [Test]
    public void Verifier_WhenSignedByAnotherKeyUnderAKnownKid_ShouldRefuseBadSignature()
    {
        using ECDsa autre = Fabrique.NouvelleCle();
        EnveloppeSignee enveloppe = new SignataireOrdres("k1", autre).Signer(Fabrique.Ordre(_Horloge.GetUtcNow()));

        Assert.That(Refus(enveloppe), Is.EqualTo(CodeRefus.SignatureFausse));
    }

    [Test]
    public void Verifier_WhenSignatureHasWrongLength_ShouldRefuseBadSignature()
    {
        EnveloppeSignee enveloppe = Signer(Fabrique.Ordre(_Horloge.GetUtcNow()));

        Assert.That(Refus(enveloppe with { Sig = Base64Url.EncodeToString(new byte[10]) }), Is.EqualTo(CodeRefus.SignatureFausse));
    }

    [Test]
    public void Verifier_WhenKidIsUnknown_ShouldRefuse()
    {
        using ECDsa autre = Fabrique.NouvelleCle();
        EnveloppeSignee enveloppe = new SignataireOrdres("k-inconnu", autre).Signer(Fabrique.Ordre(_Horloge.GetUtcNow()));

        Assert.That(Refus(enveloppe), Is.EqualTo(CodeRefus.CleInconnue));
    }

    [Test]
    public void Verifier_WhenKidIsRevoked_ShouldRefuseEvenAValidSignature()
    {
        EnveloppeSignee enveloppe = Signer(Fabrique.Ordre(_Horloge.GetUtcNow()));
        _Trousseau.Revoquer("k1");

        Assert.That(Refus(enveloppe), Is.EqualTo(CodeRefus.CleRevoquee));
    }

    [Test]
    public void Ajouter_WhenKidWasRevoked_ShouldThrow()
    {
        _Trousseau.Revoquer("k1");

        Assert.Throws<ArgumentException>(() => _Trousseau.Ajouter("k1", _Cle.ExportSubjectPublicKeyInfo()));
        Assert.That(_Trousseau.Etat("k1"), Is.EqualTo(EtatCle.Revoquee));
    }

    [Test]
    public void Ajouter_WhenKeyIsNotP256_ShouldThrow()
    {
        using ECDsa p384 = ECDsa.Create(ECCurve.NamedCurves.nistP384);

        Assert.Throws<ArgumentException>(() => _Trousseau.Ajouter("k384", p384.ExportSubjectPublicKeyInfo()));
        Assert.Throws<ArgumentException>(() => _ = new SignataireOrdres("k384", p384));
    }

    [Test]
    public void Verifier_WhenOrderIsForAnotherConnector_ShouldRefuse()
    {
        EnveloppeSignee enveloppe = Signer(Fabrique.Ordre(_Horloge.GetUtcNow(), connecteur: "cn-autre"));

        Assert.That(Refus(enveloppe), Is.EqualTo(CodeRefus.AutreDestinataire));
    }

    [Test]
    public void Verifier_WhenOrderIsExpired_ShouldRefuse()
    {
        EnveloppeSignee enveloppe = Signer(Fabrique.Ordre(_Horloge.GetUtcNow(), TimeSpan.FromSeconds(30)));
        _Horloge.Avancer(TimeSpan.FromSeconds(31));

        Assert.That(Refus(enveloppe), Is.EqualTo(CodeRefus.Expire));
    }

    [Test]
    public void Verifier_WhenNowEqualsExpiry_ShouldAccept()
    {
        EnveloppeSignee enveloppe = Signer(Fabrique.Ordre(_Horloge.GetUtcNow(), TimeSpan.FromSeconds(30)));
        _Horloge.Avancer(TimeSpan.FromSeconds(30));

        Assert.That(_Verificateur.Verifier(enveloppe).EstAccepte, Is.True);
    }

    [Test]
    public void Verifier_WhenLifetimeExceedsMaximum_ShouldRefuse()
    {
        EnveloppeSignee enveloppe = Signer(Fabrique.Ordre(_Horloge.GetUtcNow(), TimeSpan.FromSeconds(121)));

        Assert.That(Refus(enveloppe), Is.EqualTo(CodeRefus.DureeTropLongue));
    }

    [Test]
    public void Verifier_WhenExpiryIsNotAfterEmission_ShouldRefuseMalformed()
    {
        Ordre ordre = Fabrique.Ordre(_Horloge.GetUtcNow());

        Assert.That(Refus(Signer(ordre with { Expire = ordre.Emis })), Is.EqualTo(CodeRefus.Malforme));
    }

    [Test]
    public void Verifier_WhenEmittedInTheFutureBeyondSkew_ShouldRefuse()
    {
        EnveloppeSignee enveloppe = Signer(Fabrique.Ordre(_Horloge.GetUtcNow() + TimeSpan.FromSeconds(6)));

        Assert.That(Refus(enveloppe), Is.EqualTo(CodeRefus.EmisDansLeFutur));
    }

    [Test]
    public void Verifier_WhenEmittedBeforeConnectorStart_ShouldRefuse()
    {
        EnveloppeSignee enveloppe = Signer(Fabrique.Ordre(Fabrique.T0 - TimeSpan.FromSeconds(1)));

        Assert.That(Refus(enveloppe), Is.EqualTo(CodeRefus.EmisAvantDemarrage));
    }

    [Test]
    public void Verifier_WhenConnectorRestartsAndOldOrderIsReplayed_ShouldRefuse()
    {
        EnveloppeSignee enveloppe = Signer(Fabrique.Ordre(_Horloge.GetUtcNow()));
        Assert.That(_Verificateur.Verifier(enveloppe).EstAccepte, Is.True);
        _Horloge.Avancer(TimeSpan.FromSeconds(2));
        VerificateurOrdres redemarre = new(Fabrique.Connecteur, _Trousseau, new OptionsVerification(), _Horloge);

        Assert.That(redemarre.Verifier(enveloppe).Refus, Is.EqualTo(CodeRefus.EmisAvantDemarrage));
    }

    [Test]
    public void Verifier_WhenRemoteConnectorRestartsAndOrderFromAheadCoreIsReplayed_ShouldRefuse()
    {
        // Core 4 s ahead: the order executed just before the restart carries an issue time later than the new startup.
        EnveloppeSignee enveloppe = Signer(Fabrique.Ordre(_Horloge.GetUtcNow() + TimeSpan.FromSeconds(4)));
        Assert.That(_Verificateur.Verifier(enveloppe).EstAccepte, Is.True);
        _Horloge.Avancer(TimeSpan.FromSeconds(2));
        VerificateurOrdres redemarre = new(Fabrique.Connecteur, _Trousseau, new OptionsVerification { GardeDemarrageAvecDecalage = true }, _Horloge);

        Assert.That(redemarre.Verifier(enveloppe).Refus, Is.EqualTo(CodeRefus.EmisAvantDemarrage));
    }

    [Test]
    public void Verifier_WhenInAppConnectorRestarts_ShouldKeepSimpleStartupGuard()
    {
        _Horloge.Avancer(TimeSpan.FromSeconds(2));
        VerificateurOrdres redemarre = new(Fabrique.Connecteur, _Trousseau, new OptionsVerification(), _Horloge);
        EnveloppeSignee enveloppe = Signer(Fabrique.Ordre(_Horloge.GetUtcNow() + TimeSpan.FromSeconds(1)));

        Assert.That(redemarre.Verifier(enveloppe).EstAccepte, Is.True);
    }

    [Test]
    public void Verifier_WhenRemoteConnectorReceivesOrderAfterSkewWindow_ShouldAccept()
    {
        VerificateurOrdres distant = new(Fabrique.Connecteur, _Trousseau, new OptionsVerification { GardeDemarrageAvecDecalage = true }, _Horloge);
        _Horloge.Avancer(TimeSpan.FromSeconds(6));
        EnveloppeSignee enveloppe = Signer(Fabrique.Ordre(_Horloge.GetUtcNow()));

        Assert.That(distant.Verifier(enveloppe).EstAccepte, Is.True);
    }

    [Test]
    public void Verifier_WhenSameEnvelopeComesTwice_ShouldRefuseTheReplay()
    {
        EnveloppeSignee enveloppe = Signer(Fabrique.Ordre(_Horloge.GetUtcNow()));

        Assert.Multiple(() =>
        {
            Assert.That(_Verificateur.Verifier(enveloppe).EstAccepte, Is.True);
            Assert.That(Refus(enveloppe), Is.EqualTo(CodeRefus.NumeroDejaVu));
        });
    }

    [Test]
    public void Verifier_WhenNumberIsReusedInANewlySignedOrder_ShouldRefuse()
    {
        Ordre ordre = Fabrique.Ordre(_Horloge.GetUtcNow());
        Assert.That(_Verificateur.Verifier(Signer(ordre)).EstAccepte, Is.True);

        Ordre autre = Fabrique.Ordre(_Horloge.GetUtcNow()) with { Id = ordre.Id };

        Assert.That(Refus(Signer(autre)), Is.EqualTo(CodeRefus.NumeroDejaVu));
    }

    [Test]
    public void Verifier_WhenOrderIsRefused_ShouldNotConsumeItsNumber()
    {
        Ordre ordre = Fabrique.Ordre(_Horloge.GetUtcNow(), connecteur: "cn-autre");
        Assert.That(Refus(Signer(ordre)), Is.EqualTo(CodeRefus.AutreDestinataire));

        Assert.That(_Verificateur.Verifier(Signer(ordre with { Connecteur = Fabrique.Connecteur })).EstAccepte, Is.True);
    }

    [Test]
    public void Verifier_WhenRegistryIsFull_ShouldRefuseRatherThanForget()
    {
        VerificateurOrdres petit = new(Fabrique.Connecteur, _Trousseau, new OptionsVerification { CapaciteNumeros = 2 }, _Horloge);
        Assert.That(petit.Verifier(Signer(Fabrique.Ordre(_Horloge.GetUtcNow()))).EstAccepte, Is.True);
        Assert.That(petit.Verifier(Signer(Fabrique.Ordre(_Horloge.GetUtcNow()))).EstAccepte, Is.True);

        Assert.That(petit.Verifier(Signer(Fabrique.Ordre(_Horloge.GetUtcNow()))).Refus, Is.EqualTo(CodeRefus.RegistreSature));
    }

    [Test]
    public void Verifier_WhenSeenNumbersHaveExpired_ShouldFreeRoom()
    {
        VerificateurOrdres petit = new(Fabrique.Connecteur, _Trousseau, new OptionsVerification { CapaciteNumeros = 1 }, _Horloge);
        EnveloppeSignee premier = Signer(Fabrique.Ordre(_Horloge.GetUtcNow(), TimeSpan.FromSeconds(10)));
        Assert.That(petit.Verifier(premier).EstAccepte, Is.True);
        _Horloge.Avancer(TimeSpan.FromSeconds(11));

        Assert.Multiple(() =>
        {
            Assert.That(petit.Verifier(Signer(Fabrique.Ordre(_Horloge.GetUtcNow()))).EstAccepte, Is.True);
            Assert.That(petit.Verifier(premier).Refus, Is.EqualTo(CodeRefus.Expire));
        });
    }

    [TestCase(3, 3, true)]
    [TestCase(2, 3, true)]
    [TestCase(1, 3, false)]
    [TestCase(4, 3, false)]
    [TestCase(0, 1, false)]
    public void Verifier_WhenVersionIsCurrentOrPrevious_ShouldAcceptOnlyNAndNMinusOne(int version, int courante, bool acceptee)
    {
        VerificateurOrdres verificateur =
            new(Fabrique.Connecteur, _Trousseau, new OptionsVerification { VersionCourante = courante }, _Horloge);

        VerificationOrdre verification = verificateur.Verifier(Signer(Fabrique.Ordre(_Horloge.GetUtcNow(), v: version)));

        Assert.That(verification.Refus, Is.EqualTo(acceptee ? null : CodeRefus.VersionRefusee));
    }

    [Test]
    public void Verifier_WhenEnvelopeVersionDiffersFromCharge_ShouldRefuse()
    {
        VerificateurOrdres verificateur = new(Fabrique.Connecteur, _Trousseau, new OptionsVerification { VersionCourante = 2 }, _Horloge);
        EnveloppeSignee enveloppe = Signer(Fabrique.Ordre(_Horloge.GetUtcNow(), v: 1));

        Assert.That(verificateur.Verifier(enveloppe with { V = 2 }).Refus, Is.EqualTo(CodeRefus.VersionRefusee));
    }

    [TestCase("pas*du*base64url")]
    [TestCase("")]
    public void Verifier_WhenChargeIsNotBase64Url_ShouldRefuseMalformed(string charge)
    {
        EnveloppeSignee enveloppe = Signer(Fabrique.Ordre(_Horloge.GetUtcNow()));

        Assert.That(Refus(enveloppe with { Charge = charge }), Is.EqualTo(charge.Length == 0 ? CodeRefus.SignatureFausse : CodeRefus.Malforme));
    }

    [Test]
    public void Verifier_WhenChargeExceedsMaximumSize_ShouldRefuseBeforeVerifying()
    {
        VerificateurOrdres verificateur = new(Fabrique.Connecteur, _Trousseau, new OptionsVerification { TailleMaxCharge = 64 }, _Horloge);

        Assert.That(verificateur.Verifier(Signer(Fabrique.Ordre(_Horloge.GetUtcNow()))).Refus, Is.EqualTo(CodeRefus.Malforme));
    }

    [Test]
    public void Verifier_WhenSignedChargeIsNotAnOrder_ShouldRefuseMalformed()
    {
        byte[] charge = """{"v":1,"inattendu":true}"""u8.ToArray();
        byte[] sig = _Cle.SignData(charge, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        EnveloppeSignee enveloppe = new(1, "k1", Base64Url.EncodeToString(charge), Base64Url.EncodeToString(sig));

        Assert.That(Refus(enveloppe), Is.EqualTo(CodeRefus.Malforme));
    }

    [Test]
    public void Verifier_WhenOrderNumberIsNot128BitHex_ShouldRefuseMalformed()
    {
        Ordre ordre = Fabrique.Ordre(_Horloge.GetUtcNow()) with { Id = "1234" };

        Assert.That(Refus(Signer(ordre)), Is.EqualTo(CodeRefus.Malforme));
    }

    [Test]
    public void Verifier_WhenEnvelopeIsNull_ShouldRefuseMalformed()
    {
        Assert.That(_Verificateur.Verifier(null).Refus, Is.EqualTo(CodeRefus.Malforme));
    }

    [Test]
    public void Replay_WhenNumberPurgedBetweenChecks_ShouldRefuse()
    {
        HorlogeManuelle horloge = new(Fabrique.T0);
        RegistreNumeros registre = new(100, horloge);
        DateTimeOffset expire = Fabrique.T0.AddSeconds(30);
        Assert.That(registre.Consommer("n1", expire), Is.EqualTo(ConsommationNumero.Neuf));

        // The replay of n1 passed the expiry check just before the deadline; another order purges n1 in the meantime.
        horloge.Avancer(TimeSpan.FromSeconds(31));
        Assert.That(registre.Consommer("n2", Fabrique.T0.AddMinutes(5)), Is.EqualTo(ConsommationNumero.Neuf));

        Assert.That(registre.Consommer("n1", expire), Is.Not.EqualTo(ConsommationNumero.Neuf), "un numéro purgé n'est jamais neuf");
    }
}
