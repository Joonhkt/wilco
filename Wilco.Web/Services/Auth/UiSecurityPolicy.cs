using System.Security.Claims;
using Entities.Services;
using Entities.Settings;

namespace Wilco.Services.Auth;

/// <summary>
///     Local mode: sign-in security settings read by the interface itself (technical token, Settings › Security page), kept
///     for one minute: maximum session duration, sign-in brute-force protection. One read at a time; API unreachable: last values read, otherwise the defaults (new
///     attempt one minute later).
/// </summary>
internal sealed class UiSecurityPolicy(LocalAccountClient accounts, TimeProvider time)
{
    private static readonly TimeSpan _Lifetime = TimeSpan.FromMinutes(1);
    private int _Reading;
    private IReadOnlyDictionary<string, string>? _Values;
    private DateTimeOffset _ReadAt = DateTimeOffset.MinValue;

    /// <summary>
    ///     Maximum duration of this session, counted from sign-in ("securite.session.duree-max"); break-glass account: that of a
    ///     break-glass session if it is shorter ("securite.session.duree-secours").
    /// </summary>
    public async Task<TimeSpan> SessionMaxAgeAsync(ClaimsPrincipal user, CancellationToken ct) =>
        LocalLoginRules.SessionMaxAge(TimeSpan.FromDays(await IntegerAsync(SecuritySettings.SessionMaxDays, ct)), LocalAuthentication.IsBreakGlass(user),
            TimeSpan.FromMinutes(await IntegerAsync(SecuritySettings.BreakGlassSessionMinutes, ct)));

    /// <summary>Delay before reading again the roles kept in the session cookie ("securite.session.relecture-roles").</summary>
    public async Task<TimeSpan> RolesRefreshIntervalAsync(CancellationToken ct) =>
        TimeSpan.FromMinutes(await IntegerAsync(SecuritySettings.SessionRolesRefreshMinutes, ct));

    /// <summary>Brute-force protection threshold and duration ("securite.connexion.echecs", "securite.connexion.blocage") applied to the counter.</summary>
    public async Task ApplyLockoutAsync(LoginThrottle throttle, CancellationToken ct) => throttle.Configure(await ValuesAsync(ct));

    private async Task<long> IntegerAsync(SettingDefinition setting, CancellationToken ct)
    {
        var values = await ValuesAsync(ct);
        return SettingRules.AsInteger(setting, values is not null && values.TryGetValue(setting.Key, out var value) ? value : setting.Default);
    }

    private async Task<IReadOnlyDictionary<string, string>?> ValuesAsync(CancellationToken ct)
    {
        if (time.GetUtcNow() - _ReadAt < _Lifetime || Interlocked.CompareExchange(ref _Reading, 1, 0) != 0)
            return _Values;
        try
        {
            if (time.GetUtcNow() - _ReadAt >= _Lifetime)
            {
                _Values = await accounts.ServicePublicSettingsAsync(ct) ?? _Values;
                _ReadAt = time.GetUtcNow();
            }

            return _Values;
        }
        finally
        {
            Volatile.Write(ref _Reading, 0);
        }
    }
}
