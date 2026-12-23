using System.Diagnostics;

namespace Wilco.Api.Tests.Connecteur;

/// <summary>
///     VM update tool (deploy/connecteur/maj/wilco-connecteur-maj.sh) run with a fake <c>docker</c>: a switchover that fails,
///     or is cut in the middle of the health check, goes back to the previous image (before: script stopped, .env on the new image,
///     no rollback).
/// </summary>
[TestFixture]
public sealed class MiseAJourScriptTests
{
    private const string Avant = "wilco-connecteur:1.1.1";
    private static readonly string _AvantId = "sha256:" + new string('a', 64);
    private static readonly string _Empreinte = "sha256:" + new string('b', 64);
    private string _Racine = "";
    private string _Pile = "";
    private string _Echange = "";
    private string _Script = "";

    [SetUp]
    public void SetUp()
    {
        var racine = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
        while (racine is not null && !File.Exists(Path.Combine(racine.FullName, "Wilco.slnx")))
            racine = racine.Parent;
        _Script = racine is null ? "" : Path.Combine(racine.FullName, "deploy", "connecteur", "maj", "wilco-connecteur-maj.sh");
        if (OperatingSystem.IsWindows() || !File.Exists(_Script) || !File.Exists("/usr/bin/flock"))
            Assert.Ignore("bash, flock ou script absent");
        _Racine = Directory.CreateTempSubdirectory("wilco-majsh-").FullName;
        _Pile = Directory.CreateDirectory(Path.Combine(_Racine, "pile")).FullName;
        _Echange = Directory.CreateDirectory(Path.Combine(_Racine, "echange")).FullName;
        Directory.CreateDirectory(Path.Combine(_Racine, "bin"));
        File.WriteAllText(Path.Combine(_Pile, ".env"), $"WILCO_VERSION=1.1.1\nWILCO_CONNECTEUR_IMAGE={Avant}\n");
        File.WriteAllText(Path.Combine(_Echange, "demande.json"), "{}");
    }

    [TearDown]
    public void TearDown()
    {
        if (_Racine.Length > 0)
            Directory.Delete(_Racine, true);
    }

    // Fake docker: image inspect → identifier; maj source/decider → an image from the registry; compose up → fails the first N times;
    // maj sante → the given answer. Every call is recorded.
    private void FauxDocker(int composeEnEchec, string sante, string? source = null, string? decider = null)
    {
        var docker = Path.Combine(_Racine, "bin", "docker");
        File.WriteAllText(docker, $$"""
            #!/usr/bin/env bash
            echo "$*" >> "{{_Racine}}/appels"
            case "$*" in
              "image inspect"*) echo "{{_AvantId}}" ;;
              *" maj source"*) echo "{{source ?? "file:///nulle-part 1.1.2"}}" ;;
              *" maj decider"*) echo "{{decider ?? $"appliquer depot/wilco-connecteur@{_Empreinte} registre 1.1.2 1 -"}}" ;;
              "load"*) exit 1 ;;
              *" maj sante"*) echo "{{sante}}" ;;
              "pull"*) exit 0 ;;
              "tag"*) exit 0 ;;
              "compose"*)
                n=$(cat "{{_Racine}}/compose" 2>/dev/null || echo 0); echo $((n + 1)) > "{{_Racine}}/compose"
                (( n < {{composeEnEchec}} )) && exit 1
                exit 0 ;;
            esac
            """.Replace("\r", "", StringComparison.Ordinal));
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(docker, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    private (int Code, string Sortie) Lancer()
    {
        var info = new ProcessStartInfo("bash", [_Script])
        {
            RedirectStandardOutput = true, RedirectStandardError = true,
            Environment =
            {
                ["PATH"] = Path.Combine(_Racine, "bin") + ":" + Environment.GetEnvironmentVariable("PATH"),
                ["WILCO_PILE"] = _Pile, ["WILCO_MAJ_DOSSIER"] = _Echange, ["WILCO_MAJ_VERROU"] = Path.Combine(_Racine, "verrou"),
                ["WILCO_MAJ_PAS"] = "0"
            }
        };
        using var processus = Process.Start(info)!;
        var sortie = processus.StandardOutput.ReadToEndAsync();
        var erreurs = processus.StandardError.ReadToEndAsync();
        Assert.That(processus.WaitForExit(60_000), Is.True, "script figé");
        return (processus.ExitCode, sortie.Result + erreurs.Result);
    }

    private string Image() => File.ReadAllLines(Path.Combine(_Pile, ".env")).Single(l => l.StartsWith("WILCO_CONNECTEUR_IMAGE=", StringComparison.Ordinal));

    [Test]
    public void Script_WhenComposeUpFailsAtTheSwitch_ShouldRollBackAndWriteTheResult()
    {
        FauxDocker(composeEnEchec: 1, sante: "rien");

        var (code, sortie) = Lancer();

        Assert.Multiple(() =>
        {
            Assert.That(code, Is.Zero, sortie);
            Assert.That(Image(), Is.EqualTo("WILCO_CONNECTEUR_IMAGE=" + Avant));
            Assert.That(File.ReadAllText(Path.Combine(_Echange, "resultat.json")), Does.Contain("\"issue\":\"retour-arriere\"").And.Contain("bascule-en-echec"));
            Assert.That(File.Exists(Path.Combine(_Echange, "demande.json")), Is.False);
            Assert.That(File.Exists(Path.Combine(_Pile, ".bascule-en-cours")), Is.False);
        });
    }

    [Test]
    public void Script_WhenASwitchWasCutDuringTheHealthCheck_ShouldRollBackWithTheImageNotedBeforeTheSwitch()
    {
        FauxDocker(composeEnEchec: 0, sante: "retour-arriere");
        // Cut after the switchover: .env on the new image, switchover noted next to it.
        File.WriteAllText(Path.Combine(_Pile, ".env"), "WILCO_VERSION=1.1.1\nWILCO_CONNECTEUR_IMAGE=depot/wilco-connecteur@" + _Empreinte + "\n");
        File.WriteAllText(Path.Combine(_Pile, ".bascule-en-cours"), $"{Avant}\n{_AvantId}\n1.1.2\n2026-11-13T02:00:00Z\n10\n");

        var (code, sortie) = Lancer();

        Assert.Multiple(() =>
        {
            Assert.That(code, Is.Zero, sortie);
            Assert.That(Image(), Is.EqualTo("WILCO_CONNECTEUR_IMAGE=" + Avant));
            Assert.That(File.ReadAllText(Path.Combine(_Echange, "resultat.json")), Does.Contain("\"issue\":\"retour-arriere\"").And.Contain("\"depuis\":\"" + Avant + "\""));
            Assert.That(File.Exists(Path.Combine(_Pile, ".bascule-en-cours")), Is.False);
            Assert.That(File.ReadAllText(Path.Combine(_Racine, "appels")), Does.Contain("--entrypoint dotnet " + _AvantId), "outil de l'image d'avant");
        });
    }

    [Test]
    public void Script_WhenTheHealthCheckSaysOk_ShouldKeepTheNewImageAndClearTheSwitch()
    {
        FauxDocker(composeEnEchec: 0, sante: "ok");

        var (code, sortie) = Lancer();

        Assert.Multiple(() =>
        {
            Assert.That(code, Is.Zero, sortie);
            Assert.That(Image(), Is.EqualTo("WILCO_CONNECTEUR_IMAGE=depot/wilco-connecteur@" + _Empreinte));
            Assert.That(File.ReadAllText(Path.Combine(_Echange, "resultat.json")), Does.Contain("\"issue\":\"ok\""));
            Assert.That(File.Exists(Path.Combine(_Pile, ".bascule-en-cours")), Is.False);
        });
    }

    [Test]
    public void Script_WhenTheRollbackItselfFails_ShouldKeepTheSwitchForTheNextPass()
    {
        FauxDocker(composeEnEchec: 2, sante: "rien");

        var (code, _) = Lancer();
        var bascule = File.ReadAllText(Path.Combine(_Pile, ".bascule-en-cours"));
        var (codeSuivant, sortie) = Lancer();

        Assert.Multiple(() =>
        {
            Assert.That(code, Is.Not.Zero);
            Assert.That(bascule, Does.EndWith("retour\n"));
            Assert.That(codeSuivant, Is.Zero, sortie);
            Assert.That(Image(), Is.EqualTo("WILCO_CONNECTEUR_IMAGE=" + Avant));
            Assert.That(File.Exists(Path.Combine(_Pile, ".bascule-en-cours")), Is.False);
        });
    }

    [Test]
    public void Script_WhenExchangeFolderIsMissing_ShouldExitQuietly()
    {
        // Tool installed before the exchange folder (or folder removed): nothing to do, never a failed run.
        FauxDocker(composeEnEchec: 0, sante: "ok");
        Directory.Delete(_Echange, true);

        var (code, sortie) = Lancer();

        Assert.Multiple(() =>
        {
            Assert.That(code, Is.Zero, sortie);
            Assert.That(Directory.GetDirectories(_Racine, ".wilco-connecteur-maj.*"), Is.Empty, "aucun dossier temporaire laissé");
        });
    }

    [Test]
    public void Maj_WhenDockerLoadFails_ShouldWriteResultat()
    {
        // Signed, safe archive (one image, untagged), but that docker load does not load (disk full, damaged archive).
        var source = Directory.CreateDirectory(Path.Combine(_Racine, "source")).FullName;
        var contenu = Directory.CreateDirectory(Path.Combine(_Racine, "contenu")).FullName;
        File.WriteAllText(Path.Combine(contenu, "manifest.json"), $$"""[{"Config":"blobs/sha256/{{new string('c', 64)}}","RepoTags":null,"Layers":[]}]""");
        var archive = Path.Combine(source, "wilco-connecteur-1.1.2.tar");
        System.Formats.Tar.TarFile.CreateFromDirectory(contenu, archive, false);
        File.WriteAllText(Path.Combine(source, "wilco-connecteur-1.1.2.json"), "{}");
        var somme = "sha256:" + Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(archive)));
        FauxDocker(composeEnEchec: 0, sante: "ok", source: "file://" + source + " 1.1.2",
            decider: $"appliquer wilco-connecteur@{_Empreinte} archive 1.1.2 1 {somme}");

        var (code, sortie) = Lancer();

        Assert.Multiple(() =>
        {
            Assert.That(code, Is.Zero, sortie);
            Assert.That(File.Exists(Path.Combine(_Echange, "resultat.json")), Is.True, "le cœur apprend l'échec : " + sortie);
            Assert.That(File.Exists(Path.Combine(_Echange, "resultat.json")) ? File.ReadAllText(Path.Combine(_Echange, "resultat.json")) : "",
                Does.Contain("\"issue\":\"refus\"").And.Contain("chargement-impossible"));
            Assert.That(Image(), Is.EqualTo("WILCO_CONNECTEUR_IMAGE=" + Avant), "aucune bascule");
        });
    }

    [Test]
    public void Resultat_WhenTmpPathIsSymlink_ShouldNotFollowLink()
    {
        FauxDocker(composeEnEchec: 1, sante: "rien");
        // Compromised connector: links to root's files placed in the exchange folder.
        var victime = Path.Combine(_Racine, "victime");
        var env = Path.Combine(_Racine, "env-de-root");
        var dossierVictime = Directory.CreateDirectory(Path.Combine(_Racine, "dossier-de-root")).FullName;
        File.WriteAllText(victime, "intact");
        File.WriteAllText(env, "intact");
        File.CreateSymbolicLink(Path.Combine(_Echange, "resultat.json.tmp"), victime);
        File.CreateSymbolicLink(Path.Combine(_Echange, "precedente"), env);
        Directory.CreateSymbolicLink(Path.Combine(_Echange, "resultat.json"), dossierVictime);

        var (code, sortie) = Lancer();
        var resultat = new FileInfo(Path.Combine(_Echange, "resultat.json"));
        var precedente = new FileInfo(Path.Combine(_Echange, "precedente"));

        Assert.Multiple(() =>
        {
            Assert.That(code, Is.Zero, sortie);
            Assert.That(File.ReadAllText(victime), Is.EqualTo("intact"), "le lien resultat.json.tmp n'est pas suivi");
            Assert.That(File.ReadAllText(env), Is.EqualTo("intact"), "le lien precedente n'est pas suivi");
            Assert.That(Directory.GetFileSystemEntries(dossierVictime), Is.Empty, "rien n'est déposé par le lien resultat.json");
            Assert.That(resultat.LinkTarget, Is.Null, "resultat.json est remplacé par un vrai fichier");
            Assert.That(precedente.LinkTarget, Is.Null);
            Assert.That(resultat.LinkTarget is null && resultat.Exists ? File.ReadAllText(resultat.FullName) : "", Does.Contain("retour-arriere"));
            Assert.That(precedente.LinkTarget is null && precedente.Exists ? File.ReadAllText(precedente.FullName) : "", Is.EqualTo(Avant + "\n"));
        });
    }
}
