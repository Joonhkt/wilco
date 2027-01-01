using System.Text.Json;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     MCP tools "Sensitive actions: firewall": named scope (cluster, nodes/…, groups/…, vnets/…), name of the object and of
///     the wanted value in the arming request, omitted values kept (options, rule, access of a firewall or of UniFi, like the prefilled
///     window), profile read from JSON, and short "done" reply with the number of the operation.
/// </summary>
public static partial class InfraMcpRules
{
    private static readonly JsonSerializerOptions _ProfileJson = new(JsonSerializerDefaults.Web);

    /// <summary>Scope of an action on the firewall: a node, a security group, a VNet, otherwise that of the datacenter ("cluster").</summary>
    public static string FirewallScope(string? node = null, string? group = null, string? vnet = null) =>
        TextRules.NullIfBlank(node) is { } n ? "nodes/" + n.Trim()
        : TextRules.NullIfBlank(group) is { } g ? "groups/" + g.Trim()
        : TextRules.NullIfBlank(vnet) is { } v ? "vnets/" + v.Trim()
        : "cluster";

    /// <summary>Object named in the arming request: the scope then what is targeted and the wanted value ("cluster #3 IN ACCEPT * → tcp/443"), never cut without its hash.</summary>
    public static string FirewallObject(string scope, params string?[] parts) =>
        ArmingName(string.Join(' ', new[] { scope }.Concat(parts.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p!.Trim()))));

    /// <summary>Wanted rule described as in the audit ("IN ACCEPT 10.0.0.0/8 → tcp/22"), move included.</summary>
    public static string FirewallRuleText(FirewallRuleRequest request, int pos = 0)
    {
        ArgumentNullException.ThrowIfNull(request);
        return ClusterFirewallRules.Describe(ClusterFirewallRules.ToRule(request, pos)) + (request.MoveTo is { } to ? $" → #{to}" : "");
    }

    /// <summary>Action done: "what: done." and the number of the operation when there is one.</summary>
    public static string FirewallSaved(string what, ClusterFirewallDto firewall)
    {
        ArgumentNullException.ThrowIfNull(firewall);
        return Done(what) + (firewall.OperationNumber is { Length: > 0 } number ? string.Format(C, Messages.Mcp_Op_Number, number) : "");
    }

    /// <summary>Firewall options of the datacenter: an omitted value keeps the current one.</summary>
    public static FirewallOptionsRequest ClusterFirewallOptionsEdit(ClusterFirewallDto current, bool? enabled, string? policyIn, string? policyOut)
    {
        ArgumentNullException.ThrowIfNull(current);
        return new FirewallOptionsRequest
        {
            Enabled = enabled ?? current.Enabled, PolicyIn = TextRules.NullIfBlank(policyIn) ?? current.PolicyIn, PolicyOut = TextRules.NullIfBlank(policyOut) ?? current.PolicyOut
        };
    }

    /// <summary>Firewall options of a node: an omitted value keeps the current one.</summary>
    public static NodeFirewallOptionsRequest NodeFirewallOptionsEdit(ClusterFirewallDto current, bool? enabled, bool? nftables, string? logLevelIn, string? logLevelOut)
    {
        ArgumentNullException.ThrowIfNull(current);
        return new NodeFirewallOptionsRequest
        {
            Enabled = enabled ?? current.Enabled, Nftables = nftables ?? current.Nftables, LogLevelIn = TextRules.NullIfBlank(logLevelIn) ?? current.LogLevelIn,
            LogLevelOut = TextRules.NullIfBlank(logLevelOut) ?? current.LogLevelOut
        };
    }

    /// <summary>Firewall options of a VNet: an omitted value keeps the current one.</summary>
    public static VnetFirewallOptionsRequest VnetFirewallOptionsEdit(ClusterFirewallDto current, bool? enabled, string? policyForward, string? logLevelForward)
    {
        ArgumentNullException.ThrowIfNull(current);
        return new VnetFirewallOptionsRequest
        {
            Enabled = enabled ?? current.Enabled, PolicyForward = TextRules.NullIfBlank(policyForward) ?? current.PolicyForward,
            LogLevelForward = TextRules.NullIfBlank(logLevelForward) ?? current.LogLevelForward
        };
    }

    /// <summary>Edited access of a firewall: an omitted value keeps the stored one; omitted secret: the stored one is kept by the service.</summary>
    public static NetworkFirewallRequest NetworkFirewallEdit(NetworkFirewallDto current, string? name, string? gatewayIp, string? kind, string? mode, string? address,
        int? port, string? username, string? secret, bool? skipTlsVerification)
    {
        ArgumentNullException.ThrowIfNull(current);
        return new NetworkFirewallRequest
        {
            Name = TextRules.NullIfBlank(name) ?? current.Name, GatewayIp = TextRules.NullIfBlank(gatewayIp) ?? current.GatewayIp,
            Kind = kind is null ? current.Kind : Enum.Parse<FirewallKind>(kind, true), Mode = mode is null ? current.Mode : Enum.Parse<FirewallAccessMode>(mode, true),
            Address = TextRules.NullIfBlank(address) ?? current.Address, Port = port ?? current.Port, Username = username is null ? current.Username : TextRules.NullIfBlank(username),
            Secret = secret, SkipTlsVerification = skipTlsVerification ?? current.SkipTlsVerification
        };
    }

    /// <summary>Edited UniFi controller: an omitted value keeps the stored one; omitted key: the stored one is kept by the service.</summary>
    public static NetworkUnifiRequest NetworkUnifiEdit(NetworkUnifiControllerDto current, string? name, string? url, string? site, string? apiKey, bool? skipTlsVerification)
    {
        ArgumentNullException.ThrowIfNull(current);
        return new NetworkUnifiRequest
        {
            Name = TextRules.NullIfBlank(name) ?? current.Name, Url = TextRules.NullIfBlank(url) ?? current.Url, Site = TextRules.NullIfBlank(site) ?? current.Site,
            ApiKey = apiKey, SkipTlsVerification = skipTlsVerification ?? current.SkipTlsVerification
        };
    }

    /// <summary>Rules or variables of a profile written as JSON (array of objects, fields of the screen); null if the text is unreadable.</summary>
    public static IReadOnlyList<T>? ProfileItems<T>(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return [];
        try
        {
            return JsonSerializer.Deserialize<List<T>>(json, _ProfileJson) is { } items && items.All(i => i is not null) ? items : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
