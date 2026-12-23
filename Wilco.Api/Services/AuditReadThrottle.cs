using System.Collections.Concurrent;
using Entities.Services;
using Entities.Settings;

namespace Wilco.Api.Services;

/// <summary>
///     Readings of the Logs page: the same person reading the same source again writes only one audit line per delay
///     (<see cref="JournauxSettings.AuditReadMinutes" />, 60 minutes by default; 0 = every reading). A failure is always audited.
/// </summary>
internal sealed class AuditReadThrottle(IServiceProvider services, TimeProvider time)
{
    // Settings resolved on use: SettingsService itself writes to the audit (circular dependency otherwise).
    private ISettingsService Settings => services.GetRequiredService<ISettingsService>();
    private readonly ConcurrentDictionary<string, DateTimeOffset> _Last = new(StringComparer.Ordinal);

    /// <summary>True if the line is written: not the action of a Logs reading, a failure, delay at 0, or nothing written for this source within the delay.</summary>
    public bool ShouldWrite(string userId, string? correlationId, string action, string entityType, string entityId, string? datacenterId, bool success)
    {
        if (!success || !AuditLogsRead.IsRead(correlationId) || !AuditLogsRead.IsReadAction(action))
            return true;
        var window = TimeSpan.FromMinutes(Math.Clamp(Settings.GetInteger(JournauxSettings.AuditReadMinutes), 0, 1440));
        if (window <= TimeSpan.Zero)
            return true;
        var now = time.GetUtcNow();
        var key = string.Join('|', userId, action, entityType, datacenterId ?? "", entityId);
        if (_Last.TryGetValue(key, out var last) && now - last < window)
            return false;
        _Last[key] = now;
        if (_Last.Count > 5000)
            foreach (var old in _Last.Where(e => now - e.Value >= window).Select(e => e.Key).ToList())
                _Last.TryRemove(old, out _);
        return true;
    }
}
