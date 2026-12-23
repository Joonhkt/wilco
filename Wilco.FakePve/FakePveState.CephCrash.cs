using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Wilco.FakePve;

/// <summary>
///     Ceph daemon crashes ("Clean up the alerts"): "ceph-crash-list" returns, in the real format of
///     <c>ceph crash ls-new -f json</c>, the crashes not yet archived; "ceph-crash-archive id[,id…]" archives them. As long as some remain,
///     Ceph is in HEALTH_WARN with RECENT_CRASH ("N daemons have recently crashed"); once archived, the alert clears on its own.
///     FAKEPVE_CEPH_CRASH=n sets n crashes at the start (OSD, yesterday); tests add some with <see cref="AddCephCrash" />.
/// </summary>
public sealed partial class FakePveState
{
    private sealed record FakeCrash(string Id, string Entity, string Node, DateTimeOffset At, bool Archived);

    private readonly List<FakeCrash> _CephCrashes = [];
    private bool _CephCrashesSeeded;

    /// <summary>Crashes archived by "ceph-crash-archive", in order (identifiers), for the tests.</summary>
    public IReadOnlyList<string> CephCrashesArchived
    {
        get
        {
            lock (_Lock)
                return [.. _CephCrashes.Where(c => c.Archived).Select(c => c.Id)];
        }
    }

    /// <summary>Crashes not yet archived (identifiers), for the tests.</summary>
    public IReadOnlyList<string> CephCrashesPending
    {
        get
        {
            lock (_Lock)
            {
                SeedCephCrashes();
                return [.. _CephCrashes.Where(c => !c.Archived).Select(c => c.Id)];
            }
        }
    }

    /// <summary>Sets a recent crash ("osd.3", node, time): Ceph goes to HEALTH_WARN, RECENT_CRASH; returns its identifier.</summary>
    public string AddCephCrash(string entity, string node, DateTimeOffset at)
    {
        lock (_Lock)
        {
            SeedCephCrashes();
            var id = CrashId(at, _CephCrashes.Count + 1);
            _CephCrashes.Add(new FakeCrash(id, entity, node, at, false));
            return id;
        }
    }

    private static string CrashId(DateTimeOffset at, int rank) =>
        at.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.ffffff'Z'", CultureInfo.InvariantCulture)
        + "_" + string.Create(CultureInfo.InvariantCulture, $"6a5ed0e5-2c45-4b43-8e3d-{rank:x12}");

    /// <summary>Initial crashes (FAKEPVE_CEPH_CRASH), set on the first read; under the lock.</summary>
    private void SeedCephCrashes()
    {
        if (_CephCrashesSeeded)
            return;
        _CephCrashesSeeded = true;
        var osds = CephOsds();
        for (var i = 0; i < Options.CephCrashes && osds.Count > 0; i++)
        {
            var osd = osds[Math.Min(osds.Count - 1, Math.Max(0, 5 - i * 3))];
            var at = DateTimeOffset.UtcNow.AddHours(-20 - i * 3);
            _CephCrashes.Add(new FakeCrash(CrashId(at, i + 1), $"osd.{osd.Id}", osd.Node, at, false));
        }
    }

    /// <summary>Crashes not yet archived: the RECENT_CRASH alert, or null if there are none; under the lock.</summary>
    private FakeCephCheck? CephCrashCheck()
    {
        SeedCephCrashes();
        var pending = _CephCrashes.Where(c => !c.Archived).ToList();
        return pending.Count == 0
            ? null
            : new FakeCephCheck("RECENT_CRASH", "HEALTH_WARN", $"{pending.Count} daemons have recently crashed", pending.Count,
                [.. pending.Select(c => $"{c.Entity} crashed on host {c.Node} at {c.At.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.ffffff'Z'", CultureInfo.InvariantCulture)}")]);
    }

    /// <summary>"ceph-crash-list" and "ceph-crash-archive", or null if it is neither of them.</summary>
    internal FakeShellAnswer? CephCrashSsh(string node, string? command)
    {
        if (command is null || !(command is "ceph-crash-list" || command.StartsWith("ceph-crash-list ", StringComparison.Ordinal)
                                 || command.StartsWith("ceph-crash-archive", StringComparison.Ordinal)))
            return null;
        if (Shell(node).Version < 31)
            return Refused(command);
        lock (_Lock)
        {
            EnsureNode(node);
            SeedCephCrashes();
            if (command == "ceph-crash-list")
            {
                if (!CephOsds().Any(o => o.Node == node) && _CephMonsOut.Contains(node))
                    return new FakeShellAnswer(3, []) { Errors = [$"no ceph on {node}"] };
                var json = new StringBuilder("[");
                var first = true;
                foreach (var crash in _CephCrashes.Where(c => !c.Archived))
                {
                    json.Append(first ? "" : ",").Append(string.Create(CultureInfo.InvariantCulture,
                        $"{{\"crash_id\": \"{crash.Id}\", \"timestamp\": \"{crash.At.UtcDateTime:yyyy-MM-dd'T'HH:mm:ss.ffffff'Z'}\", \"process_name\": \"ceph-osd\", \"entity_name\": \"{crash.Entity}\", \"ceph_version\": \"19.2.3\", \"utsname_hostname\": \"{crash.Node}\"}}"));
                    first = false;
                }

                json.Append(']');
                return new FakeShellAnswer(0, ["crash-begin", json.ToString(), "crash-end"]);
            }

            var parts = command.Split(' ');
            if (parts.Length != 2 || parts[0] != "ceph-crash-archive")
                return Refused(command);
            var ids = parts[1].Split(',');
            if (ids.Length > 50 || ids.Any(id => !CrashIdRegex().IsMatch(id)))
                return Refused(command);
            var lines = new List<string>();
            foreach (var id in ids)
            {
                var index = _CephCrashes.FindIndex(c => c.Id == id);
                if (index < 0)
                    return new FakeShellAnswer(1, lines) { Errors = [$"cannot archive {id} on {node}"] };
                _CephCrashes[index] = _CephCrashes[index] with { Archived = true };
                lines.Add($"archived={id}");
            }

            return new FakeShellAnswer(0, lines);
        }
    }

    [GeneratedRegex(@"^[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9:.]{8,16}Z_[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$", RegexOptions.CultureInvariant)]
    private static partial Regex CrashIdRegex();
}
