using System.Collections.Concurrent;

namespace Entities.Services;

/// <summary>
///     Attempts refused by the brute-force protection (<see cref="LoginThrottle" />): a single log line per lockout. An address that
///     hammers the sign-in page (or tries many accounts) no longer causes one API call per attempt. Bounded memory: expired
///     lockouts are forgotten beyond <see cref="LoginThrottle.PurgeAbove" /> markers.
/// </summary>
public sealed class BlockedLoginNotices(TimeProvider time)
{
    private readonly ConcurrentDictionary<string, DateTimeOffset> _Noted = new(StringComparer.Ordinal);
    private readonly Lock _Gate = new();

    /// <summary>
    ///     True for the first refused attempt of this lockout (end <paramref name="lockedUntil" />); false if the account or the address has already
    ///     been logged for this same lockout.
    /// </summary>
    public bool ShouldRecord(string user, string? ip, DateTimeOffset lockedUntil)
    {
        // Read and write in one go: two simultaneous attempts do not record the same lockout twice.
        lock (_Gate)
            return Record(user, ip, lockedUntil);
    }

    private bool Record(string user, string? ip, DateTimeOffset lockedUntil)
    {
        var now = time.GetUtcNow();
        if (_Noted.Count >= LoginThrottle.PurgeAbove)
        {
            foreach (var (key, until) in _Noted)
            {
                if (until <= now)
                    _Noted.TryRemove(key, out _);
            }
        }

        var keys = string.IsNullOrEmpty(ip) ? ["u:" + user] : new[] { "u:" + user, "ip:" + ip };
        if (keys.Any(k => _Noted.TryGetValue(k, out var until) && until >= lockedUntil))
            return false;
        foreach (var key in keys)
            _Noted[key] = lockedUntil;
        return true;
    }
}
