using System.Security.Claims;
using Entities.Services;
using Entities.Settings;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Server;

namespace Wilco.Services.Auth;

/// <summary>
///     Local mode: open page (circuit) rechecked at an adjustable interval ("securite.session.reverification"): account disabled or password
///     changed since sign-in, the page closes (back to sign-in); rights changed, they follow (display and API token,
///     <see cref="LocalSessions" />). Registered with <see cref="OpenRelays" />: signing out, from any tab, closes it
///     right away. API unreachable: the page stays open with its rights.
/// </summary>
internal sealed class LocalRevalidatingAuthenticationStateProvider : RevalidatingServerAuthenticationStateProvider
{
    private static readonly AuthenticationState _SignedOut = new(new ClaimsPrincipal(new ClaimsIdentity()));
    private readonly LocalAccountClient _Accounts;
    private readonly LocalSessions _Sessions;
    private readonly OpenRelays _Relays;
    private readonly ILogger _Logger;
    private readonly IServiceProvider _Services;
    private readonly UiSecurityPolicy _Policy;
    private readonly TimeProvider _Time;
    private OpenRelays.Relay? _Registration;
    private TimeSpan _Interval = TimeSpan.FromSeconds(SettingRules.DefaultInteger(SecuritySettings.SessionRecheckSeconds));

    public LocalRevalidatingAuthenticationStateProvider(ILoggerFactory loggerFactory, LocalAccountClient accounts, LocalSessions sessions, OpenRelays relays,
        IServiceProvider services, UiSecurityPolicy policy, TimeProvider? time = null)
        : base(loggerFactory)
    {
        // Injected clock as everywhere else: the expiry of a session can be tested.
        _Time = time ?? TimeProvider.System;
        _Policy = policy;
        _Services = services;
        _Accounts = accounts;
        _Sessions = sessions;
        _Relays = relays;
        _Logger = loggerFactory.CreateLogger<LocalRevalidatingAuthenticationStateProvider>();
        AuthenticationStateChanged += task => _ = RegisterAsync(task);
    }

    protected override TimeSpan RevalidationInterval => _Interval;

    protected override async Task<bool> ValidateAuthenticationStateAsync(AuthenticationState authenticationState, CancellationToken cancellationToken)
    {
        var user = authenticationState.User;
        var subject = user.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        // Signed out from another tab (safety net if the immediate close could not go through).
        if (_Sessions.IsLoggedOut(user))
            return false;
        // Maximum session duration reached (configuration accounts included): the page closes, the sign-in page says why.
        if (LocalLoginRules.SessionExpired(user.FindFirst(LocalAuthentication.LoginClaim)?.Value, await _Policy.SessionMaxAgeAsync(user, cancellationToken),
                _Time.GetUtcNow()))
            return false;
        // Configuration accounts ("local:"): nothing to read again, they live with the configuration file.
        if (subject is null || (!subject.StartsWith(LocalAuthentication.AccountSubjectPrefix, StringComparison.Ordinal) && !SsoAuthentication.IsExternal(user)))
            return true;

        try
        {
            return await RevalidateAsync(user, subject, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // API unreachable or too slow: the page stays open (the next recheck will decide).
            _Logger.LogWarning(ex, "Revérification de la page ouverte de {Subject} impossible", subject);
            return true;
        }
    }

    private async Task<bool> RevalidateAsync(ClaimsPrincipal user, string subject, CancellationToken cancellationToken)
    {
        var name = user.FindFirst("preferred_username")?.Value ?? subject;
        if (await _Accounts.PublicSettingsAsync(subject, name, cancellationToken) is { } settings
            && settings.TryGetValue(SecuritySettings.SessionRecheckSeconds.Key, out var seconds))
            _Interval = TimeSpan.FromSeconds(SettingRules.AsInteger(SecuritySettings.SessionRecheckSeconds, seconds));

        var access = await _Accounts.AccessAsync(subject, name, cancellationToken, user.FindFirst(SignInRules.SourceClaim)?.Value);
        if (access is null)
            return true;

        _Sessions.Record(subject, access);
        var roles = LocalLoginRules.OpenSessionRoles(access.Active, user.FindFirst(LocalAuthentication.PasswordStampClaim)?.Value, access.PasswordStamp,
            access.Roles);
        if (roles is null)
        {
            _Logger.LogInformation("Page ouverte de {Subject} fermée : compte désactivé ou mot de passe changé", subject);
            return false;
        }

        var current = user.FindAll(ClaimTypes.Role).Select(c => c.Value).Order(StringComparer.Ordinal);
        if (!current.SequenceEqual(roles.Order(StringComparer.Ordinal)) || (!string.IsNullOrWhiteSpace(access.DisplayName) && access.DisplayName != user.Identity?.Name))
            SetAuthenticationState(Task.FromResult(new AuthenticationState(LocalAuthentication.WithAccess(user, access, _Time.GetUtcNow()))));
        return true;
    }

    // One registration per signed-in person: signing out (OpenRelays.CloseAll) closes this page.
    private async Task RegisterAsync(Task<AuthenticationState> task)
    {
        var state = await task;
        var subject = state.User.Identity?.IsAuthenticated == true ? OpenRelays.SubjectOf(state.User) : null;
        if (_Registration is { } previous && previous.Subject == (subject ?? ""))
            return;

        _Registration?.Dispose();
        _Registration = null;
        if (subject is null)
            return;

        var registration = _Relays.Open(subject);
        _Registration = registration;
        if (await registration.Stopped is null || !ReferenceEquals(_Registration, registration))
            return;
        SetAuthenticationState(Task.FromResult(_SignedOut));
        // Real-time connection of the closed page too: nothing more arrives or leaves from this tab.
        try
        {
            if (_Services.GetService<HubService>() is { } hub)
                await hub.DisposeAsync();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _Logger.LogDebug(ex, "Connexion temps réel non fermée à la déconnexion");
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            _Registration?.Dispose();
        base.Dispose(disposing);
    }
}
