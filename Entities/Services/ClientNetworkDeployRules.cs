using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Validation;

namespace Entities.Services;

/// <summary>
///     What is already taken: client numbers of the detected clients and of the records (and their name, empty when the caller does not have
///     the right to see it), VNets and pools of the target datacenter, registry records.
/// </summary>
public sealed record ClientNetworkTaken(
    IReadOnlyDictionary<int, string> Ccs,
    IReadOnlyCollection<string> Vnets,
    IReadOnlyCollection<string> Pools,
    IReadOnlyList<ClientDto> Registry,
    IReadOnlyCollection<string>? HiddenCodes = null);

/// <summary>
///     Network of a client deployed by OpenTofu (pure core, tested): client number, the VLAN, VNet and range of each of its 3 zones
///     (<see cref="ClientNetworkPlan" />, set in Settings › Clients), pool and Terrakube workspace <c>cl-NN</c>;
///     collisions; variables passed to the module (values only, never code); reading of the OpenTofu plan, where any plan that
///     destroys or replaces a resource is refused.
/// </summary>
public static partial class ClientNetworkDeployRules
{
    public static string Pool(int cc) => string.Create(CultureInfo.InvariantCulture, $"cl-{cc:00}");

    public static string Workspace(int cc) => Pool(cc);

    public static string ConfirmCode(string code, int cc) => string.Create(CultureInfo.InvariantCulture, $"{code}-{cc:00}");

    /// <summary>VLANs of the client's 3 zones: number, VNet, range, gateway, name and suffix (key of the zone in the variables).</summary>
    public static IReadOnlyList<ClientNetworkDeployVlanDto> Vlans(ClientNetworkPlan network, int cc)
    {
        ArgumentNullException.ThrowIfNull(network);
        return
        [
            .. ClientEnvironmentRules.Roles.Select(role => new ClientNetworkDeployVlanDto(network.Tag(cc, role), role, network.Vnet(cc, role),
                network.Cidr(cc, role), network.Gateway(cc, role), network.Zone(role).Name, network.Zone(role).Suffix))
        ];
    }

    /// <summary>
    ///     Client numbers taken, with the name of their client: the first owner keeps the number, but its name stays empty (just "already taken")
    ///     when the caller's rights cover neither deployment on its datacenter nor access to its record.
    /// </summary>
    public static IReadOnlyDictionary<int, string> TakenCcs(IEnumerable<(int Cc, string Name, string DatacenterId, string? ClientCode)> owners,
        IReadOnlyCollection<AccessGrant> grants)
    {
        ArgumentNullException.ThrowIfNull(owners);
        ArgumentNullException.ThrowIfNull(grants);
        var ccs = new Dictionary<int, string>();
        foreach (var (cc, name, datacenterId, code) in owners)
        {
            var visible = AccessRules.Allows(grants, Capabilities.ClientsDeploy, ScopeType.Datacenter, datacenterId, datacenterId)
                          || (code is not null && AccessRules.Allows(grants, Capabilities.ClientsAccess, ScopeType.Client, code, datacenterId));
            ccs.TryAdd(cc, visible ? name : "");
        }

        return ccs;
    }

    /// <summary>Codes of the registry records whose name stays hidden from the caller (same rights as <see cref="TakenCcs" />).</summary>
    public static IReadOnlyCollection<string> HiddenCodes(IEnumerable<ClientDto> registry, IReadOnlyCollection<AccessGrant> grants)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(grants);
        return
        [
            .. registry.Where(c => !AccessRules.Allows(grants, Capabilities.ClientsDeploy, ScopeType.Datacenter, c.DatacenterId, c.DatacenterId)
                                   && !AccessRules.Allows(grants, Capabilities.ClientsAccess, ScopeType.Client, c.Code, c.DatacenterId)).Select(c => c.Code)
        ];
    }

    /// <summary>Input: valid client code, company name, client number from 0 to 99; null if all is well.</summary>
    public static string? Validate(string code, string name, int cc) =>
        cc is < 0 or > ClientEnvironmentRules.MaxCc
            ? Messages.ClientNetwork_Validation_Cc
            : ClientValidator.Code(code) ?? ClientValidator.Name(name);

    /// <summary>
    ///     What will be created and the collisions (client number taken by a detected client or a record, VNet or pool already in Proxmox, code
    ///     in the registry).
    /// </summary>
    public static ClientNetworkDeployPlanDto Plan(ClientNetworkPlan network, DatacenterRef datacenter, string code, string name, int cc, int? nextFree,
        ClientNetworkTaken taken)
    {
        ArgumentNullException.ThrowIfNull(datacenter);
        ArgumentNullException.ThrowIfNull(taken);
        var vlans = Vlans(network, cc);
        var pool = Pool(cc);
        var collisions = new List<string>();
        var number = cc.ToString("00", CultureInfo.InvariantCulture);
        if (taken.Ccs.TryGetValue(cc, out var by))
            collisions.Add(string.IsNullOrEmpty(by) ? F(Messages.ClientNetwork_Collision_CcUnnamed, number) : F(Messages.ClientNetwork_Collision_Cc, number, by));
        collisions.AddRange(vlans.Where(v => taken.Vnets.Contains(v.Vnet, StringComparer.OrdinalIgnoreCase))
            .Select(v => F(Messages.ClientNetwork_Collision_Vnet, v.Vnet, datacenter.Name)));
        if (taken.Pools.Contains(pool, StringComparer.OrdinalIgnoreCase))
            collisions.Add(F(Messages.ClientNetwork_Collision_Pool, pool, datacenter.Name));
        if (taken.Registry.FirstOrDefault(c => string.Equals(c.Code, code, StringComparison.OrdinalIgnoreCase)) is { } known)
            collisions.Add(taken.HiddenCodes?.Contains(known.Code, StringComparer.OrdinalIgnoreCase) == true
                ? F(Messages.ClientNetwork_Collision_CodeUnnamed, code)
                : F(Messages.ClientTakeOver_Error_Known, code, known.Name));
        return new ClientNetworkDeployPlanDto
        {
            Datacenter = datacenter, Code = code, Name = name, Cc = cc, NextFreeCc = nextFree, Pool = pool, Workspace = Workspace(cc), Vlans = vlans,
            Collisions = [.. collisions.Distinct(StringComparer.Ordinal)], ConfirmCode = ConfirmCode(code, cc)
        };
    }

    /// <summary>
    ///     Variables of the "client network" module (values only): number, code, name, pool, SDN zone, workspace and the VLANs
    ///     of the 3 zones, stored under the suffix of their zone (<c>vnet_name</c>, <c>vlan_id</c>, <c>subnet</c>, <c>gateway</c>), plus the alias
    ///     (client code), and the machines (<see cref="ClientMachineRules.Variables" />, empty for the network alone). The chosen (and
    ///     armed) datacenter is an explicit variable of the run (<c>target</c>: id, name, protection, API address): the module binds its provider
    ///     to it, never just to the template's provider (a global template shared by the Lab and production).
    /// </summary>
    public static JsonObject Variables(ClientNetworkDeployPlanDto plan, string zone, ClientNetworkPlan network, string? apiUrl = null)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var vlans = new JsonObject();
        foreach (var v in plan.Vlans)
            vlans[v.Suffix] = new JsonObject { ["vnet_name"] = v.Vnet, ["vlan_id"] = v.Tag, ["subnet"] = v.Cidr, ["gateway"] = v.Gateway, ["alias"] = plan.Code };
        return new JsonObject
        {
            ["client_cc"] = plan.Cc, ["client_code"] = plan.Code, ["client_name"] = plan.Name, ["pool"] = plan.Pool, ["sdn_zone"] = zone,
            ["terrakube_workspace"] = plan.Workspace, ["vlans"] = vlans, ["machines"] = ClientMachineRules.Variables(network, plan.Cc, plan.Machines),
            ["target"] = new JsonObject
            {
                ["datacenter_id"] = plan.Datacenter.Id, ["datacenter_name"] = plan.Datacenter.Name, ["protection"] = plan.Datacenter.Protection.ToString(),
                ["proxmox_endpoint"] = apiUrl
            }
        };
    }

    /// <summary>
    ///     Summary of a plan read from the OpenTofu output (ANSI colors removed): the line "Plan: N to add, M to change, K to destroy."
    ///     (or "No changes.") and the lines "# adresse will be created / updated in-place / must be replaced / will be destroyed". Null:
    ///     no summary found (unreadable plan: never applied).
    /// </summary>
    public static OpenTofuPlanSummary? ParsePlan(IEnumerable<string> output)
    {
        ArgumentNullException.ThrowIfNull(output);
        var lines = new List<OpenTofuPlanLine>();
        (int Add, int Change, int Destroy)? counts = null;
        foreach (var raw in output.SelectMany(o => o.Split('\n')))
        {
            var line = AnsiRegex().Replace(raw, "").Trim();
            if (ChangeRegex().Match(line) is { Success: true } change)
            {
                lines.Add(new OpenTofuPlanLine(change.Groups["address"].Value, change.Groups["what"].Value switch
                {
                    "will be created" => OpenTofuChange.Create,
                    "will be updated in-place" => OpenTofuChange.Update,
                    "will be destroyed" => OpenTofuChange.Destroy,
                    _ => OpenTofuChange.Replace
                }));
            }
            else if (SummaryRegex().Match(line) is { Success: true } summary)
            {
                counts = (Count(summary, "add"), Count(summary, "change"), Count(summary, "destroy"));
            }
            else if (line.StartsWith("No changes.", StringComparison.Ordinal))
            {
                counts ??= (0, 0, 0);
            }
        }

        return counts is { } c ? new OpenTofuPlanSummary(c.Add, c.Change, c.Destroy, lines) : null;
    }

    /// <summary>Reason for refusing a plan that destroys or replaces at least one resource (addresses quoted), otherwise null.</summary>
    public static string? Refusal(OpenTofuPlanSummary plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var gone = plan.Lines.Where(l => l.Change is OpenTofuChange.Destroy or OpenTofuChange.Replace).Select(l => l.Address).ToList();
        if (plan.Destroy == 0 && gone.Count == 0)
            return null;
        return F(Messages.ClientNetwork_Plan_Refused, Math.Max(plan.Destroy, gone.Count), ObjectList.Block(gone.Count == 0 ? "?" : ObjectList.Lines(gone)));
    }

    /// <summary>"to create: 7 · modified: 0 · destroyed: 0".</summary>
    public static string Summary(OpenTofuPlanSummary plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        return F(Messages.ClientNetwork_Plan_Summary, plan.Add, plan.Change, plan.Destroy);
    }

    private static int Count(Match match, string group) =>
        match.Groups[group].Success ? int.Parse(match.Groups[group].Value, CultureInfo.InvariantCulture) : 0;

    private static string F(string format, params object?[] args) => string.Format(CultureInfo.CurrentCulture, format, args);

    [GeneratedRegex(@"\x1B\[[0-9;]*[A-Za-z]", RegexOptions.CultureInvariant)]
    private static partial Regex AnsiRegex();

    [GeneratedRegex(@"^#\s+(?<address>\S+)\s+(?<what>will be created|will be updated in-place|must be replaced|will be destroyed)", RegexOptions.CultureInvariant)]
    private static partial Regex ChangeRegex();

    [GeneratedRegex(@"^Plan:\s+(?:\d+ to import,\s+)?(?<add>\d+) to add,\s+(?<change>\d+) to change,\s+(?<destroy>\d+) to destroy", RegexOptions.CultureInvariant)]
    private static partial Regex SummaryRegex();
}
