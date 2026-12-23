namespace Entities.Services;

/// <summary>Per-person rates (Program.cs of the API): partition key of the limiter.</summary>
public static class RateLimitRules
{
    /// <summary>Prefix of the technical tokens ("service:web" of the interface).</summary>
    public const string ServicePrefix = "service:";

    /// <summary>
    ///     A person: their identifier. A technical token (sign-in, directory, SSO of the interface): its identifier and the forwarded IP,
    ///     so that an address hammering the sign-in page does not exhaust the rate of all the others. Without identity: the IP.
    /// </summary>
    public static string Partition(string? userId, string? ip)
    {
        if (string.IsNullOrEmpty(userId))
            return string.IsNullOrEmpty(ip) ? "anonymous" : ip;
        return userId.StartsWith(ServicePrefix, StringComparison.Ordinal) ? userId + "@" + (string.IsNullOrEmpty(ip) ? "?" : ip) : userId;
    }

    /// <summary>
    ///     Token bucket of a "per minute" rate: the whole budget of a minute in reserve, refilled about every second with the number of tokens
    ///     that gives exactly the rate (100 / min: 2 tokens every 1.2 s; 119 / min: 2 every ~1.008 s; under 60 / min, one token at
    ///     regular intervals). A fixed one-minute window released its queue all at once at the window change (4 s stalls).
    /// </summary>
    public static (int TokenLimit, int TokensPerPeriod, TimeSpan Period) Bucket(long perMinute)
    {
        var limit = (int)Math.Clamp(perMinute, 1, int.MaxValue);
        var tokens = (int)Math.Ceiling(limit / 60.0);
        return (limit, tokens, TimeSpan.FromTicks(TimeSpan.FromMinutes(1).Ticks * tokens / limit));
    }
}
