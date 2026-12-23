using System.Diagnostics;
using System.Security.Cryptography;

namespace Wilco.Api.Tests.Connecteur;

/// <summary>
///     LXC install script of the connector (deploy/connecteur/lxc/wilco-connecteur-lxc.sh) run with fake node tools
///     (<c>pct</c>, <c>pvesm</c>, <c>pvesh</c>, <c>curl</c>) and a fake <c>ip</c> in the container.
/// </summary>
[TestFixture]
public sealed class ConnecteurLxcScriptTests
{
    private string _Racine = "";
    private string _Script = "";

    [SetUp]
    public void SetUp()
    {
        var racine = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
        while (racine is not null && !File.Exists(Path.Combine(racine.FullName, "Wilco.slnx")))
            racine = racine.Parent;
        _Script = racine is null ? "" : Path.Combine(racine.FullName, "deploy", "connecteur", "lxc", "wilco-connecteur-lxc.sh");
        if (OperatingSystem.IsWindows() || !File.Exists(_Script) || !File.Exists("/usr/bin/sha256sum"))
            Assert.Ignore("bash, sha256sum ou script absent");
        _Racine = Directory.CreateTempSubdirectory("wilco-lxcsh-").FullName;
        Directory.CreateDirectory(Path.Combine(_Racine, "bin"));
        Directory.CreateDirectory(Path.Combine(_Racine, "modeles"));
    }

    [TearDown]
    public void TearDown()
    {
        if (_Racine.Length > 0)
            Directory.Delete(_Racine, true);
    }

    private void Outil(string nom, string corps)
    {
        var chemin = Path.Combine(_Racine, "bin", nom);
        File.WriteAllText(chemin, ("#!/usr/bin/env bash\n" + corps + "\n").Replace("\r", "", StringComparison.Ordinal));
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(chemin, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    // Container with a static IP and no gateway: an address on eth0, no default route.
    private void FauxNoeud()
    {
        var appels = Path.Combine(_Racine, "appels");
        Outil("id", "echo 0");
        Outil("sleep", "exit 0");
        Outil("pvesh", "echo 123");
        Outil("curl", "exit 1");
        Outil("pvesm", $"echo \"{_Racine}/modeles/${{2#*vztmpl/}}\"");
        Outil("ip", """
            case "$*" in
              *"route show default"*) exit 0 ;;
              *"addr show"*) echo "    inet 192.0.2.20/24 scope global eth0" ;;
            esac
            """);
        Outil("pct", $$"""
            echo "$*" >> "{{appels}}"
            case "$1" in
              status) exit 1 ;;
              exec) shift 2; [[ "${1:-}" == "--" ]] && shift; [[ "${1:-}" == sh ]] && exec "$@"; exit 0 ;;
              *) exit 0 ;;
            esac
            """);
    }

    [Test]
    public void Install_WhenFixedIpWithoutGateway_ShouldEnrol()
    {
        FauxNoeud();
        var modele = Path.Combine(_Racine, "modeles", "wilco-connecteur-1.0.0.tar.zst");
        File.WriteAllText(modele, "modele");
        var somme = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(modele)));
        var info = new ProcessStartInfo("bash", [_Script, "--coeur", "https://wilco.example.test:8443", "--jeton", "jeton-essai", "--empreinte-ac", "AA:BB"])
        {
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true,
            Environment =
            {
                ["PATH"] = Path.Combine(_Racine, "bin") + ":" + Environment.GetEnvironmentVariable("PATH"),
                ["NON_INTERACTIF"] = "1", ["CTID"] = "123", ["STOCKAGE"] = "local-lvm", ["STOCKAGE_MODELES"] = "local", ["IP"] = "192.0.2.20/24",
                ["PASSERELLE"] = "", ["WILCO_LXC_URL"] = "https://example.test/wilco-connecteur-1.0.0.tar.zst", ["WILCO_LXC_SHA256"] = somme
            }
        };
        using var processus = Process.Start(info)!;
        processus.StandardInput.Close();
        var sortie = processus.StandardOutput.ReadToEndAsync();
        var erreurs = processus.StandardError.ReadToEndAsync();
        Assert.That(processus.WaitForExit(60_000), Is.True, "script figé");
        var texte = sortie.Result + erreurs.Result;
        var appels = File.Exists(Path.Combine(_Racine, "appels")) ? File.ReadAllText(Path.Combine(_Racine, "appels")) : "";

        Assert.Multiple(() =>
        {
            Assert.That(processus.ExitCode, Is.Zero, texte);
            Assert.That(appels, Does.Contain("wilco-connecteur enroler --coeur https://wilco.example.test:8443"), "enrôlement lancé");
            Assert.That(appels, Does.Contain("systemctl start wilco-connecteur"));
            Assert.That(appels, Does.Not.Contain(",gw="), "aucune passerelle inventée");
        });
    }
}
