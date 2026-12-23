using System.Collections.Concurrent;
using System.Security.Claims;
using Entities.Resources;

namespace Wilco.Services;

/// <summary>
///     Open consoles and terminals (WebSocket relays of the interface) and open pages (Local mode), per person: signing out closes them all, including those
///     of another tab or of a detached window.
/// </summary>
internal sealed class OpenRelays
{
    private readonly ConcurrentDictionary<long, Relay> _Open = new();
    private long _Next;

    /// <summary>Person of a request: session identifier ("sub"), otherwise their name.</summary>
    public static string? SubjectOf(ClaimsPrincipal user) => user.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? user.Identity?.Name;

    /// <summary>Registers a relay; <see cref="Relay.Stopped" /> completes (with the reason) when the person signs out.</summary>
    public Relay Open(string? subject)
    {
        var id = Interlocked.Increment(ref _Next);
        var relay = new Relay(subject ?? "", () => _Open.TryRemove(id, out _));
        _Open[id] = relay;
        return relay;
    }

    /// <summary>Closes the person's relays; returns their count.</summary>
    public int CloseAll(string? subject)
    {
        if (string.IsNullOrEmpty(subject))
            return 0;
        var mine = _Open.Values.Where(r => string.Equals(r.Subject, subject, StringComparison.Ordinal)).ToList();
        foreach (var relay in mine)
            relay.Stop(Messages.Relay_LoggedOut);
        return mine.Count;
    }

    public sealed class Relay(string subject, Action remove) : IDisposable
    {
        private readonly TaskCompletionSource<string?> _Stopped = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public string Subject { get; } = subject;

        public Task<string?> Stopped => _Stopped.Task;

        public void Stop(string reason) => _Stopped.TrySetResult(reason);

        public void Dispose() => remove();
    }
}
