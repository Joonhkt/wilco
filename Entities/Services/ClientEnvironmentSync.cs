using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Entities.Models;
using Entities.Validation;

namespace Entities.Services;

/// <summary>Merged variables of a Semaphore environment: the JSON to write and what changes ("client_name: "A" → "B"").</summary>
public sealed record ClientEnvironmentMerge(string Json, IReadOnlyList<string> Changes)
{
    public bool HasChanges => Changes.Count > 0;
}

/// <summary>A VM of a client's pool, as the Semaphore environment describes it: VMID, name, role, VLAN of its first network card.</summary>
public sealed record ClientEnvironmentVm(int VmId, string Name, IReadOnlyList<string> Tags, int? Vlan);

/// <summary>
///     Pure core for the application keeping a client's Semaphore environment up to date: company name and application version
///     merged into its extra variables (the other variables are left as is), variables of an environment created from the
///     registry (same form as those of the deployment wizard), role of a VM, VLAN of the client, target version of a successful update.
/// </summary>
public static class ClientEnvironmentSync
{
    /// <summary>Variable of the client's company name.</summary>
    public const string NameVariable = ClientOperationRules.NameVariable;

    // Compact JSON, accents as is: the way Semaphore keeps them.
    private static readonly JsonSerializerOptions _Compact = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>Has the company name or the version changed (what the client's environment carries)?</summary>
    public static bool Concerns(string nameBefore, string? versionBefore, string nameAfter, string? versionAfter) =>
        !string.Equals(nameBefore, nameAfter, StringComparison.Ordinal)
        || (!string.IsNullOrWhiteSpace(versionAfter) && !string.Equals(versionBefore, versionAfter, StringComparison.Ordinal));

    /// <summary>
    ///     Extra variables of the environment with <c>client_name</c> and the version variable up to date: a variable already there keeps its
    ///     place, a missing one is added at the end, all the others are left as is. An empty version does not erase the environment's one.
    ///     Unreadable variables (not a JSON object): <see cref="JsonException" /> or <see cref="InvalidOperationException" />.
    /// </summary>
    /// <param name="currentJson">Current extra variables (<c>json</c> field of the environment).</param>
    /// <param name="name">Company name of the record.</param>
    /// <param name="version">Version of the record (null or empty: not written).</param>
    /// <param name="versionVariable">Version variable (setting); empty: the default one.</param>
    public static ClientEnvironmentMerge Merge(string? currentJson, string? name, string? version, string? versionVariable = null)
    {
        var vars = string.IsNullOrWhiteSpace(currentJson)
            ? new JsonObject()
            : JsonNode.Parse(currentJson) as JsonObject ?? throw new InvalidOperationException("Variables Semaphore : objet JSON attendu.");
        var changes = new List<string>();
        // Company name kept from before the validation, with a Jinja template marker: not written (the sync of the rest continues).
        if (ClientOperationRules.TemplateMarker(name) is null)
            Set(vars, NameVariable, name, changes);
        Set(vars, string.IsNullOrWhiteSpace(versionVariable) ? ClientRules.DefaultVersionVariable : versionVariable, version, changes);
        return new ClientEnvironmentMerge(vars.ToJsonString(_Compact), changes);
    }

    /// <summary>
    ///     Variables of an environment created from the registry for a client that has none: code, company name, pool, application version
    ///     (if the record has one), VLAN, VMs of the pool (VMID, name, role), datacenter; the same form as those of the deployment wizard.
    /// </summary>
    public static string NewEnvironmentVariables(ClientDto client, IEnumerable<ClientEnvironmentVm> vms, string? datacenter, string? versionVariable = null,
        string? applicationTag = null)
    {
        var list = vms.OrderBy(v => v.VmId).ToList();
        // Company name kept from before the validation, with a template marker: the code instead.
        var name = ClientOperationRules.TemplateMarker(client.Name) is null ? client.Name : client.Code;
        var json = new JsonObject { [ClientRules.CodeVariable] = client.Code, [NameVariable] = name, ["pool"] = client.Pool };
        if (!string.IsNullOrWhiteSpace(client.AppVersion))
            json[string.IsNullOrWhiteSpace(versionVariable) ? ClientRules.DefaultVersionVariable : versionVariable] = client.AppVersion;
        if (Vlan(list.Select(v => v.Vlan)) is { } vlan)
            json["vlan"] = vlan;
        json["vms"] = new JsonArray([
            .. list.Select(vm =>
            {
                var item = new JsonObject { ["vmid"] = vm.VmId, ["name"] = vm.Name };
                if (RoleOf(vm.Name, client.Code, vm.Tags, applicationTag) is { } role)
                    item["role"] = role;
                return (JsonNode)item;
            })
        ]);
        if (!string.IsNullOrWhiteSpace(datacenter))
            json["datacenter"] = datacenter;
        return json.ToJsonString(_Compact);
    }

    /// <summary>
    ///     Role of a VM for the Semaphore environment (like the roles of the deployment rules: "app", "db", "web"): the word that follows
    ///     the code in its name ("acme-db-01" → "db"), otherwise its tag (application → app, mariadb or postgresql → db, web); null otherwise.
    /// </summary>
    public static string? RoleOf(string name, string code, IEnumerable<string> tags, string? applicationTag = null)
    {
        var prefix = code + "-";
        if (name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            var word = new string([.. name[prefix.Length..].TakeWhile(char.IsLetterOrDigit)]).ToLowerInvariant();
            if (word.Length is > 0 and <= 20 && !word.All(char.IsDigit))
                return word;
        }

        return ClientRules.RoleOf(tags, applicationTag) switch
        {
            ClientRules.ApplicationRole => "app",
            "MariaDB" or "PostgreSQL" => "db",
            ClientRules.WebRole => "web",
            _ => null
        };
    }

    /// <summary>VLAN of the client: that of the first network card of most of its VMs (on a tie, the lowest); null without a VLAN.</summary>
    public static int? Vlan(IEnumerable<int?> vmVlans) =>
        vmVlans.OfType<int>().GroupBy(v => v).OrderByDescending(g => g.Count()).ThenBy(g => g.Key).Select(g => (int?)g.Key).FirstOrDefault();

    /// <summary>
    ///     Target version of a successful update: the value of the parameter <paramref name="variable" /> (setting "Target version variable
    ///     for updates") kept with the launch, if it is a valid version for a record; null otherwise.
    /// </summary>
    /// <param name="values">Parameters kept from the launch.</param>
    /// <param name="parameters">Parameters of the operation in the catalog (null if it is no longer there).</param>
    /// <param name="variable">Name of the target version variable.</param>
    public static string? TargetVersion(IReadOnlyList<ClientRunValue> values, IReadOnlyList<ClientOperationParameter>? parameters, string? variable)
    {
        if (string.IsNullOrWhiteSpace(variable))
            return null;
        var raw = ClientOperationRules.RawValues(parameters, values);
        var version = raw.FirstOrDefault(v => string.Equals(v.Key, variable.Trim(), StringComparison.OrdinalIgnoreCase)).Value?.Trim();
        return string.IsNullOrEmpty(version) || ClientValidator.Version(version) is not null ? null : version;
    }

    private static void Set(JsonObject vars, string key, string? value, List<string> changes)
    {
        if (string.IsNullOrWhiteSpace(value))
            return;
        var current = vars[key] is JsonValue node && node.TryGetValue<string>(out var text) ? text : vars[key]?.ToJsonString();
        if (string.Equals(current, value, StringComparison.Ordinal))
            return;
        vars[key] = value;
        changes.Add(current is null ? $"{key} = « {value} »" : $"{key} : « {current} » → « {value} »");
    }
}
