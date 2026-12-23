using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     MCP tools "Sensitive: clients and portal", pure core: names of the big buttons as an agent gives them, registry page
///     taken as it is before a change, machines and applications of an environment, parameters of a catalog operation, and
///     preview (its previewId) of a deployment. A typed value is never copied into a reply nor into the identifier of a preview.
/// </summary>
public static partial class InfraMcpRules
{
    /// <summary>Big buttons of a client's page, under a neutral name: the first one restarts the services of the client's application.</summary>
    public static IReadOnlyDictionary<string, ClientActionKind> ClientActions { get; } = new Dictionary<string, ClientActionKind>(StringComparer.Ordinal)
    {
        ["RelaunchServices"] = ClientActionKind.RelaunchApp,
        ["RelaunchVpn"] = ClientActionKind.RelaunchVpn,
        ["RestartAll"] = ClientActionKind.RestartAll,
        ["ShutdownAll"] = ClientActionKind.ShutdownAll,
        ["StopAll"] = ClientActionKind.StopAll,
        ["StartAll"] = ClientActionKind.StartAll
    };

    private static readonly JsonSerializerOptions _ClientJson = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    /// <summary>
    ///     Registry page taken as it is (including its read version: a page changed in the meantime is rejected by the service), before
    ///     setting on it only the fields given by the tool.
    /// </summary>
    public static ClientUpsertRequest ClientSheet(ClientDto current) =>
        JsonSerializer.Deserialize<ClientUpsertRequest>(JsonSerializer.SerializeToUtf8Bytes(current, _ClientJson), _ClientJson)!;

    /// <summary>Parameters of a catalog operation (JSON list); null and the reason if the list is unreadable.</summary>
    public static IReadOnlyList<ClientOperationParameter>? ClientParameters(string? json, out string? problem)
    {
        problem = null;
        if (string.IsNullOrWhiteSpace(json))
            return [];
        try
        {
            return JsonSerializer.Deserialize<List<ClientOperationParameter>>(json, _ClientJson) ?? [];
        }
        catch (JsonException)
        {
            problem = Messages.Mcp_SClients_BadParameters;
            return null;
        }
    }

    /// <summary>Machines of an environment, one per entry "role/type/system/size" (Application/Vm/Debian13/M); null and the reason otherwise.</summary>
    public static IReadOnlyList<ClientMachineRequest>? ClientMachines(IEnumerable<string>? entries, out string? problem)
    {
        problem = null;
        var machines = new List<ClientMachineRequest>();
        var number = 0;
        foreach (var entry in entries ?? [])
        {
            number++;
            var parts = (entry ?? "").Split('/', StringSplitOptions.TrimEntries);
            if (parts.Length != 4 || !Enum.TryParse<ClientMachineRole>(parts[0], true, out var role) || !Enum.TryParse<ClientMachineKind>(parts[1], true, out var kind)
                || !Enum.TryParse<ClientMachineSystem>(parts[2], true, out var system) || !Enum.TryParse<ClientMachineSize>(parts[3], true, out var size)
                || !Enum.IsDefined(role) || !Enum.IsDefined(kind) || !Enum.IsDefined(system) || !Enum.IsDefined(size))
            {
                problem = string.Format(C, Messages.Mcp_SClients_BadEntry, number, "Application/Vm/Debian13/M");
                return null;
            }

            machines.Add(new ClientMachineRequest { Role = role, Kind = kind, System = system, Size = size });
        }

        return machines;
    }

    /// <summary>
    ///     Applications of an environment: "machine:package number" per entry, their values "machine:number:name=value" apart (never
    ///     copied: a reason only quotes the number of the entry); null and the reason otherwise.
    /// </summary>
    public static IReadOnlyList<ClientAppChoice>? ClientApplications(IEnumerable<string>? applications, IEnumerable<string>? values, out string? problem)
    {
        problem = null;
        var choices = new List<(string Machine, long Package, Dictionary<string, string> Values)>();
        var number = 0;
        foreach (var entry in applications ?? [])
        {
            number++;
            var parts = (entry ?? "").Split(':', 2, StringSplitOptions.TrimEntries);
            if (parts.Length != 2 || parts[0].Length == 0 || !long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var package))
            {
                problem = string.Format(C, Messages.Mcp_SClients_BadEntry, number, "app1:12");
                return null;
            }

            choices.Add((parts[0], package, new Dictionary<string, string>(StringComparer.Ordinal)));
        }

        number = 0;
        foreach (var entry in values ?? [])
        {
            number++;
            var head = (entry ?? "").Split('=', 2);
            var key = head[0].Split(':', 3, StringSplitOptions.TrimEntries);
            var target = key.Length == 3 && long.TryParse(key[1], NumberStyles.None, CultureInfo.InvariantCulture, out var package)
                ? choices.FindIndex(c => string.Equals(c.Machine, key[0], StringComparison.Ordinal) && c.Package == package)
                : -1;
            if (head.Length != 2 || target < 0 || key[2].Length == 0)
            {
                problem = string.Format(C, Messages.Mcp_SClients_BadEntry, number, "app1:12:nom=valeur");
                return null;
            }

            choices[target].Values[key[2]] = head[1];
        }

        return [.. choices.Select(c => new ClientAppChoice { Machine = c.Machine, PackageId = c.Package, Values = c.Values })];
    }

    /// <summary>
    ///     Identifier of the preview of a deployment: the tool, the datacenter, the returned plan and the names of the typed values (never the values:
    ///     a secret value cannot be guessed from the identifier).
    /// </summary>
    public static string ClientPreviewId(string tool, string datacenter, string plan, IEnumerable<string> valueNames) =>
        McpPreviewRules.Id(tool, datacenter, [plan, .. valueNames.Select(n => "=" + n)], null, false);

    /// <summary>Preview of a deployment: nothing is done, the plan, then the previewId to give back (with the code to have typed, if there is one).</summary>
    public static string ClientPreview(string plan, string previewId, string? confirm, bool changed) =>
        (changed ? Messages.Mcp_SMasse_PreviewChanged + Environment.NewLine : "")
        + (confirm is { Length: > 0 }
            ? string.Format(C, Messages.Mcp_SMasse_PreviewIdConfirm, previewId, confirm)
            : string.Format(C, Messages.Mcp_SMasse_PreviewId, previewId))
        + Environment.NewLine + plan;
}
