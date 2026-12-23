using System.Text.Json;
using Wilco.FakePve;
using YamlDotNet.RepresentationModel;

namespace Wilco.Api.Tests.FakePve;

/// <summary>
///     Demo settings, read where they are: the fake services in <c>docker-compose.yml</c> (demo profile: environment and network alias
///     of the service), the API in <c>demo/appsettings.Demo.json</c> (copied into the demo image, "Demo" environment). The tests build
///     the fake services exactly like the demo.
/// </summary>
internal static class DemoCompose
{
    public const string Paris = "fake-pve-paris";
    public const string Lyon = "fake-pve-lyon";
    public const string Metz = "fake-pve-metz";
    public const string Pbs = "fake-pbs";
    public const string Services = "fake-services";
    public const string Api = "api";

    public static readonly string[] Clusters = [Paris, Lyon, Metz];

    public static string Root { get; } = RepositoryRoot();

    private static readonly YamlMappingNode _Services = LoadServices();

    /// <summary>Demo API settings, flat under their environment variable name (<c>Wilco__DemoNetwork__Tunnels__0</c>).</summary>
    public static IReadOnlyDictionary<string, string> ApiSettings { get; } = LoadApiSettings();

    /// <summary>Addresses and names of the fake datacenters, under their old variable name from <c>.env.demo</c> (DEMO_DC1_URL, DEMO_PBS_URL…).</summary>
    public static IReadOnlyDictionary<string, string> DotEnv { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["DEMO_DC1_NAME"] = ApiSettings["Wilco__DemoDatacenters__0__Name"],
        ["DEMO_DC1_URL"] = ApiSettings["Wilco__DemoDatacenters__0__ApiUrl"],
        ["DEMO_DC2_URL"] = ApiSettings["Wilco__DemoDatacenters__1__ApiUrl"],
        ["DEMO_DC3_URL"] = ApiSettings["Wilco__DemoDatacenters__2__ApiUrl"],
        ["DEMO_PBS_URL"] = ApiSettings["Wilco__DemoPbsServers__0__ApiUrl"]
    };

    /// <summary>Environment variables of the service (the "api" service: settings of the demo image).</summary>
    public static IReadOnlyDictionary<string, string> Environment(string service) =>
        service == Api
            ? ApiSettings
            : ((YamlMappingNode)((YamlMappingNode)_Services[service])["environment"]).Children
                .ToDictionary(c => c.Key.ToString(), c => c.Value.ToString(), StringComparer.Ordinal);

    /// <summary>Network alias of the service.</summary>
    public static IReadOnlyList<string> Aliases(string service) =>
        ((YamlMappingNode)_Services[service]).Children.TryGetValue("networks", out var networks)
        && ((YamlMappingNode)networks).Children.TryGetValue("interne", out var interne)
        && ((YamlMappingNode)interne).Children.TryGetValue("aliases", out var aliases)
            ? ((YamlSequenceNode)aliases).Children.Select(a => a.ToString()).ToList()
            : [];

    /// <summary>Options of the fake Proxmox or fake PBS of this service, as in its container.</summary>
    public static FakePveOptions Options(string service) => FakePveOptions.From(name => Environment(service).GetValueOrDefault(name));

    private static YamlMappingNode LoadServices()
    {
        var flux = new YamlStream();
        using var lecteur = new StreamReader(Path.Combine(Root, "docker-compose.yml"));
        flux.Load(lecteur);
        return (YamlMappingNode)((YamlMappingNode)flux.Documents[0].RootNode)["services"];
    }

    private static Dictionary<string, string> LoadApiSettings()
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        using var document = JsonDocument.Parse(ReadSource(Path.Combine(Root, "demo", "appsettings.Demo.json")));
        Flatten(document.RootElement, "", result);
        return result;
    }

    private static void Flatten(JsonElement element, string prefix, Dictionary<string, string> result)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var property in element.EnumerateObject())
                    Flatten(property.Value, prefix.Length == 0 ? property.Name : prefix + "__" + property.Name, result);
                break;
            case JsonValueKind.Array:
                var index = 0;
                foreach (var item in element.EnumerateArray())
                    Flatten(item, prefix + "__" + index++, result);
                break;
            case JsonValueKind.True or JsonValueKind.False:
                result[prefix] = element.GetBoolean() ? "true" : "false";
                break;
            default:
                result[prefix] = element.ToString();
                break;
        }
    }
}
