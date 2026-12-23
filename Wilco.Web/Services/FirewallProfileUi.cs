using Entities.Models;
using static Entities.Localization.Text;

namespace Wilco.Services;

/// <summary>A target offered to the "Apply profiles" window: the target, its name and its datacenter (arming).</summary>
public sealed record FirewallProfileTargetItem(FirewallProfileTarget Target, string Name, DatacenterRef Datacenter);

/// <summary>Common labels of the firewall profile screens.</summary>
public static class FirewallProfileUi
{
    /// <summary>Readable policy; null: "Do not change".</summary>
    public static string Policy(string? policy) => policy switch
    {
        null => T("inchangée"),
        "ACCEPT" => T("accepter"),
        "DROP" => T("refuser"),
        "REJECT" => T("rejeter"),
        _ => policy
    };

    /// <summary>Policy of one direction (inbound dropped, outbound unchanged): agreed with the direction, the action of a rule keeps the verb.</summary>
    public static string PolicyOf(string? policy) => policy switch
    {
        null => T("inchangée"),
        "ACCEPT" => T("acceptée"),
        "DROP" => T("refusée"),
        "REJECT" => T("rejetée"),
        _ => policy
    };

    public static string State(FirewallProfileLineState state) => state switch
    {
        FirewallProfileLineState.Added => T("ajoutée"),
        FirewallProfileLineState.Same => T("identique"),
        FirewallProfileLineState.Replaced => T("remplacée"),
        _ => T("gardée")
    };

    public static string StateCss(FirewallProfileLineState state) => state switch
    {
        FirewallProfileLineState.Added => "fwp-added",
        FirewallProfileLineState.Replaced => "fwp-replaced",
        FirewallProfileLineState.Same => "fwp-same",
        _ => "fwp-kept"
    };

    /// <summary>What a rule targets: macro, otherwise protocol and ports, otherwise "all".</summary>
    public static string What(FirewallRuleDto rule) =>
        rule.Macro ?? (rule.Proto is null ? T("tout") : rule.Dport is null ? rule.Proto : $"{rule.Proto}/{rule.Dport}");

    public static string What(FirewallProfileRuleDto rule) =>
        rule.Macro ?? (rule.Proto is null ? T("tout") : rule.Dport is null ? rule.Proto : $"{rule.Proto}/{rule.Dport}");

    public static string Direction(string type) => type == "out" ? T("sortie") : T("entrée");
}
