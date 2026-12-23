namespace Entities.Services;

/// <summary>
///     "Cancel" of the firewall copied to a new host (pure core, tested): each copied option takes back its previous value, an option
///     absent before is removed ("delete"), "enable" takes back the previous state.
/// </summary>
public static class NodeFirewallUndoRules
{
    /// <summary>Previous values of the copied options, read on the host before the copy: null when the option was not set there.</summary>
    public static Dictionary<string, string?> Previous(IEnumerable<string> copiedKeys, IReadOnlyDictionary<string, string> current)
    {
        ArgumentNullException.ThrowIfNull(copiedKeys);
        ArgumentNullException.ThrowIfNull(current);
        return copiedKeys.Where(k => k != "enable").Distinct(StringComparer.Ordinal)
            .ToDictionary(k => k, k => current.TryGetValue(k, out var value) ? value : null, StringComparer.Ordinal);
    }

    /// <summary>
    ///     Form of the PUT of the options: previous values, previous "enable", and the options absent before in "delete". Only the options
    ///     that the copy can set (<paramref name="allowed" />) are taken back: the values come from the browser.
    /// </summary>
    public static List<KeyValuePair<string, string?>> Restore(IReadOnlyDictionary<string, string?>? previous, bool wasEnabled, IReadOnlySet<string> allowed)
    {
        ArgumentNullException.ThrowIfNull(allowed);
        var form = new List<KeyValuePair<string, string?>> { new("enable", wasEnabled ? "1" : "0") };
        if (previous is null)
            return form;
        previous = previous.Where(p => p.Key != "enable" && allowed.Contains(p.Key)).ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);
        form.AddRange(previous.Where(p => p.Key != "enable" && p.Value is not null).OrderBy(p => p.Key, StringComparer.Ordinal)
            .Select(p => new KeyValuePair<string, string?>(p.Key, p.Value)));
        var absent = previous.Where(p => p.Key != "enable" && p.Value is null).Select(p => p.Key).Order(StringComparer.Ordinal).ToList();
        if (absent.Count > 0)
            form.Add(new("delete", string.Join(',', absent)));
        return form;
    }
}
