using System.Globalization;
using System.Net;
using System.Text;

namespace Entities.Services;

/// <summary>
///     Restriction of an API token by IP address: addresses and CIDR networks separated by commas; empty, all addresses.
///     The API checks it against the real address of the call (the one already resolved by the forwarded headers middleware, only behind
///     a trusted proxy): an X-Forwarded-For sent by the caller makes no difference.
/// </summary>
public static class ApiTokenIps
{
    /// <summary>Maximum length of the list (database column).</summary>
    public const int MaxLength = 500;

    /// <summary>
    ///     Normalized list ("10.0.0.0/8, 192.168.1.20"); null: no restriction. <paramref name="valid" /> false: an unreadable entry
    ///     (neither an address nor a CIDR network) or a list that is too long.
    /// </summary>
    public static string? Normalize(string? list, out bool valid)
    {
        valid = true;
        var entries = (list ?? "").Split([',', ';', ' ', '\n', '\r', '\t'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (entries.Length == 0)
            return null;
        var normalized = new List<string>();
        foreach (var entry in entries)
        {
            if (entry.Contains('/', StringComparison.Ordinal) && IPNetwork.TryParse(entry, out var network))
                normalized.Add(network.ToString());
            else if (!entry.Contains('/', StringComparison.Ordinal) && IPAddress.TryParse(entry, out var address))
                normalized.Add(NetworkAddress.Plain(address).ToString());
            else
            {
                valid = false;
                return null;
            }
        }

        var text = string.Join(", ", normalized.Distinct(StringComparer.Ordinal));
        valid = text.Length <= MaxLength;
        return valid ? text : null;
    }

    /// <summary>Is the real address of the call allowed? Without a restriction: yes; restriction without a known address: no.</summary>
    public static bool Allows(string? allowed, IPAddress? address)
    {
        if (string.IsNullOrWhiteSpace(allowed))
            return true;
        if (address is null)
            return false;
        var caller = NetworkAddress.Plain(address);
        foreach (var entry in allowed.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (entry.Contains('/', StringComparison.Ordinal))
            {
                if (IPNetwork.TryParse(entry, out var network) && network.Contains(caller))
                    return true;
            }
            else if (IPAddress.TryParse(entry, out var one) && NetworkAddress.Plain(one).Equals(caller))
                return true;
        }

        return false;
    }
}

/// <summary>
///     Calls of a token over the last 24 hours, per hour: "hour:count;…" (hour = hours elapsed since 1970, UTC).
///     Pure core: the API keeps the count in memory and writes it to the database at most once a minute, with the last use.
/// </summary>
public static class ApiTokenCalls
{
    private const int Hours = 24;

    /// <summary>The count after a call at <paramref name="now" />; hours older than 24 h are forgotten.</summary>
    public static string Add(string? stored, DateTimeOffset now)
    {
        var current = Hour(now);
        var buckets = Parse(stored, current);
        buckets[current] = buckets.GetValueOrDefault(current) + 1;
        var text = new StringBuilder();
        foreach (var (hour, count) in buckets.OrderBy(b => b.Key))
            text.Append(text.Length == 0 ? "" : ";").Append(hour.ToString(CultureInfo.InvariantCulture)).Append(':').Append(count.ToString(CultureInfo.InvariantCulture));
        return text.ToString();
    }

    /// <summary>Number of calls in the last 24 hours (current hour included).</summary>
    public static int Count(string? stored, DateTimeOffset now) => Parse(stored, Hour(now)).Values.Sum();

    private static long Hour(DateTimeOffset at) => at.ToUnixTimeSeconds() / 3600;

    private static Dictionary<long, int> Parse(string? stored, long current)
    {
        var buckets = new Dictionary<long, int>();
        foreach (var entry in (stored ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = entry.Split(':');
            if (parts.Length == 2 && long.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var hour)
                                  && int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var count)
                                  && hour > current - Hours && hour <= current)
                buckets[hour] = count;
        }

        return buckets;
    }
}
