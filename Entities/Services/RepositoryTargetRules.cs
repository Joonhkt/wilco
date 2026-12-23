namespace Entities.Services;

/// <summary>
///     Safe target state of the standard repositories of a node: it is decided node by node according to ITS subscription, never
///     according to the majority. Without an active subscription, each enterprise or test repository switches to its no-subscription counterpart; with a
///     subscription, a test repository switches to enterprise. Unreadable subscription: nothing changes (null). No Proxmox repository: the
///     suitable one is added.
/// </summary>
public static class RepositoryTargetRules
{
    private const string Enterprise = "enterprise";
    private const string NoSubscription = "no-subscription";
    private const string Test = "test";

    /// <summary>Standard repositories wanted on this node; null: unreadable subscription, the node is left as is.</summary>
    public static IReadOnlySet<string>? Target(IReadOnlySet<string> enabled, bool? subscriptionActive)
    {
        ArgumentNullException.ThrowIfNull(enabled);
        if (subscriptionActive is not { } active)
            return null;
        var wanted = active ? Enterprise : NoSubscription;
        var target = new HashSet<string>(StringComparer.Ordinal);
        foreach (var handle in enabled)
        {
            var (prefix, kind) = Split(handle);
            target.Add(kind is null || kind == wanted || (active && kind == NoSubscription) ? handle : prefix + wanted);
        }

        if (!target.Any(h => Split(h) is ("", not null)))
            target.Add(wanted);
        return target;
    }

    /// <summary>The node changes (known target, different from the current one).</summary>
    public static bool Changes(IReadOnlySet<string> enabled, IReadOnlySet<string>? target) => target is not null && !target.SetEquals(enabled);

    /// <summary>Readable and stable list (alphabetical order, ", "); "aucun" if empty.</summary>
    public static string Format(IEnumerable<string> handles) => string.Join(", ", handles.Order(StringComparer.Ordinal));

    /// <summary>What the window showed ("node:current>target" per node that changes): the action is refused if the ground has changed since.</summary>
    public static string Shown(IEnumerable<(string Node, IReadOnlySet<string> Current, IReadOnlySet<string> Target)> changes) =>
        string.Join(";", changes.OrderBy(c => c.Node, StringComparer.Ordinal)
            .Select(c => $"{c.Node}:{string.Join(',', c.Current.Order(StringComparer.Ordinal))}>{string.Join(',', c.Target.Order(StringComparer.Ordinal))}"));

    /// <summary>Preview lines: "-" repository disabled, "+" repository enabled.</summary>
    public static IReadOnlyList<string> Diff(IReadOnlySet<string> current, IReadOnlySet<string> target) =>
    [
        .. current.Except(target).Order(StringComparer.Ordinal).Select(h => $"- {h}"),
        .. target.Except(current).Order(StringComparer.Ordinal).Select(h => $"+ {h}")
    ];

    /// <summary>Prefix ("ceph-squid-", empty for Proxmox) and kind of repository (enterprise, no-subscription, test); null kind: other repository.</summary>
    private static (string Prefix, string? Kind) Split(string handle)
    {
        foreach (var kind in new[] { NoSubscription, Enterprise, Test })
        {
            if (handle == kind)
                return ("", kind);
            if (handle.EndsWith("-" + kind, StringComparison.Ordinal))
                return (handle[..^kind.Length], kind);
        }

        return (handle, null);
    }
}
