using Entities.Localization;
using Entities.Resources;
namespace Entities.Services;

/// <summary>API response to the check of a local account: recognised, refused (wrong password), or API unavailable.</summary>
public enum LocalLoginCheck
{
    Accepted,
    Refused,
    Unavailable
}

/// <summary>
///     Reading of the API response to "verify a password" (pure core, tested). Only a 401 is a refusal: an API that is down,
///     restarted or saturated (429, 5xx) does not count as a failed login, otherwise the person would be locked out (<see cref="LoginThrottle" />)
///     for a correct password.
/// </summary>
public static class LocalLoginRules
{
    /// <summary>Readable IP (IPv4 address in IPv6 "::ffff:10.0.0.5" → "10.0.0.5"); not an IP: null.</summary>
    public static string? Ip(string? ip) =>
        System.Net.IPAddress.TryParse((ip ?? "").Trim(), out var address)
            ? NetworkAddress.Plain(address).ToString()
            : null;

    /// <summary>Log line: "réussie depuis 10.0.0.5", "refusée (mot de passe ou compte) depuis …", "bloquée (trop d'essais) …".</summary>
    public static AuditDetail Detail(Entities.Models.LocalLoginOutcome outcome, string? ip)
    {
        var what = AuditDetail.Of(outcome switch
        {
            Entities.Models.LocalLoginOutcome.Succeeded => nameof(Messages.AuditText_Login_Succeeded),
            Entities.Models.LocalLoginOutcome.Blocked => nameof(Messages.AuditText_Login_Blocked),
            _ => nameof(Messages.AuditText_Login_Refused)
        });
        return ip is null ? what : AuditDetail.Of(nameof(Messages.AuditText_Login_From), what, ip);
    }

    /// <summary>Outcome of a check from the API HTTP code (null: API unreachable).</summary>
    public static LocalLoginCheck Check(int? status) => status switch
    {
        401 => LocalLoginCheck.Refused,
        >= 200 and < 300 => LocalLoginCheck.Accepted,
        _ => LocalLoginCheck.Unavailable
    };

    /// <summary>
    ///     Correct password but unreadable permissions (silent API): "service unavailable", never a session without the password
    ///     stamp (it would survive a password change).
    /// </summary>
    public static LocalLoginCheck AfterRightsRead(LocalLoginCheck check, bool rightsRead) =>
        check == LocalLoginCheck.Accepted && !rightsRead ? LocalLoginCheck.Unavailable : check;

    /// <summary>
    ///     Password changed since the session was opened? <paramref name="sessionStamp" />: value kept in the cookie (absent for
    ///     an old cookie: kept, it will be stamped at this reread), <paramref name="currentStamp" />: the one from the API. Value in
    ///     milliseconds; a cookie stamped in seconds (old format) stands for the same date.
    /// </summary>
    public static bool PasswordChangedSince(string? sessionStamp, long currentStamp) =>
        long.TryParse(sessionStamp, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var seen) && seen != currentStamp
        && seen != currentStamp / 1000;

    /// <summary>
    ///     Open page rechecked (Local mode) from the last reading of the account: roles to be carried by the display and the API token, or
    ///     null when the session must close (account disabled, password changed since login).
    /// </summary>
    public static IReadOnlyList<string>? OpenSessionRoles(bool active, string? sessionStamp, long currentStamp, IReadOnlyList<string> currentRoles) =>
        active && !PasswordChangedSince(sessionStamp, currentStamp) ? currentRoles : null;

    /// <summary>
    ///     Session closed by a sign-out? <paramref name="loginClaim" />: login time kept in the cookie (Unix milliseconds,
    ///     absent: cookie from before, closed too), <paramref name="loggedOutAt" />: the person's last sign-out (null: none).
    /// </summary>
    public static bool LoggedOutSince(string? loginClaim, long? loggedOutAt) =>
        loggedOutAt is { } at
        && (!long.TryParse(loginClaim, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var login) || login <= at);

    /// <summary>
    ///     Session older than the maximum lifetime ("securite.session.duree-max"), counted from login even if it is in constant
    ///     use? <paramref name="loginClaim" />: login time kept in the cookie (Unix milliseconds); absent or unreadable: expired.
    /// </summary>
    public static bool SessionExpired(string? loginClaim, TimeSpan maxAge, DateTimeOffset now) =>
        !long.TryParse(loginClaim, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var login)
        || now.ToUnixTimeMilliseconds() - login >= (long)maxAge.TotalMilliseconds;

    /// <summary>
    ///     Maximum lifetime of this session: that of an emergency session ("securite.session.duree-secours") for an emergency account,
    ///     if it is shorter than the maximum lifetime of all sessions.
    /// </summary>
    public static TimeSpan SessionMaxAge(TimeSpan maxAge, bool breakGlass, TimeSpan breakGlassMaxAge) =>
        breakGlass && breakGlassMaxAge < maxAge ? breakGlassMaxAge : maxAge;

    /// <summary>Login page of Local mode.</summary>
    public const string LoginPath = "/login";

    /// <summary>
    ///     Address to return to after login: only local addresses are followed (no open redirect), excluding the login page,
    ///     the "/auth/", "/signin", "/signout" endpoints and the old "/connexion/" ones (sign-out, session reread, return from a provider: no loop). A control character is refused: the browser strips
    ///     tabs and line breaks, "/\t/site.example" would become "//site.example" (another site). A return to the refusal page
    ///     ("/no-access?ReturnUrl=…", left by a load refused while the password is temporary) yields the page wanted in the first place.
    /// </summary>
    public static string SafeReturnUrl(string? returnUrl)
    {
        var safe = LocalOnly(returnUrl);
        return NoAccessTarget(safe) is { } wanted && LocalOnly(wanted) is var inner && NoAccessTarget(inner) is null ? inner
            : NoAccessTarget(safe) is null ? safe : "/";
    }

    /// <summary>Access refusal page: its decoded "ReturnUrl" (empty if missing), null for any other address.</summary>
    private static string? NoAccessTarget(string url)
    {
        var query = url.IndexOf('?', StringComparison.Ordinal);
        var path = query < 0 ? url : url[..query];
        if (!string.Equals(path.TrimEnd('/'), NoAccessPath, StringComparison.OrdinalIgnoreCase))
            return null;
        if (query < 0)
            return "";
        foreach (var pair in url[(query + 1)..].Split('&'))
        {
            var eq = pair.IndexOf('=', StringComparison.Ordinal);
            if (eq > 0 && string.Equals(pair[..eq], "ReturnUrl", StringComparison.OrdinalIgnoreCase))
                return Uri.UnescapeDataString(pair[(eq + 1)..].Replace('+', ' '));
        }

        return "";
    }

    /// <summary>Access refusal page of Local mode.</summary>
    public const string NoAccessPath = "/no-access";

    private static string LocalOnly(string? returnUrl) =>
        !string.IsNullOrEmpty(returnUrl) && returnUrl.StartsWith('/') && !returnUrl.StartsWith("//", StringComparison.Ordinal)
        && !returnUrl.StartsWith("/\\", StringComparison.Ordinal) && !returnUrl.Any(char.IsControl)
        && !returnUrl.StartsWith(LoginPath, StringComparison.OrdinalIgnoreCase) && !returnUrl.StartsWith("/auth/", StringComparison.OrdinalIgnoreCase)
        && !returnUrl.StartsWith("/connexion/", StringComparison.OrdinalIgnoreCase) && !returnUrl.StartsWith("/signin", StringComparison.OrdinalIgnoreCase)
        && !returnUrl.StartsWith("/signout", StringComparison.OrdinalIgnoreCase)
            ? returnUrl
            : "/";

    /// <summary>Local form expanded on the login page: without a provider, or after a refusal that concerns it (password, lockout, API unavailable).</summary>
    public static bool FormOpen(int providerButtons, string? error) => providerButtons == 0 || error is "invalid" or "locked" or "locked-ip" or "unavailable";
}
