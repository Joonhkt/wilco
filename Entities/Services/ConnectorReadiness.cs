using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Entities.Models;

namespace Entities.Services;

/// <summary>
///     Names the application expects in Semaphore, read from the settings: templates of the checks and of the operator view, start of the name
///     of the update templates, model and deployment rules environments. An empty name is not expected.
/// </summary>
/// <param name="Templates">Templates named by a setting (name, or number).</param>
/// <param name="UpdatePrefix">Start of the name of the update templates ("Update").</param>
/// <param name="ModelEnvironment">Model environment (".reference").</param>
/// <param name="DeployEnvironment">Deployment rules environment (".regles").</param>
public sealed record SemaphoreExpectations(IReadOnlyList<string> Templates, string UpdatePrefix, string ModelEnvironment, string DeployEnvironment);

/// <summary>
///     Pure core of the setup wizards (Integrations page): what the application expects from Semaphore (templates, start of the name of
///     updates, environments, variables of the deployment rules), from Uptime Kuma (tags, certificate expiry), registry clients
///     recognized in Guacamole and Uptime Kuma, declared client datacenters.
/// </summary>
public static class ConnectorReadiness
{
    /// <summary>Variables without which the deployment rules cannot be read (<see cref="ClientDeployPlanner.Parse" />).</summary>
    public static IReadOnlyList<string> RequiredDeployVariables { get; } = ["vmid_base", "vmid_step", "vm_name", "roles"];

    /// <summary>Optional variables of the deployment rules (default value or mere information).</summary>
    public static IReadOnlyList<string> OptionalDeployVariables { get; } = ["pool", "vlan_base", "storage", "datacenter"];

    /// <summary>
    ///     Template designated by a setting: its number, or its name (spaces ignored, case-insensitive); null if absent or
    ///     not set. Same rule as the client checks.
    /// </summary>
    public static SemaphoreTemplateDto? FindTemplate(IEnumerable<SemaphoreTemplateDto> templates, string? wanted)
    {
        var name = (wanted ?? "").Trim();
        if (name.Length == 0)
            return null;
        return int.TryParse(name, NumberStyles.None, CultureInfo.InvariantCulture, out var id)
            ? templates.FirstOrDefault(t => t.Id == id)
            : templates.FirstOrDefault(t => string.Equals(t.Name.Trim(), name, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Environment with this name (spaces ignored, case-insensitive), or null.</summary>
    public static SemaphoreEnvironmentDto? FindEnvironment(IEnumerable<SemaphoreEnvironmentDto> environments, string? name) =>
        string.IsNullOrWhiteSpace(name)
            ? null
            : environments.FirstOrDefault(e => string.Equals(e.Name.Trim(), name.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>
    ///     Semaphore badges for the project read: each expected template, the start of the name of updates (at least one template
    ///     carries it), the model and deployment rules environments, then the variables of these rules. An empty name is not checked.
    /// </summary>
    public static IReadOnlyList<ReadinessCheckDto> Semaphore(IReadOnlyCollection<SemaphoreTemplateDto> templates,
        IReadOnlyCollection<SemaphoreEnvironmentDto> environments, SemaphoreExpectations expected)
    {
        var checks = new List<ReadinessCheckDto>();
        foreach (var wanted in expected.Templates.Select(t => t.Trim()).Where(t => t.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase))
            checks.Add(new ReadinessCheckDto(ReadinessKind.Template, wanted, State(FindTemplate(templates, wanted) is not null)));

        var prefix = expected.UpdatePrefix.Trim();
        if (prefix.Length > 0)
            checks.Add(new ReadinessCheckDto(ReadinessKind.UpdatePrefix, prefix,
                State(templates.Any(t => t.Name.Trim().StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))));

        if (!string.IsNullOrWhiteSpace(expected.ModelEnvironment))
            checks.Add(new ReadinessCheckDto(ReadinessKind.Environment, expected.ModelEnvironment.Trim(),
                State(FindEnvironment(environments, expected.ModelEnvironment) is not null)));

        if (!string.IsNullOrWhiteSpace(expected.DeployEnvironment))
        {
            var deploy = FindEnvironment(environments, expected.DeployEnvironment);
            checks.Add(new ReadinessCheckDto(ReadinessKind.Environment, expected.DeployEnvironment.Trim(), State(deploy is not null)));
            if (deploy is not null)
                checks.AddRange(DeployVariables(deploy.ExtraVarsJson));
        }

        return checks;
    }

    /// <summary>
    ///     Variables of the deployment rules: mandatory (absent: to fix), "template_&lt;role&gt;" of each role and optional
    ///     (absent: information). An empty variable (empty text, empty list) counts as absent. A variable that
    ///     <see cref="ClientDeployPlanner.Parse" /> refuses (out of bounds, pattern without "{role}", duplicate roles…) is to fix, with the
    ///     reason on hover: the wizard never calls good what the deployment refuses.
    /// </summary>
    public static IReadOnlyList<ReadinessCheckDto> DeployVariables(string? json)
    {
        var vars = Parse(json);
        var problems = ClientDeployPlanner.Problems(json);
        var roles = vars?["roles"] is JsonArray array
            ? array.Select(n => n is JsonValue v && v.TryGetValue<string>(out var s) ? s.Trim() : null).OfType<string>().Where(s => s.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList()
            : [];
        return
        [
            .. RequiredDeployVariables.Select(name => Check(name, required: true)),
            .. roles.Select(role => "template_" + role).Concat(OptionalDeployVariables).Select(name => Check(name, required: false))
        ];

        ReadinessCheckDto Check(string name, bool required)
        {
            var problem = problems.FirstOrDefault(p => p.Variable == name).Problem;
            var present = Present(vars, name);
            var state = problem is not null || (required && !present) ? ReadinessState.ToFix : present ? ReadinessState.Ok : ReadinessState.Info;
            return new ReadinessCheckDto(ReadinessKind.Variable, name, state, problem);
        }
    }

    /// <summary>Registry clients to which at least one Guacamole connection belongs (<see cref="ClientRules.GuacamoleConnections" />).</summary>
    public static int ClientsWithConnections(IReadOnlyCollection<GuacamoleConnectionDto> connections, IEnumerable<ClientDto> clients)
    {
        var list = clients.ToList();
        var codes = list.Select(c => c.Code).ToList();
        return list.Count(c => ClientRules.GuacamoleConnections(connections, c, codes).Count > 0);
    }

    /// <summary>Registry clients to which at least one Uptime Kuma monitor belongs (<see cref="ClientRules.Monitors" />, client tag included).</summary>
    public static int ClientsWithMonitors(IReadOnlyCollection<UptimeMonitorDto> monitors, IEnumerable<ClientDto> clients, string? tagName)
    {
        var list = clients.ToList();
        var codes = list.Select(c => c.Code).ToList();
        return list.Count(c => ClientRules.Monitors(monitors, c, tagName, codes).Count > 0);
    }

    /// <summary>
    ///     Uptime Kuma badges: tags, then certificate expiry published (at least one monitor gives it). Tags: none
    ///     displayed (to fix, empty name); client tag set, carried by at least one monitor (found) or by none (to fix,
    ///     its name); without a client tag set: information (displayed or not). Without any monitor read: nothing to judge.
    /// </summary>
    public static IReadOnlyList<ReadinessCheckDto> UptimeKuma(IReadOnlyCollection<UptimeMonitorDto> monitors, string? tagName)
    {
        if (monitors.Count == 0)
            return [];
        var tag = (tagName ?? "").Trim();
        var tagsShown = monitors.Any(m => m.Tags.Count > 0);
        return
        [
            tag.Length == 0 ? new ReadinessCheckDto(ReadinessKind.Tags, "", tagsShown ? ReadinessState.Ok : ReadinessState.Info)
            : !tagsShown ? new ReadinessCheckDto(ReadinessKind.Tags, "", ReadinessState.ToFix)
            : new ReadinessCheckDto(ReadinessKind.Tags, tag,
                State(monitors.Any(m => m.Tags.Any(t => string.Equals(t.Name.Trim(), tag, StringComparison.OrdinalIgnoreCase))))),
            new ReadinessCheckDto(ReadinessKind.Certificates, "", State(monitors.Any(m => m.CertExpiryDays is not null || m.CertValid is not null)))
        ];
    }

    /// <summary>Recognized clients: all (found), some (information), none while there are some (to fix).</summary>
    public static ReadinessState Matched(int matched, int total) =>
        total == 0 || matched >= total ? ReadinessState.Ok : matched > 0 ? ReadinessState.Info : ReadinessState.ToFix;

    /// <summary>Names of the "Client datacenters" setting that designate no declared datacenter (case-insensitive).</summary>
    public static IReadOnlyList<string> UnknownDatacenters(string? setting, IEnumerable<string> datacenterNames)
    {
        var known = datacenterNames.Select(n => n.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return [.. ClientRules.ClientDatacenters(setting).Where(n => !known.Contains(n))];
    }

    /// <summary>Number of badges to fix.</summary>
    public static int ToFix(IEnumerable<ReadinessCheckDto> checks) => checks.Count(c => c.State == ReadinessState.ToFix);

    private static ReadinessState State(bool found) => found ? ReadinessState.Ok : ReadinessState.ToFix;

    private static JsonObject? Parse(string? json)
    {
        try
        {
            return string.IsNullOrWhiteSpace(json) ? null : JsonNode.Parse(json) as JsonObject;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static bool Present(JsonObject? vars, string name) => vars?[name] switch
    {
        null => false,
        JsonArray list => list.Count > 0,
        JsonValue value when value.TryGetValue<string>(out var text) => !string.IsNullOrWhiteSpace(text),
        _ => true
    };
}
