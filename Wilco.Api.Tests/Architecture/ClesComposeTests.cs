using YamlDotNet.RepresentationModel;

namespace Wilco.Api.Tests.Architecture;

/// <summary>
///     Guard of the "cles" volume in docker-compose.yml: preparation service without network or privileges, UI without access to the
///     master key or to the database, PostgreSQL on an internal network shared with the API only, no clear database password for postgres.
/// </summary>
[TestFixture]
public sealed class ClesComposeTests
{
    private static readonly YamlMappingNode _Racine = Charger();
    private static readonly YamlMappingNode _Services = (YamlMappingNode)_Racine["services"];

    private static YamlMappingNode Charger()
    {
        for (var dir = new DirectoryInfo(TestContext.CurrentContext.TestDirectory); dir is not null; dir = dir.Parent)
        {
            var chemin = Path.Combine(dir.FullName, "docker-compose.yml");
            if (File.Exists(Path.Combine(dir.FullName, "Wilco.slnx")) && File.Exists(chemin))
            {
                var flux = new YamlStream();
                using var lecteur = new StreamReader(chemin);
                flux.Load(lecteur);
                return (YamlMappingNode)flux.Documents[0].RootNode;
            }
        }

        throw new InvalidOperationException("docker-compose.yml introuvable.");
    }

    private static YamlMappingNode Service(string nom) => (YamlMappingNode)_Services[nom];

    private static YamlNode? Champ(YamlMappingNode noeud, string cle) => noeud.Children.TryGetValue(new YamlScalarNode(cle), out var v) ? v : null;

    private static IEnumerable<string> Liste(YamlNode? noeud) => noeud switch
    {
        YamlSequenceNode sequence => sequence.Children.Select(c => c.ToString()),
        YamlMappingNode table => table.Children.Keys.Select(k => k.ToString()),
        _ => []
    };

    /// <summary>Mounts of the cles volume: (subfolder or "" for the whole volume, read-only).</summary>
    private static List<(string SousDossier, bool LectureSeule)> MontagesCles(string service)
    {
        var montages = new List<(string, bool)>();
        foreach (var montage in ((YamlSequenceNode?)Champ(Service(service), "volumes"))?.Children ?? [])
        {
            if (montage is YamlScalarNode court && court.Value!.StartsWith("cles:", StringComparison.Ordinal))
                montages.Add(("", court.Value.EndsWith(":ro", StringComparison.Ordinal)));
            else if (montage is YamlMappingNode longue && Champ(longue, "source")?.ToString() == "cles")
            {
                var sousDossier = Champ(longue, "volume") is YamlMappingNode options ? Champ(options, "subpath")?.ToString() ?? "" : "";
                montages.Add((sousDossier, Champ(longue, "read_only")?.ToString() == "true"));
            }
        }

        return montages;
    }

    [Test]
    public void Cles_WhenDeclared_ShouldRunWithoutNetworkPrivilegeOrWritableRoot()
    {
        var cles = Service("cles");

        Assert.That(Champ(cles, "network_mode")?.ToString(), Is.EqualTo("none"));
        Assert.That(Champ(cles, "read_only")?.ToString(), Is.EqualTo("true"));
        Assert.That(Liste(Champ(cles, "cap_drop")), Is.EqualTo(new[] { "ALL" }));
        Assert.That(Liste(Champ(cles, "security_opt")), Does.Contain("no-new-privileges:true"));
        Assert.That(Liste(Champ(cles, "command")), Is.EqualTo(new[] { "cles" }));
        Assert.That(Champ(cles, "ports"), Is.Null);
    }

    [Test]
    public void Cles_WhenRunEachStart_ShouldCoverEveryImageVolumeSoNoAnonymousVolumePilesUp()
    {
        // VOLUME paths of the API image (Wilco.Api/Dockerfile): not covered, each run of the cles service leaves an anonymous volume.
        string[] cheminsImage = ["/app/data", "/app/connecteur", "/pki/coeur", "/pki/portail"];
        var cles = Service("cles");
        var couverts = Liste(Champ(cles, "tmpfs")).Concat(Liste(Champ(cles, "volumes")).Select(v => v.Split(':')[1])).ToList();

        Assert.That(couverts, Is.SupersetOf(cheminsImage));
        Assert.That(Liste(Champ(cles, "volumes")), Does.Contain("api-data:/app/data:ro"), "repère d'import de l'API, lu seulement");
    }

    [Test]
    public void Web_WhenMountingTheKeysVolume_ShouldOnlySeeItsReadOnlySubfolder()
    {
        Assert.That(MontagesCles("web"), Is.EqualTo(new[] { ("web", true) }));
        Assert.That(Liste(Champ(Service("web"), "networks")), Does.Not.Contain("base"));
    }

    [Test]
    public void Portail_WhenDeclared_ShouldNeverMountTheKeysVolume() =>
        Assert.That(MontagesCles("portail"), Is.Empty);

    [Test]
    public void Postgres_WhenDeclared_ShouldReadItsPasswordFromTheBaseSubfolderOnInternalNetwork()
    {
        var postgres = Service("postgres");
        var environnement = (YamlMappingNode)Champ(postgres, "environment")!;

        Assert.That(Champ(environnement, "POSTGRES_PASSWORD"), Is.Null);
        Assert.That(Champ(environnement, "POSTGRES_PASSWORD_FILE")?.ToString(), Is.EqualTo("/cles/postgres"));
        Assert.That(MontagesCles("postgres"), Is.EqualTo(new[] { ("base", true) }));
        Assert.That(Liste(Champ(postgres, "networks")), Is.EqualTo(new[] { "base" }));
    }

    [Test]
    public void BaseNetwork_WhenDeclared_ShouldBeInternalAndSharedByPostgresAndApiOnly()
    {
        var services = _Services.Children.Keys.Select(k => k.ToString())
            .Where(nom => Liste(Champ(Service(nom), "networks")).Contains("base"))
            .ToList();

        Assert.That(services, Is.EquivalentTo(new[] { "postgres", "api" }));
        Assert.That(Champ((YamlMappingNode)((YamlMappingNode)_Racine["networks"])["base"], "internal")?.ToString(), Is.EqualTo("true"));
        Assert.That(MontagesCles("api"), Is.EqualTo(new[] { ("", true) }));
    }
}
