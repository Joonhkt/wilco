using System.Text.RegularExpressions;

namespace Wilco.FakePve;

/// <summary>
///     BlueStore slow operations ("Clean up the alerts"): FAKEPVE_CEPH_SLOWOPS=n raises BLUESTORE_SLOW_OP_ALERT on the
///     first n OSDs ("osd.N observed slow operation indications in BlueStore"); FAKEPVE_CEPH_SLOW_ACTIVE=1 adds a slowness
///     in progress (SLOW_OPS). "ceph-config-get bluestore_slow_ops_warn_lifetime" returns 86400 (or the duration set by the tests);
///     "ceph-mute CODE:secondes" mutes the alert (not sticky), like <c>ceph health mute</c>; any other code is refused.
/// </summary>
public sealed partial class FakePveState
{
    private readonly Dictionary<string, int> _CephMutes = new(StringComparer.Ordinal);

    /// <summary>Lifetime of the alert read by "ceph-config-get" (seconds); the tests change it.</summary>
    public int CephSlowOpsLifetime { get; set; } = 86_400;

    /// <summary>Alerts muted by "ceph-mute" (code, seconds), for the tests.</summary>
    public IReadOnlyDictionary<string, int> CephMutes
    {
        get
        {
            lock (_Lock)
                return new Dictionary<string, int>(_CephMutes, StringComparer.Ordinal);
        }
    }

    /// <summary>BlueStore slow operations (past, or also in progress); under the lock.</summary>
    private IEnumerable<FakeCephCheck> CephSlowOpsChecks(List<FakeCephOsd> osds)
    {
        if (Options.CephSlowOps > 0 && osds.Count > 0)
        {
            var hit = osds.Take(Options.CephSlowOps).ToList();
            yield return new FakeCephCheck("BLUESTORE_SLOW_OP_ALERT", "HEALTH_WARN", $"{hit.Count} OSD(s) experiencing slow operations in BlueStore", hit.Count,
                [.. hit.Select(o => $"osd.{o.Id} observed slow operation indications in BlueStore")], _CephMutes.ContainsKey("BLUESTORE_SLOW_OP_ALERT"));
        }

        if (Options.CephSlowActive && osds.Count > 0)
            yield return new FakeCephCheck("SLOW_OPS", "HEALTH_WARN", "3 slow ops, oldest one blocked for 38 sec, osd.2 has slow ops", 3, []);
    }

    /// <summary>"ceph-config-get" and "ceph-mute", "ceph-events-clear", or null if it is none of them.</summary>
    internal FakeShellAnswer? CephMuteSsh(string node, string? command)
    {
        if (command is not null && command.StartsWith("ceph-events-clear", StringComparison.Ordinal))
            return CephEventsClearSsh(node, command);
        if (command is null || !(command.StartsWith("ceph-config-get", StringComparison.Ordinal) || command.StartsWith("ceph-mute", StringComparison.Ordinal)))
            return null;
        if (Shell(node).Version < 32)
            return Refused(command);
        lock (_Lock)
        {
            EnsureNode(node);
            var parts = command.Split(' ');
            if (parts.Length != 2)
                return Refused(command);
            if (parts[0] == "ceph-config-get")
                return parts[1] == "bluestore_slow_ops_warn_lifetime"
                    ? new FakeShellAnswer(0, [$"value={CephSlowOpsLifetime}"])
                    : Refused(command);
            var match = MuteArgument().Match(parts[1]);
            if (parts[0] != "ceph-mute" || !match.Success)
                return Refused(command);
            var seconds = int.Parse(match.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture);
            if (match.Groups[1].Value != "BLUESTORE_SLOW_OP_ALERT" || seconds is < 60 or > 2_592_000)
                return Refused(command);
            _CephMutes[match.Groups[1].Value] = seconds;
            return new FakeShellAnswer(0, [$"muted={match.Groups[1].Value} seconds={seconds}"]);
        }
    }

    /// <summary>Allow list of the script, the same as CephEventRules.ClearableCodes.</summary>
    private static readonly HashSet<string> _ClearableEvents =
        new(["BLUESTORE_SLOW_OP_ALERT", "BLUESTORE_SPURIOUS_READ_ERRORS", "OSD_SLOW_PING_TIME_BACK", "OSD_SLOW_PING_TIME_FRONT"], StringComparer.Ordinal);

    /// <summary>"ceph-events-clear heures:CODE[,CODE]": each code of the allow list muted, like the script; any other refused.</summary>
    private FakeShellAnswer CephEventsClearSsh(string node, string command)
    {
        if (Shell(node).Version < 35)
            return Refused(command);
        var parts = command.Split(' ');
        var match = parts.Length == 2 && parts[0] == "ceph-events-clear" ? EventsArgument().Match(parts[1]) : Match.Empty;
        if (!match.Success)
            return Refused(command);
        var hours = int.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
        var codes = match.Groups[2].Value.Split(',');
        if (hours is < 1 or > 168 || !codes.All(_ClearableEvents.Contains))
            return Refused(command);
        lock (_Lock)
        {
            EnsureNode(node);
            foreach (var code in codes)
                _CephMutes[code] = hours * 3_600;
            return new FakeShellAnswer(0, [.. codes.Select(c => $"muted={c} hours={hours}")]);
        }
    }

    [GeneratedRegex(@"^([1-9][0-9]{0,2}):([A-Z_]{1,64}(?:,[A-Z_]{1,64}){0,7})$", RegexOptions.CultureInvariant)]
    private static partial Regex EventsArgument();

    [GeneratedRegex(@"^([A-Z_]{1,64}):([1-9][0-9]{0,6})$", RegexOptions.CultureInvariant)]
    private static partial Regex MuteArgument();
}
