using Entities.Models;

namespace Entities.Services;

/// <summary>
///     Pure core of a client's firewall rules: reading of the <c>rules</c> file (columns ACTION SOURCE DEST PROTO DPORT, comments,
///     sections) printed by the Semaphore template between two markers, and comparison with the model: model rule present, added by the
///     client, modified (same action, source and destination, different protocol or ports) or missing.
/// </summary>
public static class ClientFirewallRules
{
    public const string ModelBegin = "BEGIN firewall-model";
    public const string ModelEnd = "END firewall-model";
    public const string RulesBegin = "BEGIN firewall-rules";
    public const string RulesEnd = "END firewall-rules";

    /// <summary>Rules of the file, in order (comments, empty lines, sections and includes ignored).</summary>
    public static IReadOnlyList<ClientFirewallRuleDto> Parse(IEnumerable<string> lines)
    {
        var rules = new List<ClientFirewallRuleDto>();
        foreach (var raw in lines)
        {
            var text = AnsibleOutput.Clean(raw);
            var hash = text.IndexOf('#', StringComparison.Ordinal);
            if (hash >= 0)
                text = text[..hash];
            text = text.Trim();
            if (text.Length == 0 || text[0] == '?' || text.StartsWith("SECTION", StringComparison.OrdinalIgnoreCase)
                || text.StartsWith("INCLUDE", StringComparison.OrdinalIgnoreCase))
                continue;
            var columns = text.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
            if (columns.Length < 3)
                continue;
            rules.Add(new ClientFirewallRuleDto
            {
                Action = columns[0], Source = columns[1], Destination = columns[2], Protocol = Column(columns, 3), Ports = Column(columns, 4),
                Line = string.Join(' ', columns)
            });
        }

        return rules;
    }

    /// <summary>
    ///     Client rules compared with the model, in the order of the client's file, then the model rules it is missing. A model
    ///     rule is used only once (two identical rules at the client against one in the model: the second is an addition).
    /// </summary>
    public static IReadOnlyList<ClientFirewallRuleDto> Compare(IReadOnlyList<ClientFirewallRuleDto> model, IReadOnlyList<ClientFirewallRuleDto> actual)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(actual);
        var unused = model.ToList();
        var result = new List<ClientFirewallRuleDto>();
        // Identical rules first (a modified rule does not take the place of a rule present as is further down).
        var exact = new Dictionary<int, ClientFirewallRuleDto>();
        for (var i = 0; i < actual.Count; i++)
        {
            var match = unused.FirstOrDefault(m => Key(m) == Key(actual[i]));
            if (match is null)
                continue;
            unused.Remove(match);
            exact[i] = actual[i] with { Status = ClientFirewallRuleStatus.Model };
        }

        for (var i = 0; i < actual.Count; i++)
        {
            if (exact.TryGetValue(i, out var same))
            {
                result.Add(same);
                continue;
            }

            var rule = actual[i];
            var changed = unused.FirstOrDefault(m => Head(m) == Head(rule));
            if (changed is not null)
            {
                unused.Remove(changed);
                result.Add(rule with { Status = ClientFirewallRuleStatus.Changed, Expected = changed.Line });
            }
            else
            {
                result.Add(rule with { Status = ClientFirewallRuleStatus.Added });
            }
        }

        result.AddRange(unused.Select(m => m with { Status = ClientFirewallRuleStatus.Missing }));
        return result;
    }

    /// <summary>
    ///     Rules read from the template's log: model and client file between their markers; null if one of the two blocks is missing
    ///     (template that does not print the expected markers, interrupted task).
    /// </summary>
    public static IReadOnlyList<ClientFirewallRuleDto>? FromOutput(IReadOnlyList<string> lines)
    {
        var model = AnsibleOutput.Between(lines, ModelBegin, ModelEnd);
        var rules = AnsibleOutput.Between(lines, RulesBegin, RulesEnd);
        return model is null || rules is null ? null : Compare(Parse(model), Parse(rules));
    }

    /// <summary>Difference to report: a model rule modified or missing (orange); additions alone are expected (rules specific to the client).</summary>
    public static ClientCheckLevel Level(IReadOnlyCollection<ClientFirewallRuleDto> rules) =>
        rules.Any(r => r.Status is ClientFirewallRuleStatus.Changed or ClientFirewallRuleStatus.Missing) ? ClientCheckLevel.Warning : ClientCheckLevel.Ok;

    private static string Column(string[] columns, int index) => columns.Length > index && columns[index] != "-" ? columns[index] : "";

    private static string Key(ClientFirewallRuleDto rule) => $"{Head(rule)} {rule.Protocol.ToLowerInvariant()} {rule.Ports}";

    private static string Head(ClientFirewallRuleDto rule) => $"{rule.Action.ToUpperInvariant()} {rule.Source} {rule.Destination}";
}
