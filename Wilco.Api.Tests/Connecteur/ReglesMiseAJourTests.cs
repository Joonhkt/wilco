using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Wilco.Connecteur.Host;
using Wilco.Connecteur.MiseAJour;

namespace Wilco.Api.Tests.Connecteur;

/// <summary>Update of a connector through signed images: pinned signature, version, signed rollback, window, health.</summary>
[TestFixture]
public sealed class ReglesMiseAJourTests
{
    private static readonly DateTimeOffset _Dimanche3h = new(2026, 11, 8, 3, 0, 0, TimeSpan.FromHours(1));

    private static byte[] Manifeste(string version, string? retourDepuis = null, string produit = ReglesMiseAJour.Produit) =>
        Encoding.UTF8.GetBytes($$"""
            {"produit":"{{produit}}","version":"{{version}}","image":"registre.labo:5000/wilco-connecteur","empreinte":"sha256:{{new string('a', 64)}}","mode":"registre","emis":"2026-11-04T10:00:00Z"{{(retourDepuis is null ? "" : $",\"retourDepuis\":\"{retourDepuis}\"")}}}
            """);

    private static string Signer(ECDsa cle, byte[] donnees) =>
        Convert.ToBase64String(cle.SignData(donnees, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence));

    [Test]
    public void Decider_WhenSignatureVersionOrWindowVary_ShouldApplyOnlyASignedNewerImageInsideTheWindow()
    {
        using var cle = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var autre = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var pem = cle.ExportSubjectPublicKeyInfoPem();
        var fenetre = FenetreMaintenance.Lire("dim 02:00-04:00");
        var demande = new DemandeMiseAJour("1.0.1", _Dimanche3h, "jules", null);
        DecisionMiseAJour Decider(byte[] m, string sig, string courante = "1.0.0.0", DemandeMiseAJour? d = null, DateTimeOffset? quand = null,
            string? cleEpinglee = null) => ReglesMiseAJour.Decider(d ?? demande, m, sig, cleEpinglee ?? pem, courante, fenetre, quand ?? _Dimanche3h);
        var bon = Manifeste("1.0.1");

        Scenarios.Run(
            ("signée, plus récente, dans la fenêtre : appliquée par l'empreinte", () =>
            {
                var d = Decider(bon, Signer(cle, bon));
                Assert.That(d.Issue, Is.EqualTo(IssueDecision.Appliquer));
                Assert.That(d.Reference, Is.EqualTo("registre.labo:5000/wilco-connecteur@sha256:" + new string('a', 64)));
            }),
            ("archive : SHA-256 de l'archive exigé, rendu signé ; interdit en mode registre", () =>
            {
                byte[] Archive(string champ) => Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(bon).Trim()
                    .Replace("\"mode\":\"registre\"", "\"mode\":\"archive\"" + champ, StringComparison.Ordinal));
                var sans = Archive("");
                Assert.That(Decider(sans, Signer(cle, sans)).Code, Is.EqualTo(CodesMiseAJour.ManifesteInvalide));
                var avec = Archive($",\"archive\":\"sha256:{new string('c', 64)}\"");
                var d = Decider(avec, Signer(cle, avec));
                Assert.That((d.Issue, d.Archive), Is.EqualTo((IssueDecision.Appliquer, "sha256:" + new string('c', 64))));
                var registre = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(bon).Trim().TrimEnd('}') + $",\"archive\":\"sha256:{new string('c', 64)}\"}}");
                Assert.That(Decider(registre, Signer(cle, registre)).Code, Is.EqualTo(CodesMiseAJour.ManifesteInvalide));
            }),
            ("sans demande : rien", () => Assert.That(ReglesMiseAJour.Decider(null, bon, Signer(cle, bon), pem, "1.0.0", fenetre, _Dimanche3h).Issue,
                Is.EqualTo(IssueDecision.Rien))),
            ("signée par une autre clé : refusée", () => Assert.That(Decider(bon, Signer(autre, bon)).Code, Is.EqualTo(CodesMiseAJour.SignatureInvalide))),
            ("manifeste changé après signature : refusé", () =>
            {
                var sig = Signer(cle, bon);
                var change = Manifeste("1.0.2");
                Assert.That(Decider(change, sig, d: demande with { Version = "1.0.2" }).Code, Is.EqualTo(CodesMiseAJour.SignatureInvalide));
            }),
            ("sans clé épinglée : refusée", () => Assert.That(Decider(bon, Signer(cle, bon), cleEpinglee: " ").Code, Is.EqualTo(CodesMiseAJour.CleAbsente))),
            ("signature illisible : refusée", () => Assert.That(Decider(bon, "pas-du-base64!").Code, Is.EqualTo(CodesMiseAJour.SignatureInvalide))),
            ("autre produit, même signé : refusé", () =>
            {
                var m = Manifeste("1.0.1", produit: "autre");
                Assert.That(Decider(m, Signer(cle, m)).Code, Is.EqualTo(CodesMiseAJour.ManifesteInvalide));
            }),
            ("version signée différente de la demande : refusée", () =>
                Assert.That(Decider(bon, Signer(cle, bon), d: demande with { Version = "1.0.2" }).Code, Is.EqualTo(CodesMiseAJour.VersionDifferente))),
            ("même version (1.0.1 = 1.0.1.0) : déjà à jour", () =>
                Assert.That(Decider(bon, Signer(cle, bon), courante: "1.0.1.0").Code, Is.EqualTo(CodesMiseAJour.DejaAJour))),
            ("plus ancienne sans retour signé : refusée", () =>
            {
                var vieux = Manifeste("1.0.0");
                Assert.That(Decider(vieux, Signer(cle, vieux), courante: "1.0.1", d: demande with { Version = "1.0.0" }).Code,
                    Is.EqualTo(CodesMiseAJour.RetourInterdit));
            }),
            ("retour signé depuis une autre version : refusé", () =>
            {
                var retour = Manifeste("1.0.0", retourDepuis: "1.0.2");
                Assert.That(Decider(retour, Signer(cle, retour), courante: "1.0.1", d: demande with { Version = "1.0.0" }).Code,
                    Is.EqualTo(CodesMiseAJour.RetourInterdit));
            }),
            ("retour signé depuis la version en marche : appliqué", () =>
            {
                var retour = Manifeste("1.0.0", retourDepuis: "1.0.1");
                Assert.That(Decider(retour, Signer(cle, retour), courante: "1.0.1.0", d: demande with { Version = "1.0.0" }).Issue,
                    Is.EqualTo(IssueDecision.Appliquer));
            }),
            ("hors fenêtre : attend, la demande reste", () =>
            {
                var d = Decider(bon, Signer(cle, bon), quand: _Dimanche3h.AddHours(2));
                Assert.That((d.Issue, d.Code), Is.EqualTo((IssueDecision.Attendre, CodesMiseAJour.HorsFenetre)));
            }),
            ("sans fenêtre réglée : attend", () =>
                Assert.That(ReglesMiseAJour.Decider(demande, bon, Signer(cle, bon), pem, "1.0.0", null, _Dimanche3h).Code,
                    Is.EqualTo(CodesMiseAJour.FenetreAbsente))),
            ("manifeste et signature de sign.sh (openssl) : appliqués", SignerShAccepte),
            ("clé RSA épinglée : refusée", () =>
            {
                using var rsa = RSA.Create(2048);
                Assert.That(Decider(bon, Signer(cle, bon), cleEpinglee: rsa.ExportSubjectPublicKeyInfoPem()).Code, Is.EqualTo(CodesMiseAJour.SignatureInvalide));
            }));
    }

    /// <summary>The publication script and the connector speak the same format (manifest bytes, DER signature in base64).</summary>
    private static void SignerShAccepte()
    {
        var racine = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
        while (racine is not null && !File.Exists(Path.Combine(racine.FullName, "Wilco.slnx")))
            racine = racine.Parent;
        var script = racine is null ? null : Path.Combine(racine.FullName, "deploy", "connecteur", "maj", "sign.sh");
        if (script is null || !File.Exists(script) || OperatingSystem.IsWindows() || !File.Exists("/usr/bin/openssl"))
            Assert.Ignore("bash ou openssl absent");
        var dossier = Directory.CreateTempSubdirectory("wilco-maj-");
        try
        {
            using var cle = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var privee = Path.Combine(dossier.FullName, "cle.key");
            File.WriteAllText(privee, cle.ExportECPrivateKeyPem());
            var empreinte = "sha256:" + new string('b', 64);
            var info = new System.Diagnostics.ProcessStartInfo("bash", [script!, "1.0.1", "localhost:5000/wilco-connecteur", empreinte, "registre", dossier.FullName])
            {
                RedirectStandardOutput = true, RedirectStandardError = true, Environment = { ["WILCO_CLE_IMAGES"] = privee }
            };
            using var processus = System.Diagnostics.Process.Start(info)!;
            processus.WaitForExit(30_000);
            Assert.That(processus.ExitCode, Is.Zero, processus.StandardError.ReadToEnd());
            var manifeste = File.ReadAllBytes(Path.Combine(dossier.FullName, "wilco-connecteur-1.0.1.json"));
            var signature = ReadSource(Path.Combine(dossier.FullName, "wilco-connecteur-1.0.1.json.sig"));
            var d = ReglesMiseAJour.Decider(new DemandeMiseAJour("1.0.1", _Dimanche3h, null, null), manifeste, signature, cle.ExportSubjectPublicKeyInfoPem(),
                "1.0.0", FenetreMaintenance.Lire("* 00:00-23:59"), _Dimanche3h);
            Assert.That(d.Reference, Is.EqualTo("localhost:5000/wilco-connecteur@" + empreinte));
        }
        finally
        {
            dossier.Delete(recursive: true);
        }
    }

    [Test]
    public void Fenetre_WhenRangesAndDaysVary_ShouldOpenOnlyInsideARange()
    {
        DateTimeOffset Le(int jour, int heure, int minute = 0) => new(2026, 11, jour, heure, minute, 0, TimeSpan.FromHours(1));
        Scenarios.Run(
            ("dimanche 02:00-04:00 : début compris, fin exclue", () =>
            {
                var f = FenetreMaintenance.Lire("dim 02:00-04:00")!;
                Assert.That((f.EstOuverte(Le(8, 2)), f.EstOuverte(Le(8, 3, 59)), f.EstOuverte(Le(8, 4)), f.EstOuverte(Le(7, 3))),
                    Is.EqualTo((true, true, false, false)));
            }),
            ("samedi 23:00-02:00 : soir du samedi et nuit du dimanche", () =>
            {
                var f = FenetreMaintenance.Lire("sam 23:00-02:00")!;
                Assert.That((f.EstOuverte(Le(7, 23, 30)), f.EstOuverte(Le(8, 1)), f.EstOuverte(Le(8, 23, 30)), f.EstOuverte(Le(9, 1))),
                    Is.EqualTo((true, true, false, false)));
            }),
            ("tous les jours et plusieurs plages", () =>
            {
                var f = FenetreMaintenance.Lire("* 01:00-02:00 ; mer 12:00-13:00")!;
                Assert.That((f.EstOuverte(Le(10, 1, 30)), f.EstOuverte(Le(11, 12, 30)), f.EstOuverte(Le(10, 12, 30))), Is.EqualTo((true, true, false)));
            }),
            ("mal formée ou vide : aucune fenêtre", () =>
            {
                foreach (var texte in new[] { "", "dim", "dim 25:00-02:00", "xyz 01:00-02:00", "dim 02:00-02:00", "dim 2:00-3:00" })
                    Assert.That(FenetreMaintenance.Lire(texte), Is.Null, texte);
            }));
    }

    [Test]
    public void Sante_WhenNewImageReportsOrNot_ShouldRollBackOnlyAfterTheDelay()
    {
        var bascule = _Dimanche3h;
        var delai = ReglesMiseAJour.DelaiSante(10);
        Scenarios.Run(
            ("nouvelle version signalée après la bascule : saine", () =>
                Assert.That(ReglesMiseAJour.Sante(new SigneVivant("1.0.1.0", bascule.AddMinutes(1)), "1.0.1", bascule, bascule.AddMinutes(2), delai),
                    Is.EqualTo(IssueSante.Ok))),
            ("signe de l'ancienne version : attend puis retour arrière", () =>
            {
                var ancien = new SigneVivant("1.0.0", bascule.AddMinutes(1));
                Assert.That(ReglesMiseAJour.Sante(ancien, "1.0.1", bascule, bascule.AddMinutes(5), delai), Is.EqualTo(IssueSante.Attendre));
                Assert.That(ReglesMiseAJour.Sante(ancien, "1.0.1", bascule, bascule.AddMinutes(10), delai), Is.EqualTo(IssueSante.RetourArriere));
            }),
            ("signe d'avant la bascule : pas sain", () =>
                Assert.That(ReglesMiseAJour.Sante(new SigneVivant("1.0.1", bascule.AddMinutes(-1)), "1.0.1", bascule, bascule.AddMinutes(11), delai),
                    Is.EqualTo(IssueSante.RetourArriere))),
            ("délai borné de 2 à 60 min, 10 par défaut", () =>
                Assert.That((ReglesMiseAJour.DelaiSante(null).TotalMinutes, ReglesMiseAJour.DelaiSante(1).TotalMinutes, ReglesMiseAJour.DelaiSante(30).TotalMinutes),
                    Is.EqualTo((10d, 10d, 30d)))));
    }

    [Test]
    public void Regler_WhenInstallValuesVary_ShouldWriteOnlyValidSettingsAndPinOnlyAPublicP256Key()
    {
        var racine = JsonNode.Parse("""{"Connecteur":{"Id":"prod-1","Datacenters":[]}}""")!.AsObject();
        Scenarios.Run(
            ("fenêtre, délai et source : section écrite, le reste gardé", () =>
            {
                var (r, erreur) = MiseAJourHote.Regler(racine, "dim 02:00-04:00", "15", "file:///srv/wilco-maj");
                Assert.That(erreur, Is.Null);
                Assert.That(r!["Connecteur"]!["Id"]!.GetValue<string>(), Is.EqualTo("prod-1"));
                Assert.That(r["Connecteur"]!["MiseAJour"]!["Fenetre"]!.GetValue<string>(), Is.EqualTo("dim 02:00-04:00"));
                Assert.That(r["Connecteur"]!["MiseAJour"]!["DelaiSanteMinutes"]!.GetValue<int>(), Is.EqualTo(15));
            }),
            ("source avec {version} acceptée", () =>
                Assert.That(MiseAJourHote.Regler(racine, null, null, "https://github.com/o/r/releases/download/v{version}").Erreur, Is.Null)),
            ("valeurs hors forme : rien d'écrit", () =>
            {
                Assert.That(MiseAJourHote.Regler(racine, "dimanche nuit", null, null).Racine, Is.Null);
                Assert.That(MiseAJourHote.Regler(racine, null, "90", null).Racine, Is.Null);
                Assert.That(MiseAJourHote.Regler(racine, null, null, "http://registre/").Racine, Is.Null);
                Assert.That(MiseAJourHote.Regler(racine, null, null, null).Racine, Is.Null);
            }),
            ("clé publique P-256 épinglée ; clé privée ou RSA refusée", () =>
            {
                using var cle = ECDsa.Create(ECCurve.NamedCurves.nistP256);
                using var rsa = RSA.Create(2048);
                Assert.That(MiseAJourHote.EmpreinteCle(cle.ExportSubjectPublicKeyInfoPem()), Has.Length.EqualTo(64));
                Assert.That(MiseAJourHote.EmpreinteCle(cle.ExportPkcs8PrivateKeyPem()), Is.Null);
                Assert.That(MiseAJourHote.EmpreinteCle(rsa.ExportSubjectPublicKeyInfoPem()), Is.Null);
            }));
    }

    [Test]
    public void Maj_WhenPublicKeyOutsideDefaultFolder_ShouldFindKey()
    {
        var dossier = Directory.CreateTempSubdirectory("wilco-maj-cle-");
        try
        {
            using var cle = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var options = new OptionsMiseAJour { Dossier = dossier.FullName, ClePublique = Path.Combine(dossier.FullName, "publication.pem") };
            using var sortie = new StringWriter();
            using var erreurs = new StringWriter();

            int code;
            try
            {
                code = MiseAJourHote.Executer(["cle"], options, new StringReader(cle.ExportSubjectPublicKeyInfoPem()), sortie, erreurs, _Dimanche3h);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                code = -1;
            }

            Assert.Multiple(() =>
            {
                Assert.That(code, Is.Zero, erreurs.ToString());
                Assert.That(File.Exists(options.ClePublique), Is.True, "la clé est écrite là où « maj decider » la lit");
            });
        }
        finally
        {
            dossier.Delete(true);
        }
    }

    [Test]
    public void Dossier_WhenToolIsInstalledOrNot_ShouldShowStateOnlyWhereTheExchangeFolderExists()
    {
        var dossier = Directory.CreateTempSubdirectory("wilco-maj-");
        try
        {
            var absent = new DossierMiseAJour(Path.Combine(dossier.FullName, "absent"), "dim 02:00-04:00", Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance);
            var present = new DossierMiseAJour(dossier.FullName, "dim 02:00-04:00", Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance);
            Scenarios.Run(
                ("sans dossier (LXC, stack du cœur) : pas d'état, signe de vie ignoré, demande impossible", () =>
                {
                    absent.SignalerVivant("1.0.1", _Dimanche3h);
                    Assert.That(absent.Etat(), Is.Null);
                    Assert.That(() => absent.Demander(new DemandeMiseAJour("1.0.1", _Dimanche3h, "jules", null)), Throws.InstanceOf<IOException>());
                }),
                ("demande posée puis résultat de l'outil : l'état les montre", () =>
                {
                    present.Demander(new DemandeMiseAJour("1.0.1", _Dimanche3h, "jules", "o1"));
                    File.WriteAllText(Path.Combine(dossier.FullName, DossierMiseAJour.Resultat),
                        """{"issue":"retour-arriere","code":"sans-nouvelles","version":"1.0.1","depuis":"1.0.0","le":"2026-11-08T02:20:00Z"}""");
                    var etat = present.Etat()!;
                    Assert.That((etat.Fenetre, etat.Demandee, etat.Issue, etat.Code), Is.EqualTo(("dim 02:00-04:00", "1.0.1", "retour-arriere", "sans-nouvelles")));
                }));
        }
        finally
        {
            dossier.Delete(recursive: true);
        }
    }

    // "\d" accepts Unicode digits, which int.Parse refuses: a badly written version or window is refused, without an exception.
    [TestCase("0.\u0662\u0661.1")]
    [TestCase("\u0967.2.3.4")]
    public void VersionValide_WhenADigitIsNotAscii_ShouldRefuse(string version) =>
        Assert.That(ReglesMiseAJour.VersionValide(version), Is.False);

    [TestCase("* \u0660\u0663:00-05:00")]
    [TestCase("sam 23:00-0\u0662:00")]
    public void Lire_WhenAnHourDigitIsNotAscii_ShouldBeNull(string fenetre) =>
        Assert.That(FenetreMaintenance.Lire(fenetre), Is.Null);
}
