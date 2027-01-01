using System.Text.RegularExpressions;
using YamlDotNet.RepresentationModel;

namespace Wilco.Api.Tests.Architecture;

/// <summary>
///     Guard of the single compose (the compose stays as simple as possible: the containers, the network and their volumes, in a single
///     file): a single file, no hard-coded volume name (two stacks on the same host never share a
///     volume), no mandatory variable or secret, three profiles at most, <c>docker compose up -d</c> without a profile = the full kit.
/// </summary>
[TestFixture]
public sealed partial class ComposeMinimalTests
{
    /// <summary>Allowed optional overrides (ports, version, registry, edition, pinned images, limits): never a secret.</summary>
    private static readonly string[] _AllowedVariables =
    [
        "WILCO_PORT", "WILCO_HTTP_PORT", "WILCO_TUNNEL_PORT", "WILCO_PORTAIL_PORT", "WILCO_BIND", "WILCO_VERSION", "WILCO_REGISTRY", "WILCO_EDITION", "WILCO_LANGUAGE",
        "WILCO_CONNECTEUR_IMAGE", "WILCO_API_IMAGE", "WILCO_WEB_IMAGE", "WILCO_PORTAIL_IMAGE", "WILCO_API_MEMOIRE", "WILCO_API_PROCESSUS",
        "WILCO_WEB_MEMOIRE", "WILCO_WEB_PROCESSUS", "WILCO_PORTAIL_MEMOIRE", "WILCO_PORTAIL_PROCESSUS", "WILCO_PORTAIL_PROXYS", "WILCO_WS_ORIGINES",
        "WILCO_SCRIPTS_AUTO", "WILCO_POSTGRES_MEMOIRE", "WILCO_JOURNAUX_TAILLE", "WILCO_JOURNAUX_FICHIERS"
    ];

    private static readonly string[] _AllowedProfiles = ["demo", "demo-connexion", "connecteur"];

    private static readonly string _Root = RepositoryRoot();
    private static readonly string _ComposeText = ReadSource(Path.Combine(_Root, "docker-compose.yml"));
    private static readonly YamlMappingNode _Compose = Charger();
    private static readonly YamlMappingNode _Services = (YamlMappingNode)_Compose["services"];

    [GeneratedRegex(@"\$\{(?<nom>[A-Za-z0-9_]+)(?<forme>:?[-?+=])?")]
    private static partial Regex Variable();

    private static YamlMappingNode Charger()
    {
        var flux = new YamlStream();
        using var lecteur = new StringReader(_ComposeText);
        flux.Load(lecteur);
        return (YamlMappingNode)flux.Documents[0].RootNode;
    }

    private static YamlNode? Champ(YamlMappingNode noeud, string cle) => noeud.Children.TryGetValue(new YamlScalarNode(cle), out var v) ? v : null;

    private static IEnumerable<string> Liste(YamlNode? noeud) => noeud switch
    {
        YamlSequenceNode sequence => sequence.Children.Select(c => c.ToString()),
        YamlMappingNode table => table.Children.Keys.Select(k => k.ToString()),
        _ => []
    };

    private static List<string> Profils(string service) => [.. Liste(Champ((YamlMappingNode)_Services[service], "profiles"))];

    private static List<string> ServicesSansProfil() => [.. _Services.Children.Keys.Select(k => k.ToString()).Where(s => Profils(s).Count == 0)];

    [Test]
    public void Compose_WhenListed_ShouldBeTheOnlyComposeFile()
    {
        var fichiers = Directory.EnumerateFiles(_Root, "*.yml", SearchOption.AllDirectories)
            .Concat(Directory.EnumerateFiles(_Root, "*.yaml", SearchOption.AllDirectories))
            .Select(f => Path.GetRelativePath(_Root, f).Replace('\\', '/'))
            .Where(f => !f.Contains("/bin/", StringComparison.Ordinal) && !f.Contains("/obj/", StringComparison.Ordinal)
                        && !f.StartsWith("screenshot/", StringComparison.Ordinal) && !f.StartsWith("node_modules/", StringComparison.Ordinal)
                        && Regex.IsMatch(Path.GetFileName(f), @"^(docker-)?compose([.\-].+)?\.ya?ml$"))
            .ToList();

        Assert.That(fichiers, Is.EqualTo(new[] { "docker-compose.yml" }), "un seul compose : les variantes sont des profils");
    }

    // "docker compose run --rm api modules take-back …" gives its words to the program, as ModuleWayBackIntegrationTests does.
    [Test]
    public void Api_WhenItIsGivenACommand_ShouldHandItToTheProgram()
    {
        var api = (YamlMappingNode)_Services["api"];

        Assert.That((Champ(api, "entrypoint"), Champ(api, "command")), Is.EqualTo(((YamlNode?)null, (YamlNode?)null)));
        Assert.That(ReadSource(Path.Combine(_Root, "Wilco.Api", "Dockerfile")), Does.Contain("ENTRYPOINT [\"dotnet\", \"Wilco.Api.dll\"]"));
    }

    // Same command in the images of the C# and Rust versions: the recipe names the program of neither.
    [TestCase("enroler")]
    [TestCase("datacenter")]
    [TestCase("maj")]
    public void Connecteur_WhenAToolIsStarted_ShouldUseTheCommandCommonToBothVersions(string outil)
    {
        var image = ReadSource(Path.Combine(_Root, "Wilco.Connecteur.Host", "Dockerfile"));

        Assert.Multiple(() =>
        {
            Assert.That(Liste(Champ((YamlMappingNode)_Services[outil], "entrypoint")), Is.EqualTo(new[] { "/usr/bin/wilco-connecteur", outil }));
            Assert.That(image[image.IndexOf(" AS final", StringComparison.Ordinal)..image.IndexOf("USER app", StringComparison.Ordinal)],
                Does.Contain("> /usr/bin/wilco-connecteur").And.Contain("chmod 755 /usr/bin/wilco-connecteur"));
        });
    }

    [Test]
    public void Volumes_WhenDeclared_ShouldNeverFixTheirPhysicalName()
    {
        var volumes = (YamlMappingNode)_Compose["volumes"];
        var figes = volumes.Children.Where(v => v.Value is YamlMappingNode m && (Champ(m, "name") is not null || Champ(m, "external") is not null))
            .Select(v => v.Key.ToString()).ToList();

        Assert.That(figes, Is.Empty, "volumes au nom du projet (wilco_…) : aucune pile d'essai ne monte le volume d'une autre");
    }

    [Test]
    public void Variables_WhenUsed_ShouldAllBeOptionalOverridesWithADefault()
    {
        var utilisees = Variable().Matches(_ComposeText).Select(m => (Nom: m.Groups["nom"].Value, Forme: m.Groups["forme"].Value)).ToList();

        Assert.Multiple(() =>
        {
            Assert.That(utilisees.Select(u => u.Nom).Distinct(), Is.SubsetOf(_AllowedVariables), "aucune variable hors des surcharges facultatives");
            Assert.That(utilisees.Where(u => u.Forme is not ("-" or ":-")).Select(u => u.Nom), Is.Empty, "toute variable a un défaut (jamais ${X}, ${X:?…} ni ${X?…})");
        });
    }

    [Test]
    public void Environment_WhenOnTheDefaultServices_ShouldNeverCarryASecret()
    {
        var secrets = new List<string>();
        foreach (var service in ServicesSansProfil())
        {
            if (Champ((YamlMappingNode)_Services[service], "environment") is not YamlMappingNode environnement)
                continue;
            secrets.AddRange(environnement.Children.Keys.Select(k => k.ToString())
                .Where(k => Regex.IsMatch(k, "PASSWORD|SECRET|TOKEN|KEY|PFX", RegexOptions.IgnoreCase) && !k.EndsWith("_FILE", StringComparison.Ordinal))
                .Select(k => service + ":" + k));
        }

        Assert.That(secrets, Is.Empty, "aucun secret dans le compose : tout est dans le volume cles, l'assistant ou le coffre");
    }

    [Test]
    public void Profiles_WhenDeclared_ShouldBeLimitedToTheThreeExceptions()
    {
        var profils = _Services.Children.Keys.SelectMany(k => Profils(k.ToString())).Distinct().ToList();

        Assert.That(profils, Is.SubsetOf(_AllowedProfiles));
        Assert.That(profils, Is.EquivalentTo(_AllowedProfiles), "chaque exception a ses services");
    }

    [Test]
    public void DefaultServices_WhenStartedWithoutProfile_ShouldBeTheFullKit()
    {
        Assert.That(ServicesSansProfil(), Is.EquivalentTo(new[] { "cles", "postgres", "api", "web", "portail" }));
    }

    [Test]
    public void Services_WhenFromWilco_ShouldDropCapabilitiesAndNewPrivileges()
    {
        var manquants = _Services.Children.Keys.Select(k => k.ToString())
            .Where(s => !s.StartsWith("fake-", StringComparison.Ordinal) && s != "postgres")
            .Where(s => Liste(Champ((YamlMappingNode)_Services[s], "cap_drop")).SequenceEqual(new[] { "ALL" }) is false
                        || !Liste(Champ((YamlMappingNode)_Services[s], "security_opt")).Contains("no-new-privileges:true"))
            .ToList();

        Assert.That(manquants, Is.Empty);
    }

    [Test]
    public void Image_WhenNotConfigured_ShouldBeThePublishedOne()
    {
        var api = (YamlMappingNode)_Services["api"];
        var image = Champ(api, "environment") is YamlMappingNode environnement ? Champ(environnement, "Wilco__ConnecteurImage")?.ToString() : null;
        var publiee = Champ((YamlMappingNode)_Services["connecteur"], "image")?.ToString();

        Assert.That(image, Is.EqualTo(publiee), "la commande « Ajouter une prod » cite l'image que le profil connecteur tire");
    }

    [Test]
    public void Images_WhenDefaulted_ShouldCarryTheVersionOfTheRepository()
    {
        var props = ReadSource(Path.Combine(_Root, "Directory.Build.props"));
        var version = Regex.Match(props, "<Version>([^<]+)</Version>").Groups[1].Value;
        var defauts = Regex.Matches(_ComposeText, @"\$\{WILCO_VERSION:-([^}]+)\}").Select(m => m.Groups[1].Value).Distinct().ToList();

        Assert.That(defauts, Is.EqualTo(new[] { version }), "version figée dans le fichier livré : à monter avec Directory.Build.props");
    }

    [Test]
    public void Images_WhenBuilt_ShouldNeverBeBuiltByTheCompose()
    {
        var avecBuild = _Services.Children.Where(s => Champ((YamlMappingNode)s.Value, "build") is not null).Select(s => s.Key.ToString());

        Assert.That(avecBuild, Is.Empty, "images construites par deploy/build-images.sh, le compose ne fait que les lancer");
    }
}
