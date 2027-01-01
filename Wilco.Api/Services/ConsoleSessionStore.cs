using System.Collections.Concurrent;
using System.Security.Cryptography;
using Entities.Models;
using Entities.Settings;

namespace Wilco.Api.Services;

/// <summary>
///     Console session opened by vncproxy (VNC) or termproxy (terminal), waiting for the browser's WebSocket connection.
///     <paramref name="ProxmoxUser" />: account of the terminal authentication ("user:ticket"), empty for VNC.
///     <paramref name="OperationNumber" />: number of the opening, carried by its stream.
/// </summary>
public sealed record ConsoleSession(string Id, string DatacenterId, string GuestPath, int Port, string Ticket, string UserId, DateTimeOffset ExpiresAt,
    string? ClientCode = null, ConsoleMode Mode = ConsoleMode.Vnc, string ProxmoxUser = "", string? OperationNumber = null)
{
    /// <summary>Neither the ticket nor the session identifier (which opens it) is displayed, even in a log.</summary>
    public override string ToString() => $"{nameof(ConsoleSession)} {{ DatacenterId = {DatacenterId}, GuestPath = {GuestPath}, UserId = {UserId}, Ticket = *** }}";
}

/// <summary>
///     Pending console sessions: random identifier, single use, valid for a short time (setting "securite.console.validite-ouverture"), reserved
///     for the user who opened it. In memory (the Proxmox ticket is only valid for a few seconds anyway).
/// </summary>
public interface IConsoleSessionStore
{
    /// <summary><paramref name="clientCode" />: console opened from a client's page (Support); their rights are rechecked on that client.</summary>
    ConsoleSession Add(string datacenterId, string guestPath, int port, string ticket, string userId, string? clientCode = null,
        ConsoleMode mode = ConsoleMode.Vnc, string proxmoxUser = "", string? operationNumber = null);

    /// <summary>Removes and returns the session if it exists, has not expired and belongs to this user.</summary>
    ConsoleSession? Take(string id, string userId);
}

internal sealed class ConsoleSessionStore(TimeProvider time, ISettingsService settings) : IConsoleSessionStore
{
    private TimeSpan Lifetime => TimeSpan.FromSeconds(Math.Max(1, settings.GetInteger(SecuritySettings.ConsoleTicketSeconds)));

    private readonly ConcurrentDictionary<string, ConsoleSession> _Sessions = new(StringComparer.Ordinal);

    public ConsoleSession Add(string datacenterId, string guestPath, int port, string ticket, string userId, string? clientCode = null,
        ConsoleMode mode = ConsoleMode.Vnc, string proxmoxUser = "", string? operationNumber = null)
    {
        Purge();
        var session = new ConsoleSession(Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant(), datacenterId, guestPath, port, ticket,
            userId, time.GetUtcNow() + Lifetime, clientCode, mode, proxmoxUser, operationNumber);
        _Sessions[session.Id] = session;
        return session;
    }

    public ConsoleSession? Take(string id, string userId)
    {
        if (!_Sessions.TryRemove(id, out var session))
            return null;
        return session.UserId == userId && session.ExpiresAt > time.GetUtcNow() ? session : null;
    }

    private void Purge()
    {
        var now = time.GetUtcNow();
        foreach (var expired in _Sessions.Values.Where(s => s.ExpiresAt <= now))
            _Sessions.TryRemove(expired.Id, out _);
    }
}
