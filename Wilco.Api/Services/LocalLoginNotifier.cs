using System.Collections.Concurrent;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;

namespace Wilco.Api.Services;

/// <summary>
///     "Local login refused or blocked" (Settings › Notifications): consecutive refusals counted per username, a single
///     notification when the threshold (in times) is reached, then nothing more until the next successful login of that username.
/// </summary>
public sealed class LocalLoginNotifier(INotificationEvents events, TimeProvider time, ILogger<LocalLoginNotifier> logger)
{
    /// <summary>Maximum usernames tracked: beyond (random usernames), the count starts again from zero.</summary>
    private const int MaxLogins = 1000;

    private readonly ConcurrentDictionary<string, int> _Refusals = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, byte> _Notified = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Time of the refusal in the server's local time zone, like the other emails ("08/11/2026 14:05").</summary>
    internal static string Stamp(DateTimeOffset at, TimeZoneInfo zone) =>
        TimeZoneInfo.ConvertTime(at, zone).ToString("dd/MM/yyyy HH:mm", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Usernames to forget to keep only <paramref name="keep" /> of them: those with the fewest consecutive refusals.</summary>
    internal static IReadOnlyList<string> ToEvict(IReadOnlyCollection<KeyValuePair<string, int>> refusals, int keep) =>
        [.. refusals.OrderBy(r => r.Value).Take(Math.Max(0, refusals.Count - Math.Max(0, keep))).Select(r => r.Key)];

    public async Task RecordAsync(string login, string? ip, LocalLoginOutcome outcome)
    {
        if (outcome == LocalLoginOutcome.Succeeded)
        {
            _Refusals.TryRemove(login, out _);
            _Notified.TryRemove(login, out _);
            return;
        }

        // Full (random usernames): the smallest counts go, not all of them. Otherwise a burst of random names reset
        // the count of the really targeted username, which never reached the notification threshold.
        if (_Refusals.Count >= MaxLogins)
        {
            foreach (var evicted in ToEvict(_Refusals.ToArray(), MaxLogins / 2))
            {
                _Refusals.TryRemove(evicted, out _);
                _Notified.TryRemove(evicted, out _);
            }
        }

        var count = _Refusals.AddOrUpdate(login, 1, (_, n) => n + 1);
        if (_Notified.ContainsKey(login))
            return;
        var at = Stamp(time.GetUtcNow(), time.LocalTimeZone);
        var occurrence = new NotificationOccurrence(NotificationCatalog.LocalLoginBlocked, "", login, null,
            LocalText.Format(() => Messages.Notif_Engine_LocalLogin, login, count, ip ?? "?", at), "/audit", count);
        try
        {
            if (await events.SendsAsync(occurrence, CancellationToken.None) && _Notified.TryAdd(login, 0))
                events.Post(occurrence);
        }
        // Sent in the background: a webhook that is down does not make the login page wait (repeated attempts).
        // Unreadable database: the login is traced anyway, only the notification is lost.
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Connexion locale de {Login} : notification impossible", login);
        }
    }
}
