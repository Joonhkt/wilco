using System.Globalization;
using System.Text.RegularExpressions;

namespace Wilco.FakePve;

/// <summary>
///     Ceph actions on PGs and pools: "ceph-pg-repair ID", "ceph-deep-scrub pg:ID|pool:NOM" (refused if noscrub
///     or nodeep-scrub is set), "ceph-pool-quota NOM:octets" and "ceph-pool-quotas" (read), like the real script.
/// </summary>
public sealed partial class FakePveState
{
    /// <summary>Actions, or null if the command is none of them.</summary>
    internal FakeShellAnswer? CephPoolSsh(string node, string? command)
    {
        if (command is null || !(command.StartsWith("ceph-pg-repair", StringComparison.Ordinal) || command.StartsWith("ceph-deep-scrub", StringComparison.Ordinal)
                                 || command.StartsWith("ceph-pool-quota", StringComparison.Ordinal)))
            return null;
        if (Shell(node).Version < 52)
            return Refused(command);
        var parts = command.Split(' ');
        lock (_Lock)
        {
            EnsureNode(node);
            if (parts[0] == "ceph-pool-quotas")
                return parts.Length != 1
                    ? Refused(command)
                    : new FakeShellAnswer(0, ["quotas-begin", .. _CephQuotas.Where(q => q.Value > 0).OrderBy(q => q.Key, StringComparer.Ordinal).Select(q => $"quota={q.Key}:{q.Value.ToString(CultureInfo.InvariantCulture)}"), "quotas-end"]);
            if (parts.Length != 2)
                return Refused(command);
            switch (parts[0])
            {
                case "ceph-pg-repair" when CephPgIdRegex().IsMatch(parts[1]):
                    return new FakeShellAnswer(0, [$"repair={parts[1]}"]);
                case "ceph-deep-scrub" when parts[1].StartsWith("pg:", StringComparison.Ordinal) && CephPgIdRegex().IsMatch(parts[1][3..])
                                            || parts[1].StartsWith("pool:", StringComparison.Ordinal) && CephPoolNameRegex().IsMatch(parts[1][5..]):
                    if (_CephFlags.Contains("nodeep-scrub") || _CephFlags.Contains("noscrub"))
                        return new FakeShellAnswer(3, []) { Errors = [$"refused: {(_CephFlags.Contains("nodeep-scrub") ? "nodeep-scrub" : "noscrub")} is set on {node}"] };
                    return new FakeShellAnswer(0, [$"scrub={parts[1]}"]);
                case "ceph-pool-quota":
                    var at = parts[1].IndexOf(':', StringComparison.Ordinal);
                    if (at > 0 && CephPoolNameRegex().IsMatch(parts[1][..at]) && long.TryParse(parts[1][(at + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out var bytes)
                        && bytes <= 1L << 50)
                    {
                        _CephQuotas[parts[1][..at]] = bytes;
                        return new FakeShellAnswer(0, [$"quota={parts[1]}"]);
                    }

                    break;
            }

            return Refused(command);
        }
    }

    [GeneratedRegex(@"^[0-9]{1,4}\.[0-9a-f]{1,8}$")]
    private static partial Regex CephPgIdRegex();

    [GeneratedRegex(@"^[A-Za-z0-9_.-]{1,64}$")]
    private static partial Regex CephPoolNameRegex();
}
