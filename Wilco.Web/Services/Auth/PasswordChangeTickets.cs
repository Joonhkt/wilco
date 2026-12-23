using System.Collections.Concurrent;
using System.Security.Cryptography;

namespace Wilco.Services.Auth;

/// <summary>
///     Single-use ticket handed by the interface to the session that has just changed its password: only that one goes through the session
///     reread ("/auth/refresh") again with the new password date; a cookie copied elsewhere is closed. Kept in memory
///     for the duration of the setting "securite.mot-de-passe.relecture", tied to the person.
/// </summary>
internal sealed class PasswordChangeTickets(TimeProvider time)
{
    private readonly ConcurrentDictionary<string, (string Subject, DateTimeOffset Expires)> _Tickets = new(StringComparer.Ordinal);

    public string Issue(string subject, TimeSpan lifetime)
    {
        var now = time.GetUtcNow();
        foreach (var old in _Tickets.Where(t => t.Value.Expires <= now).Select(t => t.Key).ToList())
            _Tickets.TryRemove(old, out _);
        var ticket = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
        _Tickets[ticket] = (subject, now + lifetime);
        return ticket;
    }

    /// <summary>True only once, for this person and before expiry.</summary>
    public bool Consume(string? ticket, string subject) =>
        !string.IsNullOrEmpty(ticket) && _Tickets.TryRemove(ticket, out var entry)
                                      && string.Equals(entry.Subject, subject, StringComparison.Ordinal) && entry.Expires > time.GetUtcNow();
}
