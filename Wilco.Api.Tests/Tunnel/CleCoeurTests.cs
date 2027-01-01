using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Tunnel;
using Wilco.Connecteur.Coffre;
using Wilco.Connecteur.Host;
using Wilco.Contrats;

namespace Wilco.Api.Tests.Tunnel;

/// <summary>
///     Core key in the vault (the same after a restart), rotation announced through the tunnel with overlap, revocation by
///     <c>revoquer-coeur</c> on the connector VM (unknown or revoked kid refused).
/// </summary>
[TestFixture]
public sealed class CleCoeurTests
{
    private static readonly DateTimeOffset _T0 = new(2026, 11, 3, 8, 0, 0, TimeSpan.Zero);
    private string _Dossier = null!;
    private Horloge _Horloge = null!;

    private sealed class Horloge(DateTimeOffset depart) : TimeProvider
    {
        public DateTimeOffset Maintenant { get; set; } = depart;

        public override DateTimeOffset GetUtcNow() => Maintenant;
    }

    [SetUp]
    public void SetUp()
    {
        _Dossier = Path.Combine(Path.GetTempPath(), "wilco-cle-coeur-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_Dossier);
        _Horloge = new Horloge(_T0);
    }

    [TearDown]
    public void TearDown()
    {
        if (!OperatingSystem.IsWindows())
        {
            foreach (var repertoire in Directory.GetDirectories(_Dossier, "*", SearchOption.AllDirectories).Append(_Dossier))
                File.SetUnixFileMode(repertoire, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        foreach (var fichier in Directory.GetFiles(_Dossier, "*", SearchOption.AllDirectories))
            File.SetAttributes(fichier, FileAttributes.Normal);
        Directory.Delete(_Dossier, recursive: true);
    }

    private CoffreFichier Coffre() => new(Path.Combine(_Dossier, "coffre"), NullLogger.Instance);

    private string DossierVm() => Directory.CreateDirectory(Path.Combine(_Dossier, "vm")).FullName;

    /// <summary>State folder of the core keys (subfolder of the enrollment in the VM's vault), not created yet.</summary>
    private string Etat() => Path.Combine(_Dossier, "etat", TrousseauHote.SousDossier, "enrolement");

    /// <summary>/etc/wilco-connecteur of the service: read only (compose :ro, ReadOnlyPaths); test skipped if the user can write anyway
    /// (root).</summary>
    private static void LectureSeule(string dossier)
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Ignore("Droits Unix seulement");
            return;
        }

        File.SetUnixFileMode(dossier, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try
        {
            File.WriteAllText(Path.Combine(dossier, "sonde"), "");
        }
        catch (UnauthorizedAccessException)
        {
            return;
        }

        Assert.Ignore("Utilisateur qui écrit dans un dossier en lecture seule (root) : cas non reproductible ici");
    }

    private Ordre Ordre() => new(VersionsContrat.Courante, NumeroOrdre.Nouveau(), _Horloge.GetUtcNow(), _Horloge.GetUtcNow().AddSeconds(60), "cn-prod",
        "dc-prod", new Emetteur(null, null, NatureEmetteur.Systeme, null, null), null, new Lecture("/version", []));

    private CodeRefus? Refus(VerificateurOrdres verificateur, SignataireOrdres signataire) => verificateur.Verifier(signataire.Signer(Ordre())).Refus;

    private VerificateurOrdres Verificateur(TrousseauCles trousseau)
    {
        var verificateur = new VerificateurOrdres("cn-prod", trousseau, new OptionsVerification(), _Horloge);
        _Horloge.Maintenant += TimeSpan.FromSeconds(1);
        return verificateur;
    }

    [Test]
    public void ChargerOuCreer_WhenCoreRestarts_ShouldKeepTheKeyTheConnectorKnows()
    {
        string kid;
        byte[] cle;
        using (var avant = ClesCoeur.ChargerOuCreer(Coffre(), _Horloge))
            (kid, cle) = (avant.Kid, avant.ClePublique);
        using var trousseau = new TrousseauCles();
        trousseau.Ajouter(kid, cle);

        using var apres = ClesCoeur.ChargerOuCreer(Coffre(), _Horloge);

        Assert.Multiple(() =>
        {
            Assert.That(apres.Kid, Is.EqualTo(kid));
            Assert.That(Refus(Verificateur(trousseau), apres.Signataire), Is.Null);
            Assert.That(Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(_Dossier, "coffre", CoffreFichier.NomFichier))),
                Does.Not.Contain("PRIVATE KEY"));
        });
    }

    [Test]
    public void ChargerOuCreer_WhenNoVault_ShouldDrawANewKeyEachTime()
    {
        using var a = ClesCoeur.ChargerOuCreer(null, _Horloge);
        using var b = ClesCoeur.ChargerOuCreer(null, _Horloge);

        Assert.That(a.Kid, Is.Not.EqualTo(b.Kid));
    }

    [Test]
    public void Renouveler_WhenAnnounced_ShouldAcceptBothKeysDuringOverlapThenOnlyTheNewOne()
    {
        using var cles = ClesCoeur.ChargerOuCreer(Coffre(), _Horloge);
        var ancien = cles.Signataire;
        using var trousseau = new TrousseauCles();
        trousseau.Ajouter(cles.Kid, cles.ClePublique);
        var verificateur = Verificateur(trousseau);

        var annonce = cles.Renouveler(TimeSpan.FromHours(24));

        Assert.Multiple(() =>
        {
            Assert.That(trousseau.Accepter(annonce, _Horloge.GetUtcNow(), out _), Is.EqualTo(IssueAnnonce.Acceptee));
            Assert.That(cles.Kid, Is.Not.EqualTo(ancien.Kid));
            Assert.That(Refus(verificateur, cles.Signataire), Is.Null);
            Assert.That(Refus(verificateur, ancien), Is.Null);
            Assert.That(cles.FinDe(ancien.Kid), Is.EqualTo(_T0.AddHours(24).AddSeconds(1)));
        });
        _Horloge.Maintenant = _T0.AddHours(24).AddSeconds(1);
        Assert.Multiple(() =>
        {
            Assert.That(Refus(verificateur, ancien), Is.EqualTo(CodeRefus.CleRevoquee));
            Assert.That(Refus(verificateur, cles.Signataire), Is.Null);
            Assert.That(cles.Annonces, Has.Count.EqualTo(1));
        });
    }

    [Test]
    public void Annonces_WhenOverlapEnded_ShouldStillReplayToConnectorNotYetAcknowledged()
    {
        using var cles = ClesCoeur.ChargerOuCreer(Coffre(), _Horloge);
        using var eteint = new TrousseauCles();
        eteint.Ajouter(cles.Kid, cles.ClePublique);
        cles.Renouveler(TimeSpan.FromHours(24));

        _Horloge.Maintenant = _T0.AddDays(3);
        var rejouees = cles.Annonces;

        Assert.Multiple(() =>
        {
            Assert.That(rejouees, Has.Count.EqualTo(1));
            Assert.That(eteint.Accepter(rejouees[0], _Horloge.GetUtcNow(), out _), Is.EqualTo(IssueAnnonce.Acceptee));
            Assert.That(Refus(Verificateur(eteint), cles.Signataire), Is.Null);
        });
        _Horloge.Maintenant = _T0.AddDays(32);
        Assert.That(cles.Annonces, Is.Empty);
    }

    [Test]
    public void Renouveler_WhenCoreRestartsDuringOverlap_ShouldKeepNewKeyAndResendTheAnnouncement()
    {
        string nouvelle;
        using (var cles = ClesCoeur.ChargerOuCreer(Coffre(), _Horloge))
        {
            cles.Renouveler(TimeSpan.FromHours(24));
            nouvelle = cles.Kid;
        }

        using var relues = ClesCoeur.ChargerOuCreer(Coffre(), _Horloge);

        Assert.Multiple(() =>
        {
            Assert.That(relues.Kid, Is.EqualTo(nouvelle));
            Assert.That(relues.Annonces, Has.Count.EqualTo(1));
        });
    }

    [Test]
    public void Recevoir_WhenConnectorRestartsAfterRotation_ShouldStillAcceptTheNewKey()
    {
        using var cles = ClesCoeur.ChargerOuCreer(Coffre(), _Horloge);
        var dossier = DossierVm();
        var kidEnrolement = cles.Kid;
        var cleEnrolement = Convert.ToBase64String(cles.ClePublique);
        var hote = TrousseauHote.Charger(dossier, Etat(), kidEnrolement, cleEnrolement, _Horloge, NullLogger.Instance);

        hote.Recevoir(SerialisationContrat.Ecrire(cles.Renouveler(TimeSpan.FromHours(24))));
        var redemarre = TrousseauHote.Charger(dossier, Etat(), kidEnrolement, cleEnrolement, _Horloge, NullLogger.Instance);

        Assert.That(Refus(Verificateur(redemarre.Trousseau), cles.Signataire), Is.Null);
    }

    [Test]
    public void Charger_WhenTrousseauUnreadable_ShouldRefuseToStartButRevokeStillWorks()
    {
        using var cles = ClesCoeur.ChargerOuCreer(Coffre(), _Horloge);
        var dossier = DossierVm();
        var kid = cles.Kid;
        var cle = Convert.ToBase64String(cles.ClePublique);
        File.WriteAllText(Path.Combine(dossier, TrousseauHote.NomFichier), "{ abîmé");

        Assert.That(() => TrousseauHote.Charger(dossier, Etat(), kid, cle, _Horloge, NullLogger.Instance), Throws.TypeOf<InvalidDataException>());
        Assert.That(TrousseauHote.Revoquer(dossier, Etat(), kid, cle, TextWriter.Null, NullLogger.Instance), Is.EqualTo(0));
    }

    [Test]
    public void Revoquer_WhenRunOnTheVm_ShouldRefuseEveryOrderEvenAfterARestartOrANewAnnouncement()
    {
        using var cles = ClesCoeur.ChargerOuCreer(Coffre(), _Horloge);
        var dossier = DossierVm();
        var kid = cles.Kid;
        var cle = Convert.ToBase64String(cles.ClePublique);
        var enMarche = TrousseauHote.Charger(dossier, Etat(), kid, cle, _Horloge, NullLogger.Instance);
        var verificateur = Verificateur(enMarche.Trousseau);
        var ancien = cles.Signataire;

        using var sortie = new StringWriter();
        TrousseauHote.Revoquer(dossier, Etat(), kid, cle, sortie, NullLogger.Instance);
        var appliquees = enMarche.AppliquerRevocations();
        enMarche.Recevoir(SerialisationContrat.Ecrire(cles.Renouveler(TimeSpan.FromHours(24))));
        var redemarre = TrousseauHote.Charger(dossier, Etat(), kid, cle, _Horloge, NullLogger.Instance);

        Assert.Multiple(() =>
        {
            Assert.That(appliquees, Is.EqualTo(1));
            Assert.That(sortie.ToString(), Does.Contain(kid));
            Assert.That(Refus(verificateur, ancien), Is.EqualTo(CodeRefus.CleRevoquee));
            Assert.That(enMarche.Trousseau.Etat(kid), Is.EqualTo(EtatCle.Revoquee));
            Assert.That(enMarche.Trousseau.Etat(cles.Kid), Is.EqualTo(EtatCle.Inconnue));
            Assert.That(Refus(verificateur, cles.Signataire), Is.EqualTo(CodeRefus.CleInconnue));
            Assert.That(redemarre.Trousseau.Etat(kid), Is.EqualTo(EtatCle.Revoquee));
            Assert.That(redemarre.Trousseau.Actives, Is.Empty);
        });
    }

    [Test]
    public void Recevoir_WhenTheConfigurationFolderIsReadOnly_ShouldKeepTheRotationInTheStateFolderAcrossARestart()
    {
        using var cles = ClesCoeur.ChargerOuCreer(Coffre(), _Horloge);
        var dossier = DossierVm();
        var (kid, cle) = (cles.Kid, Convert.ToBase64String(cles.ClePublique));
        var hote = TrousseauHote.Charger(dossier, Etat(), kid, cle, _Horloge, NullLogger.Instance);
        LectureSeule(dossier);

        hote.Recevoir(SerialisationContrat.Ecrire(cles.Renouveler(TimeSpan.FromHours(24))));
        var redemarre = TrousseauHote.Charger(dossier, Etat(), kid, cle, _Horloge, NullLogger.Instance);

        Assert.Multiple(() =>
        {
            Assert.That(File.Exists(Path.Combine(Etat(), TrousseauHote.NomFichier)), Is.True);
            Assert.That(File.Exists(Path.Combine(dossier, TrousseauHote.NomFichier)), Is.False);
            Assert.That(Refus(Verificateur(redemarre.Trousseau), cles.Signataire), Is.Null);
        });
    }

    [Test]
    public void Recevoir_WhenNoFolderIsWritable_ShouldKeepTheNewKeyInMemoryWithoutThrowing()
    {
        using var cles = ClesCoeur.ChargerOuCreer(Coffre(), _Horloge);
        var dossier = DossierVm();
        var (kid, cle) = (cles.Kid, Convert.ToBase64String(cles.ClePublique));
        var etat = Directory.CreateDirectory(Path.Combine(_Dossier, "etat-ro")).FullName;
        var hote = TrousseauHote.Charger(dossier, Path.Combine(etat, "enrolement"), kid, cle, _Horloge, NullLogger.Instance);
        LectureSeule(dossier);
        LectureSeule(etat);

        hote.Recevoir(SerialisationContrat.Ecrire(cles.Renouveler(TimeSpan.FromHours(24))));

        Assert.That(Refus(Verificateur(hote.Trousseau), cles.Signataire), Is.Null);
    }

    [Test]
    public void Charger_WhenUpgradedWithATrousseauAndRevocationsInEtc_ShouldReadThemWithoutAnyStep()
    {
        using var cles = ClesCoeur.ChargerOuCreer(Coffre(), _Horloge);
        var dossier = DossierVm();
        var (kid, cle) = (cles.Kid, Convert.ToBase64String(cles.ClePublique));
        var avant = TrousseauHote.Charger(dossier, dossier, kid, cle, _Horloge, NullLogger.Instance);
        avant.Recevoir(SerialisationContrat.Ecrire(cles.Renouveler(TimeSpan.FromHours(24))));
        File.WriteAllText(Path.Combine(dossier, TrousseauHote.NomRevocations), "kid-revoque-avant\n");

        var apres = TrousseauHote.Charger(dossier, Etat(), kid, cle, _Horloge, NullLogger.Instance);

        Assert.Multiple(() =>
        {
            Assert.That(Refus(Verificateur(apres.Trousseau), cles.Signataire), Is.Null);
            Assert.That(apres.Trousseau.Etat("kid-revoque-avant"), Is.EqualTo(EtatCle.Revoquee));
            Assert.That(Directory.Exists(Etat()), Is.False, "rien écrit tant qu'aucune clé ne change");
        });
    }

    [Test]
    public void Charger_WhenTheStateTrousseauIsUnreadable_ShouldRefuseRatherThanFallBackToEtc()
    {
        using var cles = ClesCoeur.ChargerOuCreer(Coffre(), _Horloge);
        var dossier = DossierVm();
        var (kid, cle) = (cles.Kid, Convert.ToBase64String(cles.ClePublique));
        Directory.CreateDirectory(Etat());
        File.WriteAllText(Path.Combine(Etat(), TrousseauHote.NomFichier), "{ abîmé");

        Assert.That(() => TrousseauHote.Charger(dossier, Etat(), kid, cle, _Horloge, NullLogger.Instance), Throws.TypeOf<InvalidDataException>());
    }

    [Test]
    public void Charger_WhenTheStateTrousseauIsPartial_ShouldRefuseRatherThanTrustTheEnrolmentKeyAgain()
    {
        using var cles = ClesCoeur.ChargerOuCreer(Coffre(), _Horloge);
        var dossier = DossierVm();
        var (kid, cle) = (cles.Kid, Convert.ToBase64String(cles.ClePublique));
        Directory.CreateDirectory(Etat());
        File.WriteAllBytes(Path.Combine(Etat(), TrousseauHote.NomFichier), SerialisationContrat.Ecrire(new EtatTrousseau([], [])));

        Assert.That(() => TrousseauHote.Charger(dossier, Etat(), kid, cle, _Horloge, NullLogger.Instance), Throws.TypeOf<InvalidDataException>());
    }

    [Test]
    public void Charger_WhenTheStateTrousseauHoldsAnUnreadableEnrolmentKey_ShouldRefuseRatherThanTrustItWithoutEnd()
    {
        using var cles = ClesCoeur.ChargerOuCreer(Coffre(), _Horloge);
        var dossier = DossierVm();
        var (kid, cle) = (cles.Kid, Convert.ToBase64String(cles.ClePublique));
        Directory.CreateDirectory(Etat());
        File.WriteAllBytes(Path.Combine(Etat(), TrousseauHote.NomFichier),
            SerialisationContrat.Ecrire(new EtatTrousseau([new CleConnue(kid, "illisible!", _T0)], [])));

        Assert.That(() => TrousseauHote.Charger(dossier, Etat(), kid, cle, _Horloge, NullLogger.Instance), Throws.TypeOf<InvalidDataException>());
    }

    [Test]
    public void Charger_WhenEtcStillListsARevokedKey_ShouldKeepItRevokedBesideTheStateTrousseau()
    {
        using var cles = ClesCoeur.ChargerOuCreer(Coffre(), _Horloge);
        var dossier = DossierVm();
        var (kid, cle) = (cles.Kid, Convert.ToBase64String(cles.ClePublique));
        var hote = TrousseauHote.Charger(dossier, Etat(), kid, cle, _Horloge, NullLogger.Instance);
        hote.Sauver();
        File.WriteAllBytes(Path.Combine(dossier, TrousseauHote.NomFichier), SerialisationContrat.Ecrire(new EtatTrousseau([], ["kid-revoque-etc"])));

        var redemarre = TrousseauHote.Charger(dossier, Etat(), kid, cle, _Horloge, NullLogger.Instance);

        Assert.Multiple(() =>
        {
            Assert.That(redemarre.Trousseau.Etat("kid-revoque-etc"), Is.EqualTo(EtatCle.Revoquee));
            Assert.That(redemarre.Trousseau.Etat(kid), Is.EqualTo(EtatCle.Active));
        });
    }

    [Test]
    public void Revoquer_WhenTheConfigurationFolderIsReadOnly_ShouldWriteInTheStateFolderAndReachTheRunningService()
    {
        using var cles = ClesCoeur.ChargerOuCreer(Coffre(), _Horloge);
        var dossier = DossierVm();
        var (kid, cle) = (cles.Kid, Convert.ToBase64String(cles.ClePublique));
        var enMarche = TrousseauHote.Charger(dossier, Etat(), kid, cle, _Horloge, NullLogger.Instance);
        LectureSeule(dossier);

        var code = TrousseauHote.Revoquer(dossier, Etat(), kid, cle, TextWriter.Null, NullLogger.Instance);
        var appliquees = enMarche.AppliquerRevocations();
        var redemarre = TrousseauHote.Charger(dossier, Etat(), kid, cle, _Horloge, NullLogger.Instance);

        Assert.Multiple(() =>
        {
            Assert.That(code, Is.EqualTo(0));
            Assert.That(appliquees, Is.EqualTo(1));
            Assert.That(redemarre.Trousseau.Etat(kid), Is.EqualTo(EtatCle.Revoquee));
            Assert.That(redemarre.Trousseau.Actives, Is.Empty);
        });
    }

    [Test]
    public void AppliquerRevocations_WhenAnotherCoreKeyIsStillActive_ShouldOnlyCutOnceTheLastOneIsRevoked()
    {
        using var cles = ClesCoeur.ChargerOuCreer(Coffre(), _Horloge);
        var dossier = DossierVm();
        var (kid, cle) = (cles.Kid, Convert.ToBase64String(cles.ClePublique));
        var enMarche = TrousseauHote.Charger(dossier, Etat(), kid, cle, _Horloge, NullLogger.Instance);
        enMarche.Recevoir(SerialisationContrat.Ecrire(cles.Renouveler(TimeSpan.FromHours(24))));

        File.WriteAllText(Path.Combine(Etat(), TrousseauHote.NomRevocations), kid + "\n");
        var ancienne = (enMarche.AppliquerRevocations(), enMarche.SansCle.IsCancellationRequested);
        TrousseauHote.Revoquer(dossier, Etat(), kid, cle, TextWriter.Null, NullLogger.Instance);
        var derniere = (enMarche.AppliquerRevocations(), enMarche.SansCle.IsCancellationRequested);
        var redemarre = TrousseauHote.Charger(dossier, Etat(), kid, cle, _Horloge, NullLogger.Instance);

        Assert.Multiple(() =>
        {
            Assert.That(ancienne, Is.EqualTo((1, false)), "la clé neuve sert encore : rien ne se coupe");
            Assert.That(derniere, Is.EqualTo((1, true)));
            Assert.That(redemarre.SansCle.IsCancellationRequested, Is.True, "le tunnel ne se rouvre pas au redémarrage");
        });
    }

    // The announcement of a new key may be what applies the revocation, before the 2 s watch.
    [Test]
    public void Recevoir_WhenTheLastCoreKeyWasJustRevoked_ShouldCutToo()
    {
        using var cles = ClesCoeur.ChargerOuCreer(Coffre(), _Horloge);
        var dossier = DossierVm();
        var (kid, cle) = (cles.Kid, Convert.ToBase64String(cles.ClePublique));
        var enMarche = TrousseauHote.Charger(dossier, Etat(), kid, cle, _Horloge, NullLogger.Instance);
        var avant = enMarche.SansCle.IsCancellationRequested;

        TrousseauHote.Revoquer(dossier, Etat(), kid, cle, TextWriter.Null, NullLogger.Instance);
        enMarche.Recevoir(SerialisationContrat.Ecrire(cles.Renouveler(TimeSpan.FromHours(24))));

        Assert.That((avant, enMarche.SansCle.IsCancellationRequested), Is.EqualTo((false, true)));
    }

    [Test]
    public void Revoquer_WhenTheStateTrousseauIsUnreadable_ShouldStillRevokeAndRepairIt()
    {
        using var cles = ClesCoeur.ChargerOuCreer(Coffre(), _Horloge);
        var dossier = DossierVm();
        var (kid, cle) = (cles.Kid, Convert.ToBase64String(cles.ClePublique));
        Directory.CreateDirectory(Etat());
        File.WriteAllText(Path.Combine(Etat(), TrousseauHote.NomFichier), "{ abîmé");

        var code = TrousseauHote.Revoquer(dossier, Etat(), kid, cle, TextWriter.Null, NullLogger.Instance);
        var redemarre = TrousseauHote.Charger(dossier, Etat(), kid, cle, _Horloge, NullLogger.Instance);

        Assert.Multiple(() =>
        {
            Assert.That(code, Is.EqualTo(0));
            Assert.That(redemarre.Trousseau.Etat(kid), Is.EqualTo(EtatCle.Revoquee));
            Assert.That(redemarre.Trousseau.Actives, Is.Empty);
        });
    }

    [Test]
    public void Revoquer_WhenNothingIsWritable_ShouldFailLoudly()
    {
        using var cles = ClesCoeur.ChargerOuCreer(Coffre(), _Horloge);
        var dossier = DossierVm();
        var (kid, cle) = (cles.Kid, Convert.ToBase64String(cles.ClePublique));
        var etat = Directory.CreateDirectory(Path.Combine(_Dossier, "etat-ro")).FullName;
        LectureSeule(dossier);
        LectureSeule(etat);
        using var sortie = new StringWriter();

        var code = TrousseauHote.Revoquer(dossier, Path.Combine(etat, "enrolement"), kid, cle, sortie, NullLogger.Instance);

        Assert.Multiple(() =>
        {
            Assert.That(code, Is.EqualTo(1));
            Assert.That(sortie.ToString(), Does.Contain("NON écrite"));
        });
    }

    [Test]
    public void DossierEtat_WhenTheConnectorIsReenrolled_ShouldChangeSoTheOldRotationsAndRevocationsNoLongerApply()
    {
        var dossier = DossierVm();
        var certificat = Path.Combine(dossier, "certificat.pem");
        File.WriteAllText(certificat, "certificat-1");
        var premier = TrousseauHote.DossierEtat(Path.Combine(_Dossier, "etat"), certificat, "kid-a", "Y2xl");
        var memeEnrolement = TrousseauHote.DossierEtat(Path.Combine(_Dossier, "etat"), certificat, "kid-a", "Y2xl");
        File.WriteAllText(certificat, "certificat-2");
        var reenrole = TrousseauHote.DossierEtat(Path.Combine(_Dossier, "etat"), certificat, "kid-a", "Y2xl");
        var autreCle = TrousseauHote.DossierEtat(Path.Combine(_Dossier, "etat"), certificat, "kid-b", "Y2xl");

        Assert.Multiple(() =>
        {
            Assert.That(memeEnrolement, Is.EqualTo(premier));
            Assert.That(reenrole, Is.Not.EqualTo(premier));
            Assert.That(autreCle, Is.Not.EqualTo(reenrole));
            Assert.That(Path.GetDirectoryName(premier), Is.EqualTo(Path.Combine(_Dossier, "etat", TrousseauHote.SousDossier)));
        });
    }

    [Test]
    public void Renouveler_WhenTheVaultWriteFails_ShouldKeepTheKeyInService()
    {
        var coffre = Substitute.For<Wilco.Connecteur.Coffre.ICoffreSecrets>();
        coffre.Lire(Arg.Any<Wilco.Connecteur.Coffre.CleSecret>()).Returns((string?)null);
        using var cles = ClesCoeur.ChargerOuCreer(coffre, TimeProvider.System);
        var avant = cles.Kid;
        coffre.When(c => c.Ecrire(Arg.Any<Wilco.Connecteur.Coffre.CleSecret>(), Arg.Any<string>())).Do(_ => throw new IOException("disque plein"));

        Assert.That(() => cles.Renouveler(TimeSpan.FromHours(1)), Throws.TypeOf<IOException>());
        Assert.That(cles.Kid, Is.EqualTo(avant), "la clé annoncée aux connecteurs reste celle qui signe");
    }
}
