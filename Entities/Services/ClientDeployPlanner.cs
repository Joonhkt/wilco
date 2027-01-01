using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Entities.Models;
using Entities.Resources;
using static Entities.Localization.Text;

namespace Entities.Services;

/// <summary>What the deployment wizard compares with the computed values: VMs and pools of the datacenter, registry, Semaphore environments.</summary>
/// <param name="Guests">VMs (and templates) of the datacenter: VMID and name.</param>
/// <param name="Pools">Pools of the datacenter.</param>
/// <param name="Registry">Registry records (all datacenters).</param>
/// <param name="Environments">Environments of the clients' Semaphore project (including variables: "vlan" of each client).</param>
public sealed record ClientDeployInventory(
    IReadOnlyCollection<(int VmId, string Name)> Guests,
    IReadOnlyCollection<string> Pools,
    IReadOnlyCollection<ClientDto> Registry,
    IReadOnlyCollection<SemaphoreEnvironmentDto> Environments);

/// <summary>
///     Pure core of the client deployment wizard: reading of the rules from the Semaphore environment ".regles" (base and step of the
///     VMIDs, VM name pattern, roles, pool, VLAN, templates, storage, datacenter), computation of the values for a new client (first
///     free VMID range, VLAN of the same rank, names, pool), detection of collisions (code in the registry, pool, VMID, VM name, Semaphore
///     environment, VLAN), variables of the client's Semaphore environment.
/// </summary>
public static partial class ClientDeployPlanner
{
    /// <summary>Maximum number of VMID ranges tried.</summary>
    public const int MaxSlots = 1000;

    /// <summary>Plus grand VLAN permis.</summary>
    public const int MaxVlan = 4094;

    /// <summary>Highest VMID allowed by Proxmox.</summary>
    public const int MaxVmId = 999_999_999;

    /// <summary>Reads the rules; the problems (missing variable, pattern without "{code}"…) are returned, and the rules are null if there are any.</summary>
    public static (ClientDeployRules? Rules, IReadOnlyList<string> Problems) Parse(string? json)
    {
        var (vars, problems) = Read(json);
        if (vars is null || problems.Count > 0)
            return (null, [.. problems.Select(p => p.Problem)]);

        var roles = Roles(vars);
        var templates = roles.Select(r => (Role: r, Template: Text(vars, "template_" + r))).Where(x => x.Template is not null)
            .ToDictionary(x => x.Role, x => x.Template!, StringComparer.Ordinal);
        return (new ClientDeployRules
        {
            VmIdBase = Number(vars, "vmid_base")!.Value, VmIdStep = Number(vars, "vmid_step")!.Value, VmNamePattern = Text(vars, "vm_name")!, Roles = roles,
            PoolPattern = Text(vars, "pool") ?? "{code}", VlanBase = Number(vars, "vlan_base"), Storage = Text(vars, "storage"),
            Datacenter = Text(vars, "datacenter"), Templates = templates
        }, []);
    }

    /// <summary>
    ///     Problems in the rules (those of <see cref="Parse" />), each one with the variable at fault (empty: variables unreadable); empty if they
    ///     can be read. Used by the badges of the Semaphore wizard.
    /// </summary>
    public static IReadOnlyList<(string Variable, string Problem)> Problems(string? json) => Read(json).Problems;

    private static (JsonObject? Vars, List<(string Variable, string Problem)> Problems) Read(string? json)
    {
        JsonObject? vars;
        try
        {
            vars = string.IsNullOrWhiteSpace(json) ? null : JsonNode.Parse(json) as JsonObject;
        }
        catch (JsonException)
        {
            vars = null;
        }

        if (vars is null)
            return (null, [("", Messages.ClientDeploy_Rules_Unreadable)]);

        var problems = new List<(string Variable, string Problem)>();
        var vmidBase = Number(vars, "vmid_base");
        var vmidStep = Number(vars, "vmid_step");
        var pattern = Text(vars, "vm_name");
        var roles = Roles(vars);
        var pool = Text(vars, "pool") ?? "{code}";
        var vlanBase = Number(vars, "vlan_base");

        // The VMs of the first range must all fit under Proxmox's highest VMID.
        if (vmidBase is not (>= 100 and <= MaxVmId) || vmidBase + Math.Max(0, roles.Count - 1) > MaxVmId)
            problems.Add(("vmid_base", F(Messages.ClientDeploy_Rules_Missing, "vmid_base")));
        if (vmidStep is not (>= 1 and <= 100_000))
            problems.Add(("vmid_step", F(Messages.ClientDeploy_Rules_Missing, "vmid_step")));
        if (string.IsNullOrWhiteSpace(pattern) || !pattern.Contains("{code}", StringComparison.Ordinal) || !pattern.Contains("{role}", StringComparison.Ordinal))
            problems.Add(("vm_name", Messages.ClientDeploy_Rules_VmName));
        if (roles.Count == 0 || roles.Distinct(StringComparer.OrdinalIgnoreCase).Count() != roles.Count || roles.Any(r => !RoleRegex().IsMatch(r)))
            problems.Add(("roles", Messages.ClientDeploy_Rules_Roles));
        if (!pool.Contains("{code}", StringComparison.Ordinal))
            problems.Add(("pool", Messages.ClientDeploy_Rules_Pool));
        if (vmidStep is { } step && roles.Count > step)
            problems.Add(("vmid_step", F(Messages.ClientDeploy_Rules_Step, step, roles.Count)));
        if (vlanBase is < 1 or > 4094)
            problems.Add(("vlan_base", F(Messages.ClientDeploy_Rules_Missing, "vlan_base")));
        return (vars, problems);
    }

    private static List<string> Roles(JsonObject vars) => vars["roles"] is JsonArray array
        ? array.Select(n => n is JsonValue v && v.TryGetValue<string>(out var s) ? s.Trim() : null).OfType<string>().Where(s => s.Length > 0).ToList()
        : [];

    /// <summary>Replaces "{code}" and "{role}" in a pattern.</summary>
    public static string Expand(string pattern, string code, string? role = null) =>
        pattern.Replace("{code}", code, StringComparison.Ordinal).Replace("{role}", role ?? "", StringComparison.Ordinal);

    /// <summary>
    ///     Computed values of a new client and collisions: the first VMID range (base + rank × step, one VMID per role) that is entirely
    ///     free in the datacenter and whose VLAN (base + rank) is not given to any other client; VM and pool names from the patterns;
    ///     then everything already taken (code in the registry, pool, VMID, VM name, Semaphore environment of the same name, VLAN).
    /// </summary>
    /// <param name="rules">Rules read from ".regles".</param>
    /// <param name="code">Code of the new client.</param>
    /// <param name="name">Company name.</param>
    /// <param name="datacenter">Target client datacenter.</param>
    /// <param name="inventory">Existing VMs, pools, registry and environments.</param>
    /// <param name="parameters">Parameters of the deployment operation.</param>
    /// <param name="values">Parameters entered for the deployment operation (copied into the variables of the client's environment).</param>
    /// <param name="validated">Setting "Deployment rules validated".</param>
    public static ClientDeployPlanDto Plan(ClientDeployRules rules, string code, string name, DatacenterRef? datacenter, ClientDeployInventory inventory,
        IReadOnlyList<ClientOperationParameter> parameters, IReadOnlyDictionary<string, string?> values, bool validated)
    {
        code = code.Trim();
        name = name.Trim();
        // VMIDs taken: those of the datacenter's VMs, and those already reserved in the "vms" variables of the Semaphore environments (deployment
        // in progress, VMs not created yet).
        var usedIds = inventory.Guests.Select(g => g.VmId).Concat(ReservedVmIds(inventory.Environments, code)).ToHashSet();
        var usedVlans = inventory.Environments
            .Where(e => !string.Equals(e.Name.Trim(), code, StringComparison.OrdinalIgnoreCase))
            .Select(e => ClientRules.Variable(e.ExtraVarsJson, "vlan"))
            .Select(v => int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : (int?)null)
            .OfType<int>().ToHashSet();

        int? slot = null;
        var vlanExhausted = false;
        var vmidExhausted = false;
        for (var n = 0; n < MaxSlots; n++)
        {
            // A VMID goes up to 999,999,999: beyond that, no more ranges.
            if (VmId(rules, n, rules.Roles.Count - 1) > MaxVmId)
            {
                vmidExhausted = true;
                break;
            }

            // A VLAN goes from 1 to 4094: beyond that, no more ranges (invalid plan otherwise).
            if (rules.VlanBase is { } top && top + n > MaxVlan)
            {
                vlanExhausted = true;
                break;
            }

            var ids = Enumerable.Range(0, rules.Roles.Count).Select(i => VmId(rules, n, i));
            if (ids.Any(usedIds.Contains) || (rules.VlanBase is { } vlanBase && usedVlans.Contains(vlanBase + n)))
                continue;
            slot = n;
            break;
        }

        var collisions = new List<ClientCollisionDto>();
        var pool = Expand(rules.PoolPattern, code);
        var rank = slot ?? 0;
        var vms = rules.Roles.Select((role, i) => new ClientDeployVmDto(role, VmId(rules, rank, i), Expand(rules.VmNamePattern, code, role),
            rules.Templates.GetValueOrDefault(role))).ToList();
        int? vlan = rules.VlanBase is { } baseVlan ? baseVlan + rank : null;

        if (inventory.Registry.FirstOrDefault(c => string.Equals(c.Code, code, StringComparison.OrdinalIgnoreCase)) is { } known)
            collisions.Add(new ClientCollisionDto(ClientCollisionKind.Code, F(Messages.ClientDeploy_Collision_Code, code, known.Name)));
        if (inventory.Pools.Any(p => string.Equals(p, pool, StringComparison.OrdinalIgnoreCase)))
            collisions.Add(new ClientCollisionDto(ClientCollisionKind.Pool, F(Messages.ClientDeploy_Collision_Pool, pool, datacenter?.Name)));
        if (slot is null && vlanExhausted)
            collisions.Add(new ClientCollisionDto(ClientCollisionKind.Vlan, F(Messages.ClientDeploy_Collision_VlanMax, MaxVlan)));
        else if (slot is null && vmidExhausted)
            collisions.Add(new ClientCollisionDto(ClientCollisionKind.VmId, F(Messages.ClientDeploy_Collision_VmidMax, MaxVmId)));
        else if (slot is null)
            collisions.Add(new ClientCollisionDto(ClientCollisionKind.NoSlot, F(Messages.ClientDeploy_Collision_NoSlot, MaxSlots)));
        foreach (var vm in vms)
        {
            if (inventory.Guests.FirstOrDefault(g => string.Equals(g.Name, vm.Name, StringComparison.OrdinalIgnoreCase)) is { Name.Length: > 0 } same)
                collisions.Add(new ClientCollisionDto(ClientCollisionKind.VmName, F(Messages.ClientDeploy_Collision_VmName, vm.Name, same.VmId), vm.Name));
        }

        if (inventory.Environments.Any(e => string.Equals(e.Name.Trim(), code, StringComparison.OrdinalIgnoreCase)))
            collisions.Add(new ClientCollisionDto(ClientCollisionKind.Environment, F(Messages.ClientDeploy_Collision_Environment, code)));
        if (slot is not null && vlan is { } v && usedVlans.Contains(v))
            collisions.Add(new ClientCollisionDto(ClientCollisionKind.Vlan, F(Messages.ClientDeploy_Collision_Vlan, v)));

        return new ClientDeployPlanDto
        {
            Code = code, Name = name, Datacenter = datacenter, Pool = pool, Slot = rank, Vlan = vlan, Vms = vms,
            VariablesJson = Pretty(EnvironmentVariables(code, name, pool, vlan, vms, datacenter?.Name, parameters, values)), Collisions = collisions,
            RulesValidated = validated
        };
    }

    /// <summary>
    ///     Variables of the client's Semaphore environment (same form as those of existing clients): code, company name, pool, VLAN,
    ///     VMs (VMID, name, role), datacenter, then the parameters entered for the deployment (application version, size…).
    /// </summary>
    public static string EnvironmentVariables(string code, string name, string pool, int? vlan, IEnumerable<ClientDeployVmDto> vms, string? datacenter,
        IReadOnlyList<ClientOperationParameter> parameters, IReadOnlyDictionary<string, string?> values)
    {
        var json = JsonNode.Parse(ClientOperationRules.Variables(
            parameters.Where(p => p.Type != ClientParameterType.Secret), code, name, values))!.AsObject();
        json["pool"] = pool;
        if (vlan is { } v)
            json["vlan"] = v;
        json["vms"] = new JsonArray([.. vms.Select(vm => (JsonNode)new JsonObject { ["vmid"] = vm.VmId, ["name"] = vm.Name, ["role"] = vm.Role })]);
        if (!string.IsNullOrWhiteSpace(datacenter))
            json["datacenter"] = datacenter;
        return json.ToJsonString();
    }

    /// <summary>VMIDs reserved by the "vms" variables of the Semaphore environments, except the one of the target code.</summary>
    public static IReadOnlyCollection<int> ReservedVmIds(IEnumerable<SemaphoreEnvironmentDto> environments, string code)
    {
        ArgumentNullException.ThrowIfNull(environments);
        var ids = new HashSet<int>();
        foreach (var environment in environments.Where(e => !string.Equals(e.Name.Trim(), code.Trim(), StringComparison.OrdinalIgnoreCase)))
        {
            try
            {
                ids.UnionWith(VmIds(environment));
            }
            catch (JsonException)
            {
                // Unreadable variables reserve nothing.
            }
        }

        return ids;
    }

    /// <summary>
    ///     VMIDs that the environment of a client sends to its template, and that a machine outside its pool uses now: chosen at the first
    ///     deployment, they may have been taken since. Unreadable variables: <see cref="JsonException" />, nobody can tell.
    /// </summary>
    public static IReadOnlyList<int> TakenVmIds(SemaphoreEnvironmentDto environment, string pool, IEnumerable<GuestSummary> guests)
    {
        ArgumentNullException.ThrowIfNull(environment);
        ArgumentNullException.ThrowIfNull(pool);
        var others = guests.Where(g => !string.Equals((g.Pool ?? "").Trim(), pool.Trim(), StringComparison.OrdinalIgnoreCase)).Select(g => g.VmId).ToHashSet();
        return [.. VmIds(environment).Where(others.Contains)];
    }

    private static List<int> VmIds(SemaphoreEnvironmentDto environment)
    {
        var root = string.IsNullOrWhiteSpace(environment.ExtraVarsJson) ? null : JsonNode.Parse(environment.ExtraVarsJson);
        return root is JsonObject vars && vars["vms"] is JsonArray vms ? [.. vms.OfType<JsonObject>().Select(vm => Number(vm, "vmid")).OfType<int>()] : [];
    }

    private static int VmId(ClientDeployRules rules, int slot, int index) => rules.VmIdBase + slot * rules.VmIdStep + index;

    private static readonly JsonSerializerOptions _Pretty = new() { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>Formatted JSON (indented, readable accents).</summary>
    public static string Pretty(string json) => JsonNode.Parse(json)!.ToJsonString(_Pretty);

    private static string? Text(JsonObject vars, string name) => vars[name] is JsonValue value && value.TryGetValue<string>(out var text) && text.Trim().Length > 0
        ? text.Trim()
        : null;

    private static int? Number(JsonObject vars, string name) => vars[name] switch
    {
        JsonValue value when value.TryGetValue<int>(out var number) => number,
        JsonValue value when value.TryGetValue<string>(out var text) && int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) => parsed,
        _ => null
    };

    [GeneratedRegex("^[a-z0-9_-]{1,20}$", RegexOptions.CultureInvariant)]
    private static partial Regex RoleRegex();
}
