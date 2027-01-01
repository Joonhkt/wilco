using System.Globalization;
using System.Text.RegularExpressions;
using Entities.Models;

namespace Entities.Services;

/// <summary>Level of a pool quota: below the threshold (nothing), at the threshold (orange), reached (red, writes are blocked).</summary>
public enum CephQuotaLevel
{
    Ok,
    Warning,
    Full
}

/// <summary>
///     Pure core of the Ceph actions on PGs and pools: damaged PGs or PGs late on deep scrub read from Ceph's checks,
///     refusal of a deep scrub when a flag forbids it, arguments of the script commands, reading of each pool's quota and its level.
/// </summary>
public static partial class CephPoolRules
{
    /// <summary>Ceph check that names the damaged PGs ("pg 2.5 is active+clean+inconsistent").</summary>
    public const string DamagedCode = "PG_DAMAGED";

    /// <summary>Ceph check that names the PGs not checked in time ("pg 1.2 not deep-scrubbed since …").</summary>
    public const string LateCode = "PG_NOT_DEEP_SCRUBBED";

    /// <summary>Autoscaler modes of a pool, as Ceph writes them.</summary>
    public static readonly IReadOnlyList<string> AutoscaleModes = ["on", "warn", "off"];

    /// <summary>PG identifier: pool, dot, hexadecimal number (2.5, 11.1f).</summary>
    public static bool IsPgId(string? id) => id is not null && PgIdRegex().IsMatch(id);

    /// <summary>Pool name that is safe for the script (letters, digits, dot, hyphen, underscore).</summary>
    public static bool IsPoolName(string? name) => name is not null && PoolNameRegex().IsMatch(name);

    /// <summary>Mode d'autoscaler connu (on, warn, off).</summary>
    public static bool IsAutoscaleMode(string? mode) => mode is not null && AutoscaleModes.Contains(mode, StringComparer.Ordinal);

    /// <summary>Damaged PGs mentioned by the <see cref="DamagedCode" /> check, without duplicates, in Ceph's order.</summary>
    public static IReadOnlyList<string> DamagedPgs(IReadOnlyList<CephCheckDto> checks) => Pgs(checks, DamagedCode);

    /// <summary>PGs late on deep scrub mentioned by the <see cref="LateCode" /> check, without duplicates.</summary>
    public static IReadOnlyList<string> LatePgs(IReadOnlyList<CephCheckDto> checks) => Pgs(checks, LateCode);

    private static List<string> Pgs(IReadOnlyList<CephCheckDto> checks, string code) =>
        [.. checks.Where(c => c.Code == code && !c.Muted).SelectMany(c => c.Details).Select(d => PgInLineRegex().Match(d)).Where(m => m.Success)
            .Select(m => m.Groups[1].Value).Distinct(StringComparer.Ordinal)];

    /// <summary>Flag that forbids the deep scrub (nodeep-scrub, otherwise noscrub), or null: the check can start.</summary>
    public static string? ScrubBlockedBy(IEnumerable<string> flags)
    {
        ArgumentNullException.ThrowIfNull(flags);
        var set = flags.ToHashSet(StringComparer.Ordinal);
        return set.Contains("nodeep-scrub") ? "nodeep-scrub" : set.Contains("noscrub") ? "noscrub" : null;
    }

    /// <summary>Argument of "ceph-deep-scrub": "pg:ID" or "pool:NAME"; null if the identifier or the name is not accepted.</summary>
    public static string? ScrubArgument(string? pg, string? pool) =>
        IsPgId(pg) && string.IsNullOrEmpty(pool) ? $"pg:{pg}" : IsPoolName(pool) && string.IsNullOrEmpty(pg) ? $"pool:{pool}" : null;

    /// <summary>Argument of "ceph-pool-quota": "NAME:bytes" (0 removes the quota); null when out of bounds.</summary>
    public static string? QuotaArgument(string? pool, long bytes) =>
        IsPoolName(pool) && bytes is >= 0 and <= NodeSshRules.CephPoolQuotaMaxBytes ? FormattableString.Invariant($"{pool}:{bytes}") : null;

    /// <summary>Largest quota of a pool, in GB (limit of the SSH key script).</summary>
    public const long QuotaMaxGib = NodeSshRules.CephPoolQuotaMaxBytes >> 30;

    /// <summary>
    ///     Quota size entered, in whole GB from 0 to <see cref="QuotaMaxGib" />; null for anything else (empty, negative, decimal, text,
    ///     beyond the limit): the dialog says so while typing and shows no command.
    /// </summary>
    public static long? QuotaGib(string? text) =>
        long.TryParse(text?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var gib) && gib <= QuotaMaxGib ? gib : null;

    /// <summary>Quotas returned by "ceph-pool-quotas" (lines <c>quota=NOM:octets</c>): pool name, bytes (a quota of 0 does not exist).</summary>
    public static IReadOnlyDictionary<string, long> ParseQuotas(string? output)
    {
        var result = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var line in (output ?? "").Split('\n', StringSplitOptions.TrimEntries))
        {
            var match = QuotaLineRegex().Match(line);
            if (match.Success && long.TryParse(match.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture, out var bytes) && bytes > 0)
                result[match.Groups[1].Value] = bytes;
        }

        return result;
    }

    /// <summary>
    ///     Share of the quota used (0 to more than 1); null without a quota. The quota applies to the data before replication: the raw usage of the
    ///     pool is divided by its copies (replicated pool).
    /// </summary>
    public static double? QuotaFraction(CephPoolDto pool)
    {
        ArgumentNullException.ThrowIfNull(pool);
        if (pool.QuotaBytes is not > 0)
            return null;
        return NetUsed(pool) / (double)pool.QuotaBytes.Value;
    }

    /// <summary>
    ///     Pool data before replication, in bytes: "stored" from ceph df (like the Proxmox storage); failing that, the raw usage divided
    ///     by <see cref="Copies" />.
    /// </summary>
    public static long NetUsed(CephPoolDto pool) => pool.StoredBytes is > 0 and var stored ? stored : (long)(pool.BytesUsed / Copies(pool));

    /// <summary>Usable space of the pool: its data plus what it can still receive (MAX AVAIL, before replication); null if unknown.</summary>
    public static long? NetTotal(CephPoolDto pool)
    {
        ArgumentNullException.ThrowIfNull(pool);
        return pool.MaxAvailable is { } available ? NetUsed(pool) + available : null;
    }

    /// <summary>Factor from raw usage to pool data: the autoscaler's if known, otherwise the copies (1 for an erasure pool).</summary>
    public static double Copies(CephPoolDto pool)
    {
        ArgumentNullException.ThrowIfNull(pool);
        return pool.RawUsedRate > 0 ? pool.RawUsedRate : pool.Type == "erasure" || pool.Size < 1 ? 1 : pool.Size;
    }

    /// <summary>Copies of the pools, averaged by their data; null without a pool that holds any.</summary>
    public static double? AverageCopies(IReadOnlyCollection<CephPoolDto> pools)
    {
        ArgumentNullException.ThrowIfNull(pools);
        var data = pools.Sum(p => (double)NetUsed(p));
        return data > 0 ? pools.Sum(p => NetUsed(p) * Copies(p)) / data : null;
    }

    /// <summary>Quota level of a pool at the given threshold (fraction from 0 to 1): at the threshold, orange; reached, red.</summary>
    public static CephQuotaLevel QuotaLevel(CephPoolDto pool, double warning) => QuotaFraction(pool) switch
    {
        { } used when used >= 1 => CephQuotaLevel.Full,
        { } used when used >= warning => CephQuotaLevel.Warning,
        _ => CephQuotaLevel.Ok
    };

    [GeneratedRegex(@"^[0-9]{1,4}\.[0-9a-f]{1,8}\z", RegexOptions.None, 1000)]
    private static partial Regex PgIdRegex();

    [GeneratedRegex(@"^[A-Za-z0-9_.][A-Za-z0-9_.-]{0,63}\z", RegexOptions.None, 1000)]
    private static partial Regex PoolNameRegex();

    [GeneratedRegex(@"\bpgs? ([0-9]{1,4}\.[0-9a-f]{1,8})\b", RegexOptions.None, 1000)]
    private static partial Regex PgInLineRegex();

    [GeneratedRegex(@"^quota=([A-Za-z0-9_.-]{1,64}):([0-9]{1,16})\z", RegexOptions.None, 1000)]
    private static partial Regex QuotaLineRegex();
}
