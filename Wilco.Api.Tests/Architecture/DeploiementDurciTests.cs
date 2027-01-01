using System.Diagnostics;
using System.Text.RegularExpressions;
using YamlDotNet.RepresentationModel;

namespace Wilco.Api.Tests.Architecture;

/// <summary>
///     Hardening of the deployment: api, web and portal read-only with memory and process
///     limits adjustable in the .env, each writable folder of their image covered by a volume or a tmpfs;
///     images pinned by local identifier (deploy/build-images.sh writes WILCO_*_IMAGE); PostgreSQL apt key verified by its fingerprint.
/// </summary>
[TestFixture]
public sealed partial class DeploiementDurciTests
{
    private static readonly string _Root = RepositoryRoot();
    private static readonly YamlMappingNode _Services = (YamlMappingNode)Charger()["services"];
    private readonly List<string> _Temporaires = [];

    private static readonly (string Service, string Dockerfile, string Prefixe)[] _Durcis =
    [
        ("api", "Wilco.Api/Dockerfile", "WILCO_API"),
        ("web", "Wilco.Web/Dockerfile", "WILCO_WEB"),
        ("portail", "Wilco.Portail/Dockerfile", "WILCO_PORTAIL")
    ];

    [TearDown]
    public void TearDown()
    {
        foreach (var dossier in _Temporaires)
            Directory.Delete(dossier, recursive: true);
        _Temporaires.Clear();
    }

    [GeneratedRegex(@"chown (?:-R )?app:app (?<chemins>(?:/[^\s&;]+\s*)+)")]
    private static partial Regex DossierDeApp();

    private static YamlMappingNode Charger()
    {
        var flux = new YamlStream();
        using var lecteur = new StringReader(ReadSource(Path.Combine(_Root, "docker-compose.yml")));
        flux.Load(lecteur);
        return (YamlMappingNode)flux.Documents[0].RootNode;
    }

    private static YamlMappingNode Service(string nom) => (YamlMappingNode)_Services[nom];

    private static string? Valeur(string service, string cle) =>
        Service(service).Children.TryGetValue(new YamlScalarNode(cle), out var v) ? (v as YamlScalarNode)?.Value : null;

    private static List<string> Liste(string service, string cle) =>
        Service(service).Children.TryGetValue(new YamlScalarNode(cle), out var v) && v is YamlSequenceNode s ? [.. s.Children.Select(c => c.ToString())] : [];

    /// <summary>Mount targets of a service: volumes (short or long form) and tmpfs.</summary>
    private static List<string> Montages(string service)
    {
        var cibles = Liste(service, "tmpfs").Select(t => t.Split(':')[0]).ToList();
        if (Service(service).Children.TryGetValue(new YamlScalarNode("volumes"), out var v) && v is YamlSequenceNode volumes)
        {
            foreach (var volume in volumes.Children)
                cibles.Add(volume is YamlMappingNode longue ? ((YamlScalarNode)longue[new YamlScalarNode("target")]).Value! : volume.ToString().Split(':')[1]);
        }

        return cibles;
    }

    [Test]
    public void Services_WhenApiWebOrPortail_ShouldRunReadOnlyWithMemoryAndProcessLimitsFromTheEnv()
    {
        Assert.Multiple(() =>
        {
            foreach (var (service, _, prefixe) in _Durcis)
            {
                Assert.That(Valeur(service, "read_only"), Is.EqualTo("true"), service);
                Assert.That(Liste(service, "tmpfs").Any(t => t.Split(':')[0] == "/tmp"), Is.True, service + " : /tmp en mémoire");
                Assert.That(Valeur(service, "mem_limit"), Does.Match($@"^\$\{{{prefixe}_MEMOIRE:-\d+[mg]\}}$"), service);
                Assert.That(Valeur(service, "pids_limit"), Does.Match($@"^\$\{{{prefixe}_PROCESSUS:-\d+\}}$"), service);
            }
        });
    }

    /// <summary>Every container that keeps running: its log is bounded (a chatty one filled the disk of the host); the database too has a memory limit.</summary>
    [Test]
    public void Services_WhenTheyKeepRunning_ShouldRotateTheirLogsAndPostgresShouldHaveAMemoryLimit()
    {
        var durables = _Services.Children.Keys.Select(k => k.ToString()).Where(s => Valeur(s, "restart") == "unless-stopped").ToList();

        Assert.Multiple(() =>
        {
            Assert.That(durables, Is.SupersetOf(new[] { "postgres", "api", "web", "portail", "connecteur" }));
            foreach (var service in durables)
            {
                var journal = Service(service).Children.TryGetValue(new YamlScalarNode("logging"), out var noeud) ? noeud as YamlMappingNode : null;
                Assert.That(journal, Is.Not.Null, service + " : journal sans limite");
                if (journal is null)
                    continue;
                var options = (YamlMappingNode)journal["options"];
                Assert.That(journal["driver"].ToString(), Is.EqualTo("json-file"), service);
                Assert.That(options["max-size"].ToString(), Is.EqualTo("${WILCO_JOURNAUX_TAILLE:-10m}"), service);
                Assert.That(options["max-file"].ToString(), Is.EqualTo("${WILCO_JOURNAUX_FICHIERS:-5}"), service);
            }

            Assert.That(Valeur("postgres", "mem_limit"), Is.EqualTo("${WILCO_POSTGRES_MEMOIRE:-1g}"));
        });
    }

    [Test]
    public void Services_WhenReadOnly_ShouldMountEveryFolderTheirImageGivesToApp()
    {
        var oublies = new List<string>();
        foreach (var (service, dockerfile, _) in _Durcis)
        {
            var montages = Montages(service);
            var dossiers = DossierDeApp().Matches(ReadSource(Path.Combine(_Root, dockerfile)))
                .SelectMany(m => m.Groups["chemins"].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
            oublies.AddRange(dossiers.Where(d => !montages.Any(m => m == d || d.StartsWith(m + "/", StringComparison.Ordinal)
                                                                  || m.StartsWith(d + "/", StringComparison.Ordinal)))
                .Select(d => service + ":" + d));
        }

        Assert.That(oublies, Is.Empty, "dossier inscriptible de l'image sans volume ni tmpfs : illisible en écriture sous read_only");
    }

    [Test]
    public void Images_WhenFromTheCore_ShouldBePinnableByIdFromTheEnv()
    {
        var script = ReadSource(Path.Combine(_Root, "deploy", "build-images.sh"));

        Assert.Multiple(() =>
        {
            foreach (var (service, variable) in new[]
                     {
                         ("cles", "WILCO_API_IMAGE"), ("api", "WILCO_API_IMAGE"), ("web", "WILCO_WEB_IMAGE"), ("portail", "WILCO_PORTAIL_IMAGE")
                     })
            {
                Assert.That(Valeur(service, "image"), Does.StartWith("${" + variable + ":-${WILCO_REGISTRY-"), service);
                Assert.That(script, Does.Contain(" " + variable), "build-images.sh épingle " + variable);
            }
        });
    }

    [Test]
    public void DockerfileApi_WhenAddingThePostgresRepository_ShouldVerifyTheKeyFingerprintFirst()
    {
        var dockerfile = ReadSource(Path.Combine(_Root, "Wilco.Api", "Dockerfile"));
        var etapeCle = dockerfile.IndexOf("AS pgdg-cle", StringComparison.Ordinal);
        var etapeBase = dockerfile.IndexOf("AS base", StringComparison.Ordinal);

        Assert.Multiple(() =>
        {
            Assert.That(etapeCle, Is.GreaterThanOrEqualTo(0).And.LessThan(etapeBase), "étape de vérification avant l'image");
            Assert.That(dockerfile, Does.Contain("PGDG_EMPREINTE=B97B0AFCAA1A47F044F244A07FCC7D46ACCC4CF8"));
            Assert.That(dockerfile, Does.Contain("gpg --show-keys --with-colons /pgdg.asc"));
            Assert.That(dockerfile, Does.Contain("COPY --from=pgdg-cle /pgdg.asc /usr/share/postgresql-common/pgdg/apt.postgresql.org.asc"));
            Assert.That(Regex.Count(dockerfile, @"ACCC4CF8\.asc"), Is.EqualTo(1), "clé téléchargée une seule fois, dans l'étape vérifiée");
        });
    }

    [Test]
    public void ConstruireImages_WhenBuiltOnTheHostWithoutRepoDigests_ShouldPinApiWebAndPortailByTheirLocalIdAndKeepTheRest()
    {
        // Images built on the host, never pushed → RepoDigests empty; the local identifier, however, always exists.
        var (racine, code, _) = Construire(identifiantLisible: true);
        var env = File.ReadAllText(Path.Combine(racine, "deploy-ici", ".env"));
        var releve = File.ReadAllText(Path.Combine(racine, "deploy-ici", "image-digests-1.1.2.env"));
        var id = "sha256:" + new string('a', 64);

        Assert.Multiple(() =>
        {
            Assert.That(code, Is.EqualTo(0));
            Assert.That(env, Does.Contain($"WILCO_API_IMAGE={id}\n"));
            Assert.That(env, Does.Contain($"WILCO_WEB_IMAGE={id}\n"));
            Assert.That(env, Does.Contain($"WILCO_PORTAIL_IMAGE={id}\n"));
            Assert.That(env, Does.Not.Contain("WILCO_API_IMAGE=ancienne"));
            Assert.That(env, Does.Contain("WILCO_VERSION=1.1.2\n").And.Contain("AUTRE=garde\n"));
            Assert.That(env, Does.Not.Contain("WILCO_CONNECTEUR_IMAGE"), "connecteur épinglé sur sa VM par son manifeste signé");
            Assert.That(releve, Does.Contain($"WILCO_API_IMAGE={id}\n").And.Contain("# WILCO_API_IMAGE: wilco-api:1.1.2\n"));
            Assert.That(File.ReadAllText(Path.Combine(racine, "precedente", ".env")), Is.EqualTo(PrecedenteEnv),
                "l'installation précédente garde ses propres identifiants (retour arrière)");
        });
    }

    [Test]
    public void ConstruireImages_WhenBuildingTheDemo_ShouldNeverTouchTheEnvOfARealInstallation()
    {
        // The demo images have no sign-in: pinned in the .env, the next "docker compose up -d" would open a real installation to anyone.
        var (racine, code, _) = Construire(identifiantLisible: true, "demo");
        var ici = Path.Combine(racine, "deploy-ici");
        var demo = File.ReadAllText(Path.Combine(ici, ".env.demo"));

        Assert.Multiple(() =>
        {
            Assert.That(code, Is.EqualTo(0));
            Assert.That(File.ReadAllText(Path.Combine(ici, ".env")), Is.EqualTo(NouvelleEnv));
            Assert.That(File.Exists(Path.Combine(ici, "image-digests-1.1.2.env")), Is.False, "relevé de la vraie version jamais écrasé");
            Assert.That(demo, Does.Contain("WILCO_API_IMAGE=sha256:").And.Contain("WILCO_WEB_IMAGE=sha256:"));
            Assert.That(demo, Does.Contain("WILCO_EDITION=-demo\n").And.Contain("WILCO_VERSION=1.1.2\n"));
            Assert.That(demo, Does.Contain("WILCO_BIND=127.0.0.1:\n"), "démo sans connexion : joignable depuis cette machine seulement");
        });
    }

    [Test]
    public void ConstruireImages_WhenTheLocalIdIsUnreadable_ShouldStopAndLeaveTheEnvUntouched()
    {
        var (racine, code, erreurs) = Construire(identifiantLisible: false);

        Assert.Multiple(() =>
        {
            Assert.That(code, Is.Not.EqualTo(0));
            Assert.That(erreurs, Does.Contain("unreadable local ID"));
            Assert.That(File.ReadAllText(Path.Combine(racine, "deploy-ici", ".env")), Is.EqualTo(NouvelleEnv), "jamais une étiquette mobile à la place");
        });
    }

    [Test]
    public void Api_WhenItsDataProtectionKeysAreEphemeral_ShouldProtectNothingWithThem()
    {
        // Data Protection key ring of the API in the /home/app tmpfs, redone at each startup. Harmless as long as nothing
        // on the API side uses it; a new use must first give it a volume (like web-keys for the UI).
        var usages = Directory.EnumerateFiles(_Root, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                        && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Where(f => Path.GetRelativePath(_Root, f).Split(Path.DirectorySeparatorChar)[0] is var projet
                        && (projet == "Entities" || projet.StartsWith("Wilco.", StringComparison.Ordinal)) && !projet.EndsWith(".Tests", StringComparison.Ordinal)
                        && projet is not ("Wilco.Web" or "Wilco.Portail"))
            .Where(f => UsageDataProtection().IsMatch(ReadSource(f)))
            .Select(f => Path.GetRelativePath(_Root, f))
            .ToList();

        Assert.That(usages, Is.Empty, "trousseau de l'API éphémère : monter un volume sur /home/app/.aspnet/DataProtection-Keys avant de s'en servir");
    }

    [Test]
    public void Web_WhenReadOnly_ShouldKeepItsDataProtectionKeysOnTheirVolumeNotInMemory()
    {
        // Session cookies, SSO state: a lost key signs everyone out at restart.
        const string cles = "/home/app/.aspnet/DataProtection-Keys";
        var volumes = Liste("web", "volumes");

        Assert.Multiple(() =>
        {
            Assert.That(volumes, Does.Contain("web-keys:" + cles));
            Assert.That(Liste("web", "tmpfs").Select(t => t.Split(':')[0]).Where(t => cles == t || cles.StartsWith(t + "/", StringComparison.Ordinal)),
                Is.Empty, "aucun tmpfs au-dessus du trousseau");
        });
    }

    [GeneratedRegex(@"IDataProtect|CreateProtector|AddDataProtection|AddCookie\(|AddAntiforgery|UseAntiforgery|AddSession\(|AddOpenIdConnect")]
    private static partial Regex UsageDataProtection();

    private const string NouvelleEnv = "WILCO_VERSION=1.1.2\nWILCO_API_IMAGE=ancienne\nAUTRE=garde\n";
    private const string PrecedenteEnv = "WILCO_VERSION=1.1.1\nWILCO_API_IMAGE=sha256:0123\n";

    /// <summary>
    ///     Script copied into a new folder (deploy-ici = compose folder, next to a "precedente" installation), run with a fake
    ///     docker: RepoDigests always empty (image built on the host), local identifier readable or not.
    /// </summary>
    private (string Racine, int Code, string Erreurs) Construire(bool identifiantLisible, params string[] edition)
    {
        var source = Path.Combine(_Root, "deploy", "build-images.sh");
        if (OperatingSystem.IsWindows() || !File.Exists("/bin/bash"))
            Assert.Ignore("bash absent");
        var racine = Directory.CreateTempSubdirectory("wilco-images-").FullName;
        _Temporaires.Add(racine);
        var ici = Path.Combine(racine, "deploy-ici");
        Directory.CreateDirectory(Path.Combine(ici, "deploy"));
        Directory.CreateDirectory(Path.Combine(racine, "precedente"));
        Directory.CreateDirectory(Path.Combine(racine, "bin"));
        File.Copy(source, Path.Combine(ici, "deploy", "build-images.sh"));
        File.WriteAllText(Path.Combine(ici, ".env"), NouvelleEnv);
        File.WriteAllText(Path.Combine(racine, "precedente", ".env"), PrecedenteEnv);
        var docker = Path.Combine(racine, "bin", "docker");
        var id = identifiantLisible ? "sha256:" + new string('a', 64) : "";
        File.WriteAllText(docker, "#!/usr/bin/env bash\ncase \"$1 $2 $4\" in\n  \"image inspect {{.Id}}\") echo \"" + id + "\" ;;\nesac\nexit 0\n");
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(docker, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var info = new ProcessStartInfo("bash", [Path.Combine(ici, "deploy", "build-images.sh"), "1.1.2", .. edition])
        {
            RedirectStandardOutput = true, RedirectStandardError = true,
            Environment = { ["PATH"] = Path.Combine(racine, "bin") + ":" + Environment.GetEnvironmentVariable("PATH"), ["WILCO_REGISTRY"] = "" }
        };
        using var processus = Process.Start(info)!;
        var sortie = processus.StandardOutput.ReadToEndAsync();
        var erreurs = processus.StandardError.ReadToEnd();
        processus.WaitForExit();
        _ = sortie.Result;
        return (racine, processus.ExitCode, erreurs);
    }
}
