using System.Security.Cryptography;
using System.Text;
using Entities.Constants;

namespace Entities.Services;

/// <summary>State of a personal API token at a given moment.</summary>
public enum ApiTokenStatus
{
    Active,
    Expired,
    Revoked
}

/// <summary>
///     Personal API tokens: format ("wlc_" + 43 base64url characters, 256 bits), SHA-256 hash alone kept in the database, state,
///     scope (the roles a token carries). Pure core, tested.
/// </summary>
public static class ApiTokenRules
{
    private static readonly System.Buffers.SearchValues<char> _Base64UrlChars =
        System.Buffers.SearchValues.Create("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-_");

    public const string Prefix = "wlc_";

    /// <summary>Length of a token: prefix and 32 bytes in unpadded base64url.</summary>
    public const int Length = 47;

    /// <summary>Characters shown to recognize a token ("wlc_AbCd").</summary>
    public const int HintLength = 8;

    /// <summary>New token, random (256 bits).</summary>
    public static string Generate() => Prefix + Base64Url(RandomNumberGenerator.GetBytes(32));

    /// <summary>Hash kept in the database (SHA-256, lowercase hexadecimal): a high-entropy token needs no salt.</summary>
    public static string Hash(string token) => TextRules.Sha256Hex(token);

    /// <summary>Does the token match the hash (constant-time comparison)?</summary>
    public static bool Matches(string token, string hash) =>
        CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(Hash(token)), Encoding.ASCII.GetBytes(hash));

    /// <summary>Does it have the shape of a personal token?</summary>
    public static bool IsWellFormed(string? token) =>
        token is { Length: Length } && HasPrefix(token) && token.AsSpan(Prefix.Length).IndexOfAnyExcept(_Base64UrlChars) < 0;

    /// <summary>Does it start with the token prefix?</summary>
    public static bool HasPrefix(string token) => token.StartsWith(Prefix, StringComparison.Ordinal);

    /// <summary>Personal token from an "Authorization: Bearer wlc_…" header, otherwise null (other token, other scheme, missing).</summary>
    public static string? FromAuthorizationHeader(string? header)
    {
        const string bearer = "Bearer ";
        if (header is null || !header.StartsWith(bearer, StringComparison.OrdinalIgnoreCase))
            return null;
        var token = header[bearer.Length..].Trim();
        return HasPrefix(token) ? token : null;
    }

    /// <summary>
    ///     Call made with an API token (valid or not) rather than with the interface session? Yes for "Bearer" followed by anything but a JWT
    ///     (three parts separated by dots): its refusal talks about the token, not about reloading the page.
    /// </summary>
    public static bool IsTokenAttempt(string? header)
    {
        const string bearer = "Bearer ";
        if (header is null || !header.StartsWith(bearer, StringComparison.OrdinalIgnoreCase))
            return false;
        var value = header[bearer.Length..].Trim();
        return value.Length > 0 && !(value.Split('.') is [{ Length: > 0 }, { Length: > 0 }, { Length: > 0 }]);
    }

    public static string Hint(string token) => token.Length <= HintLength ? token : token[..HintLength];

    public static ApiTokenStatus Status(DateTimeOffset expiresAt, DateTimeOffset? revokedAt, DateTimeOffset now) =>
        revokedAt is not null ? ApiTokenStatus.Revoked : now >= expiresAt ? ApiTokenStatus.Expired : ApiTokenStatus.Active;

    /// <summary>Days left (rounded up) if the token has not expired and expires in <paramref name="warnDays" /> days or less; otherwise null.</summary>
    public static int? ExpiresInDays(DateTimeOffset expiresAt, DateTimeOffset now, int warnDays)
    {
        var left = expiresAt - now;
        if (left <= TimeSpan.Zero)
            return null;
        var days = (int)Math.Ceiling(left.TotalDays);
        return days <= warnDays ? days : null;
    }

    /// <summary>
    ///     Roles carried by a token, taken when it is created: none for an account from the Rights page (its rights are re-read from the database
    ///     on each call), otherwise those of the person, without the technical role of the interface.
    /// </summary>
    public static IReadOnlyList<string> Scope(string principalId, IEnumerable<string> roles) =>
        principalId.StartsWith(AccountRules.LocalPrefix, StringComparison.Ordinal) || AccountRules.KindOf(principalId, false) is Models.AccountKind.OpenId or Models.AccountKind.Directory
            ? []
            : [.. roles.Where(r => r != UserRoles.WilcoWeb).Distinct(StringComparer.Ordinal)];

    /// <summary>
    ///     Rights frozen at creation: Entra ID account (or Dev mode user), whose roles and groups come from the sign-in token,
    ///     which the API cannot re-read at use time, and configuration account ("local:"), whose roles are taken when the token is created;
    ///     an account from the Rights page, OpenID or the directory is re-read on each call.
    /// </summary>
    public static bool FrozenRights(string principalId) =>
        AccountRules.KindOf(principalId, false) is Models.AccountKind.Entra or Models.AccountKind.Configuration;

    /// <summary>
    ///     Account without API tokens: the one from the server configuration ("local:"), like the break-glass account. The API never re-reads
    ///     its roles, and removing the account from the configuration would leave its tokens valid.
    /// </summary>
    public static bool NoTokens(string principalId) => AccountRules.KindOf(principalId, false) == Models.AccountKind.Configuration;

    /// <summary>
    ///     What the break-glass account is told about its tokens: no token listed, only expired ones ("no valid token"), or at least one valid
    ///     (nothing to say: the message must never contradict the list).
    /// </summary>
    public static BreakGlassTokenNote BreakGlassNote(IReadOnlyCollection<bool> expired)
    {
        ArgumentNullException.ThrowIfNull(expired);
        return expired.Count == 0 ? BreakGlassTokenNote.NoToken : expired.All(e => e) ? BreakGlassTokenNote.NoValidToken : BreakGlassTokenNote.None;
    }

    /// <summary>Maximum lifetime of a token of this account: shorter if its rights are frozen.</summary>
    public static long MaxDays(string principalId, long maxDays, long frozenMaxDays) =>
        FrozenRights(principalId) ? Math.Min(maxDays, frozenMaxDays) : maxDays;

    /// <summary>End of life at use time: the chosen one, brought back to creation + the maximum duration of frozen rights (existing tokens included).</summary>
    public static DateTimeOffset EffectiveExpiry(string principalId, DateTimeOffset createdAt, DateTimeOffset expiresAt, long frozenMaxDays) =>
        NoTokens(principalId) ? createdAt
        : FrozenRights(principalId) && createdAt.AddDays(frozenMaxDays) < expiresAt ? createdAt.AddDays(frozenMaxDays) : expiresAt;

    /// <summary>Does the token still authenticate at <paramref name="now" />: not revoked, before its end of life at use time (<see cref="EffectiveExpiry" />).</summary>
    public static bool IsLive(string principalId, DateTimeOffset createdAt, DateTimeOffset expiresAt, DateTimeOffset? revokedAt, long frozenMaxDays, DateTimeOffset now) =>
        revokedAt is null && EffectiveExpiry(principalId, createdAt, expiresAt, frozenMaxDays) > now;

    /// <summary>Lifetime used: the requested one, otherwise the default.</summary>
    public static int Days(int? requested, long defaultDays) => requested ?? (int)defaultDays;

    /// <summary>Lifetime of a renewed token: the one it had at creation (in days), within the account's limits.</summary>
    public static int RenewDays(DateTimeOffset createdAt, DateTimeOffset expiresAt, long maxDays) =>
        (int)Math.Clamp(Math.Round((expiresAt - createdAt).TotalDays), 1, Math.Max(1, maxDays));

    /// <summary>Should the use be recorded (at most one write per interval)?</summary>
    public static bool ShouldTouch(DateTimeOffset? lastUsedAt, DateTimeOffset now, TimeSpan interval) => lastUsedAt is not { } last || now - last >= interval;

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}

/// <summary>What the Tokens page of the break-glass account says (<see cref="ApiTokenRules.BreakGlassNote"/>).</summary>
public enum BreakGlassTokenNote
{
    /// <summary>Nothing: a valid token is listed.</summary>
    None,

    /// <summary>No token.</summary>
    NoToken,

    /// <summary>Tokens, all expired.</summary>
    NoValidToken
}
