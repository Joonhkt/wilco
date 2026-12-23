using System.Globalization;
using System.Text.RegularExpressions;

namespace Entities.Services;

/// <summary>
///     "Clean up the alerts" of the Ceph page: "ceph-crash-list" reads, without changing anything, the recent daemon crashes that
///     Ceph has not archived yet (<c>ceph crash ls-new</c>, JSON), the cause of the alert "N daemons have recently crashed"
///     (RECENT_CRASH); "ceph-crash-archive id[,id…]" archives those it is given (<c>ceph crash archive</c>): the alert clears by
///     itself, nothing is deleted, a crash that happens again comes back. The identifiers are checked (date_uuid form,
///     <see cref="CrashArchiveMax" /> at most), never interpreted. The output is read with <see cref="CephCrashRules" />. Everything
///     sent to the node is pure ASCII.
/// </summary>
public static partial class NodeSshRules
{
    /// <summary>First version of the script that knows "ceph-crash-list" and "ceph-crash-archive".</summary>
    public const int CephCrashSince = 31;

    /// <summary>"ceph-crash-archive": maximum identifiers per call (bound of the script).</summary>
    public const int CrashArchiveMax = 50;

    /// <summary>"ceph-crash-list": maximum size of the list read, in bytes (bound of the script).</summary>
    public const int CrashListBytes = 400_000;

    /// <summary>
    ///     Case placed in the script's "case". Messages in ASCII, without accents even in the comments.
    /// </summary>
    public const string CephCrashCommands =
        """
        ceph-crash-list) no_arg
            command -v ceph >/dev/null 2>&1 && [ -f /etc/pve/ceph.conf ] || { echo "no ceph on $node" >&2; exit 3; }
            crash_out=$(LC_ALL=C timeout 20 ceph crash ls-new -f json 2>&1) || { echo "ceph crash ls-new failed on $node: $(printf '%s' "$crash_out" | tail -n 1 | cut -c1-200)" >&2; exit 1; }
            echo "crash-begin"
            printf '%s\n' "$crash_out" | head -c @CRASHBYTES@
            echo "crash-end" ;;
        ceph-crash-archive) crash_ids=$(printf '%s' "$arg" | tr ',' ' ')
            [ -n "$crash_ids" ] || refuse
            crash_count=0
            for crash_id in $crash_ids; do
              printf '%s' "$crash_id" | grep -Eq '^[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9:.]{8,16}Z_[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$' || refuse
              crash_count=$((crash_count + 1))
            done
            [ "$crash_count" -le @CRASHMAX@ ] || refuse
            command -v ceph >/dev/null 2>&1 && [ -f /etc/pve/ceph.conf ] || { echo "no ceph on $node" >&2; exit 3; }
            for crash_id in $crash_ids; do
              LC_ALL=C timeout 20 ceph crash archive "$crash_id" >/dev/null 2>&1 || { echo "cannot archive $crash_id on $node" >&2; exit 1; }
              echo "archived=$crash_id"
            done ;;
        """;

    /// <summary>Form of a Ceph crash identifier ("2026-10-24T10:15:02.123456Z_uuid"), as the script checks it.</summary>
    public static bool IsCrashId(string? id) => id is not null && CrashIdRegex().IsMatch(id);

    /// <summary>Argument of "ceph-crash-archive": the identifiers separated by commas; null if the list is empty, too long or holds an invalid identifier.</summary>
    public static string? CrashArchiveArgument(IReadOnlyCollection<string> ids)
    {
        ArgumentNullException.ThrowIfNull(ids);
        return ids.Count is 0 or > CrashArchiveMax || !ids.All(IsCrashId) ? null : string.Join(',', ids);
    }

    [GeneratedRegex(@"^[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9:.]{8,16}Z_[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}\z", RegexOptions.CultureInvariant)]
    private static partial Regex CrashIdRegex();

    /// <summary>Templates placed in the script (after the Ceph troubleshooting commands).</summary>
    private static string CephCrashText() => CephCrashCommands.Replace("\r\n", "\n", StringComparison.Ordinal)
        .Replace("@CRASHBYTES@", CrashListBytes.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
        .Replace("@CRASHMAX@", CrashArchiveMax.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);
}
