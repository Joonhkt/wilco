using System.Security.Cryptography;
using Entities.Models;

namespace Entities.Services;

/// <summary>
///     Display links of the walls: random 256-bit token, kept only as a SHA-256 hash, valid for a configurable number of days,
///     revocable (rotation = revoke then create one). The TV keeps it after "#" in the address: never sent in a URL, so in no
///     access log; it presents it in the <see cref="Header" /> header.
/// </summary>
public static class WallLinkRules
{
    /// <summary>Prefix of display tokens (distinct from the "wlc_" API tokens).</summary>
    public const string Prefix = "wtv_";

    /// <summary>Header that carries the token, from the TV to the UI then to the API.</summary>
    public const string Header = "X-Wall-Token";

    /// <summary>Public address of the TV, the token after "#".</summary>
    public const string PublicPath = "/tv";

    public const int HintLength = 8;
    public const int MaxLabel = 80;

    /// <summary>Blocks served on a display link: those computed by the API within the perimeter kept at creation.</summary>
    public static IReadOnlySet<WallBlockKind> PublicKinds { get; } = new HashSet<WallBlockKind>
    {
        WallBlockKind.Datacenters, WallBlockKind.HealthAlerts, WallBlockKind.RunningVms, WallBlockKind.Ongoing, WallBlockKind.Problems, WallBlockKind.ProblemCount,
        WallBlockKind.NodeRam, WallBlockKind.NodeCpu, WallBlockKind.NodeIoWait, WallBlockKind.FailedBackups, WallBlockKind.CephState, WallBlockKind.FailedTasks,
        WallBlockKind.Certificates, WallBlockKind.VmList, WallBlockKind.Chart,
        // Module blocks: only those declared public, computed on the link's data (WallViews.Served).
        WallBlockKind.Module
    };

    /// <summary>
    ///     Tasks read by the TV of a display link: those wilco tracks (including running ones), completed with the failures from the
    ///     task archive finished since <paramref name="since" />, so those launched outside wilco, which the signed-in wall counts too. Same
    ///     UPID: only once; never a datacenter outside <paramref name="scope" />. The archive may lag a little.
    /// </summary>
    public static IReadOnlyList<TaskDto> TvTasks(IEnumerable<TaskDto> tracked, IEnumerable<TaskDto> archived, IReadOnlySet<string> scope, DateTimeOffset since)
    {
        ArgumentNullException.ThrowIfNull(tracked);
        ArgumentNullException.ThrowIfNull(archived);
        ArgumentNullException.ThrowIfNull(scope);
        var tasks = tracked.Where(t => scope.Contains(t.DatacenterId)).ToList();
        var known = tasks.Select(t => (t.DatacenterId, t.Upid)).ToHashSet();
        tasks.AddRange(archived.Where(t => t.State == TaskState.Error && scope.Contains(t.DatacenterId) && (t.EndedAt ?? t.StartedAt) >= since && known.Add((t.DatacenterId, t.Upid))));
        return tasks;
    }

    /// <summary>New token: prefix and 32 random bytes (256 bits) in base64url.</summary>
    public static string Generate() =>
        Prefix + Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <summary>Hash kept in the database (lowercase hexadecimal).</summary>
    public static string Hash(string token) => TextRules.Sha256Hex(token);

    /// <summary>Well-formed token (prefix, 43 base64url characters): otherwise refused without reading the database.</summary>
    public static bool IsWellFormed(string? token) =>
        token is { Length: 47 } && token.StartsWith(Prefix, StringComparison.Ordinal) && token.AsSpan(Prefix.Length).ContainsAnyExcept(Base64Url) is false;

    public static string Hint(string token) => token[..HintLength];

    /// <summary>Does the link open the wall? Neither revoked nor expired.</summary>
    public static bool IsActive(DateTimeOffset expiresAt, DateTimeOffset? revokedAt, DateTimeOffset now) => revokedAt is null && expiresAt > now;

    /// <summary>End of validity: now plus the days of the setting (at least 1).</summary>
    public static DateTimeOffset ExpiresAt(DateTimeOffset now, long days) => now.AddDays(Math.Max(1, days));

    /// <summary>Datacenters kept at creation: those the person reads in full (nodes included), never a pool or a single VM.</summary>
    public static IReadOnlyList<string> Scope(IEnumerable<string> datacenterIds, AccessScope scope) =>
        datacenterIds.Where(scope.CoversDatacenter).Order(StringComparer.Ordinal).ToList();

    /// <summary>Link name, fallback "Télé"; 400 beyond <see cref="MaxLabel" /> characters (null: valid).</summary>
    public static string? ValidateLabel(string? label) => (label?.Trim().Length ?? 0) > MaxLabel ? Resources.Messages.Wall_Error_LinkLabel : null;

    /// <summary>
    ///     Can the link creator still configure the walls? Active, non-blocked account that keeps one of the roles of <paramref name="required" />.
    ///     Database, OpenID or directory account: its rights come from the database (<paramref name="current" />). Account whose roles come from
    ///     the token (Entra ID, configuration, Dev): the database does not know them, those at creation (<paramref name="atCreation" />) count too.
    /// </summary>
    public static bool CreatorMayEdit(AccountKind kind, bool active, bool blocked, IEnumerable<string> current, IEnumerable<string> atCreation, IReadOnlyCollection<string> required)
    {
        if (!active || blocked)
            return false;
        var tokenBorne = kind is AccountKind.Entra or AccountKind.Configuration or AccountKind.Development;
        return (tokenBorne ? current.Concat(atCreation) : current).Any(required.Contains);
    }

    /// <summary>
    ///     Link of a creator whose rights come from the token (Entra ID, configuration, Dev: the database does not know whether they left)
    ///     left without activity for <paramref name="days" /> days: to report in Health. Without known activity, the creation counts.
    /// </summary>
    public static bool CreatorIdle(AccountKind kind, DateTimeOffset? lastActivity, DateTimeOffset createdAt, DateTimeOffset now, int days) =>
        kind is AccountKind.Entra or AccountKind.Configuration or AccountKind.Development
        && Max(lastActivity ?? createdAt, createdAt) < now.AddDays(-Math.Max(1, days));

    private static DateTimeOffset Max(DateTimeOffset a, DateTimeOffset b) => a > b ? a : b;

    /// <summary>
    ///     Datacenters shown by the TV at this display: those kept at creation AND still fully covered by the creator's CURRENT
    ///     Infrastructure perimeter (<paramref name="current" />, read again at each display); a datacenter removed from the creator disappears
    ///     from the TV. Account whose rights come from the token (Entra ID, configuration, Dev): the database does not know them, the creation
    ///     scope alone counts (as for <see cref="CreatorMayEdit" />). Empty: the link shows nothing anymore.
    /// </summary>
    public static IReadOnlyList<string> ViewScope(AccountKind kind, IEnumerable<string> atCreation, AccessScope current)
    {
        var tokenBorne = kind is AccountKind.Entra or AccountKind.Configuration or AccountKind.Development;
        return atCreation.Where(id => tokenBorne || current.CoversDatacenter(id)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
    }

    /// <summary>
    ///     Label of a task on the TV, as on the signed-in wall: that of the application (task launched here), otherwise its plain-language type
    ///     and its target ("Backup of sql-prod-02", never "vzdump sql-prod-02"); an unknown type stays as is.
    /// </summary>
    /// <param name="task">Task.</param>
    /// <param name="target">Its target in plain language (VM name), otherwise its number; null: no target.</param>
    public static string TaskLabel(TaskDto task, string? target)
    {
        ArgumentNullException.ThrowIfNull(task);
        if (!string.IsNullOrWhiteSpace(task.Description))
            return task.Description;
        var kind = TaskDisplay.TypeLabel(task.Type) ?? task.Type;
        return !string.IsNullOrWhiteSpace(target)
            ? string.Format(System.Globalization.CultureInfo.CurrentCulture, Resources.Messages.OperationCatalog_Of, kind, target)
            : kind;
    }

    /// <summary>"Seen" rewritten at most once per minute (not one write at each TV reading).</summary>
    public static bool ShouldTouch(DateTimeOffset? lastSeenAt, DateTimeOffset now) => lastSeenAt is not { } last || now - last >= TimeSpan.FromMinutes(1);

    private static readonly System.Buffers.SearchValues<char> Base64Url =
        System.Buffers.SearchValues.Create("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-_");
}
