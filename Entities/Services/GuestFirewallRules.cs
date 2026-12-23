using Entities.Models;

namespace Entities.Services;

/// <summary>Firewall of a VM (Firewall tab of the page), tested pure core.</summary>
public static class GuestFirewallRules
{
    /// <summary>
    ///     No active rule opens inbound traffic? An inbound ACCEPT rule opens it, and a group-type rule (security group, whose rules are not
    ///     expanded here) may open it: when in doubt, the "everything will be refused" warning is not given.
    /// </summary>
    public static bool AcceptsNoInbound(IEnumerable<FirewallRuleDto> rules) =>
        !rules.Any(r => r is { Enabled: true } && (r is { Type: "in", Action: "ACCEPT" } || r.Type == "group"));

    /// <summary>"source → destination" of a rule; "all" for what is not restricted, the arrow only when a destination is set.</summary>
    public static string Flow(FirewallRuleDto rule, string all) =>
        string.IsNullOrWhiteSpace(rule.Dest) ? rule.Source ?? all : $"{rule.Source ?? all} → {rule.Dest}";
}
