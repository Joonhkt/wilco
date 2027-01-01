using System.Collections.Concurrent;
using System.Security.Claims;
using Entities.Models;
using Entities.Services;

namespace Wilco.Services.Auth;

/// <summary>
///     Local mode: last reading of each person's account (active, password date, roles), kept up to date by the cookie
///     reread and the recheck of open pages, and their last sign-out. The API token of an open page follows it: up-to-date
///     roles, no token for a closed session (account disabled, password changed elsewhere, person signed out from another tab).
///     In memory; after a restart of the interface, the last sign-out is read back from the API at the person's first request
///     (<see cref="LocalAuthentication" />).
/// </summary>
internal sealed class LocalSessions
{
    private readonly ConcurrentDictionary<string, EffectiveAccessDto> _Latest = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, long> _LoggedOut = new(StringComparer.Ordinal);

    // People whose last sign-out has been read from the API since the interface started.
    private readonly ConcurrentDictionary<string, bool> _SignOutRead = new(StringComparer.Ordinal);

    public void Record(string subject, EffectiveAccessDto access)
    {
        _Latest[subject] = access;
        RecordSignOut(subject, access);
    }

    /// <summary>Only the sign-out of this reading: a configuration account keeps the roles of the configuration.</summary>
    public void RecordSignOut(string subject, EffectiveAccessDto access)
    {
        if (access.LoggedOutAt is { } at)
            LogOut(subject, at);
        _SignOutRead[subject] = true;
    }

    /// <summary>False: the interface has restarted and does not know yet whether this person signed out before.</summary>
    public bool SignOutKnown(string subject) => _SignOutRead.ContainsKey(subject);

    /// <summary>Sign-out of the person at this instant (Unix milliseconds): their sessions opened before close.</summary>
    public void LogOut(string subject, long atMilliseconds) => _LoggedOut.AddOrUpdate(subject, atMilliseconds, (_, old) => Math.Max(old, atMilliseconds));

    /// <summary>Session opened before the person's last sign-out.</summary>
    public bool IsLoggedOut(ClaimsPrincipal user)
    {
        var subject = OpenRelays.SubjectOf(user);
        return subject is not null && LocalLoginRules.LoggedOutSince(user.FindFirst(LocalAuthentication.LoginClaim)?.Value,
            _LoggedOut.TryGetValue(subject, out var at) ? at : null);
    }

    /// <summary>
    ///     Session closed according to the last reading of the account kept in memory (sign-out, account disabled, password changed), without
    ///     calling the API; an account never read since the interface started keeps its session until the cookie reread.
    /// </summary>
    public bool IsClosed(ClaimsPrincipal user) => TokenRoles(user) is null;

    /// <summary>
    ///     Roles of the person's API token: those of their session as long as their account has not been read again, null if their session is closed
    ///     (sign-out, account disabled, password changed).
    /// </summary>
    public IEnumerable<string>? TokenRoles(ClaimsPrincipal user)
    {
        if (IsLoggedOut(user))
            return null;
        var sessionRoles = user.FindAll(ClaimTypes.Role).Select(c => c.Value);
        var subject = user.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        if (subject is null || !_Latest.TryGetValue(subject, out var access))
            return sessionRoles;
        return LocalLoginRules.OpenSessionRoles(access.Active, user.FindFirst(LocalAuthentication.PasswordStampClaim)?.Value, access.PasswordStamp,
            access.Roles);
    }
}
