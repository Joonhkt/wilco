using System.Text.Json;
using Entities.Models;

namespace Wilco.Api.Proxmox;

/// <summary>
///     Datacenter firewall (GET /cluster/firewall/…) in Proxmox's real format: 0/1 booleans, fields absent when they have their
///     default (firewall off, input DROP, output ACCEPT, inactive rule).
/// </summary>
internal static class ClusterFirewallParsers
{
    public static (bool Enabled, string PolicyIn, string PolicyOut) Options(JsonElement options) =>
        options.ValueKind == JsonValueKind.Object
            ? (NodeParsers.Flag(options, "enable"), NodeParsers.Text(options, "policy_in") ?? "DROP", NodeParsers.Text(options, "policy_out") ?? "ACCEPT")
            : (false, "DROP", "ACCEPT");

    /// <summary>Rules in the order of their position.</summary>
    public static IReadOnlyList<FirewallRuleDto> Rules(JsonElement rules) =>
        PveJson.Objects(rules)
            .Select(r => new FirewallRuleDto
            {
                Pos = (int)(NodeParsers.Number(r, "pos") ?? 0),
                Type = NodeParsers.Text(r, "type") ?? "in",
                Action = NodeParsers.Text(r, "action") ?? "",
                Enabled = NodeParsers.Flag(r, "enable"),
                Macro = NodeParsers.Text(r, "macro"),
                Source = NodeParsers.Text(r, "source"),
                Dest = NodeParsers.Text(r, "dest"),
                Proto = NodeParsers.Text(r, "proto"),
                Dport = NodeParsers.Text(r, "dport"),
                Sport = NodeParsers.Text(r, "sport"),
                Iface = NodeParsers.Text(r, "iface"),
                Comment = NodeParsers.Text(r, "comment")
            })
            .OrderBy(r => r.Pos)
            .ToList();

    /// <summary>
    ///     Version of the firewall file ("digest", the same for the whole cluster.fw): that of the rules, otherwise that of the options (empty list).
    /// </summary>
    public static string? Digest(JsonElement rules, JsonElement options) =>
        PveJson.Objects(rules).Select(r => NodeParsers.Text(r, "digest")).FirstOrDefault(d => d is not null)
        ?? (options.ValueKind == JsonValueKind.Object ? NodeParsers.Text(options, "digest") : null);

    /// <summary>Names and comments of the IP sets (GET …/ipset) or of the groups (GET …/groups, "group" key).</summary>
    public static IReadOnlyList<(string Name, string? Comment)> Names(JsonElement items, string key) =>
        PveJson.Objects(items).Where(i => NodeParsers.Text(i, key) is not null).Select(i => (NodeParsers.Text(i, key)!, NodeParsers.Text(i, "comment")))
            .OrderBy(i => i.Item1, StringComparer.Ordinal).ToList();

    /// <summary>Names of the firewall macros (GET cluster/firewall/macros: [{ macro, descr }]), sorted.</summary>
    public static IReadOnlyList<string> Macros(JsonElement macros) => [.. Names(macros, "macro").Select(m => m.Name).Distinct(StringComparer.Ordinal)];

    /// <summary>Entries of an IP set (GET …/ipset/{nom}).</summary>
    public static IReadOnlyList<FirewallIpSetEntryDto> Entries(JsonElement entries) =>
        PveJson.Objects(entries).Where(e => NodeParsers.Text(e, "cidr") is not null)
            .Select(e => new FirewallIpSetEntryDto { Cidr = NodeParsers.Text(e, "cidr")!, Comment = NodeParsers.Text(e, "comment"), NoMatch = NodeParsers.Flag(e, "nomatch") })
            .ToList();

    /// <summary>Alias (GET …/aliases).</summary>
    public static IReadOnlyList<FirewallAliasDto> Aliases(JsonElement aliases) =>
        PveJson.Objects(aliases).Where(a => NodeParsers.Text(a, "name") is not null && NodeParsers.Text(a, "cidr") is not null)
            .Select(a => new FirewallAliasDto { Name = NodeParsers.Text(a, "name")!, Cidr = NodeParsers.Text(a, "cidr")!, Comment = NodeParsers.Text(a, "comment") })
            .OrderBy(a => a.Name, StringComparer.Ordinal)
            .ToList();

    /// <summary>GET …/firewall/log: [{ n, t }] (line number, text), lines without text ignored.</summary>
    public static IEnumerable<(int N, string Text)> Log(JsonElement log) =>
        PveJson.Objects(log).Where(l => NodeParsers.Text(l, "t") is not null)
            .Select(l => (l.TryGetProperty("n", out var n) && n.ValueKind == JsonValueKind.Number && n.TryGetInt32(out var number) ? number : 0, NodeParsers.Text(l, "t")!));

}
