using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Entities.Models;

namespace Entities.Services;

/// <summary>Outcome of a code copied into My account.</summary>
public enum EmailCodeCheck
{
    Accepted,

    /// <summary>Wrong code: one attempt less.</summary>
    Wrong,

    /// <summary>Expired code: ask for a new one.</summary>
    Expired,

    /// <summary>No attempt left: ask for a new one.</summary>
    NoAttemptsLeft,

    /// <summary>No code pending.</summary>
    NoCode
}

/// <summary>Pending code of an account, as stored in the database (without the hash): to which address, by which means, when, until when.</summary>
public sealed record PendingEmailCode(string Email, VerificationChannel Channel, DateTimeOffset SentAt, DateTimeOffset ExpiresAt);

/// <summary>
///     Pure core of the email address verification (My account): random 6-digit code, stored as a hash only,
///     expired after the duration of Settings, refused after the number of allowed attempts; address masked for display; who has to verify.
/// </summary>
public static class EmailVerificationRules
{
    public const int CodeLength = 6;

    /// <summary>Code of <see cref="CodeLength" /> digits, cryptographic draw.</summary>
    public static string NewCode() => RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6", CultureInfo.InvariantCulture);

    /// <summary>Hash of the code for this account and this address: a code is never stored in clear text, nor valid for another address.</summary>
    public static string Hash(string userId, string email, string code) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{userId}\n{email.Trim().ToLowerInvariant()}\n{code}")));

    /// <summary>Code as copied: digits only ("123 456" → "123456"), null if it does not have the right length.</summary>
    public static string? Normalize(string? code)
    {
        var digits = new string((code ?? "").Where(char.IsAsciiDigit).ToArray());
        return digits.Length == CodeLength ? digits : null;
    }

    /// <summary>
    ///     Copied code compared with the stored hash (constant time comparison); an expired code or one with no attempt left is refused even before
    ///     being compared. <paramref name="attempts" />: wrong attempts already made.
    /// </summary>
    public static EmailCodeCheck Check(string? storedHash, DateTimeOffset expiresAt, int attempts, int maxAttempts, string userId, string email,
        string? code, DateTimeOffset now)
    {
        if (string.IsNullOrEmpty(storedHash))
            return EmailCodeCheck.NoCode;
        if (now >= expiresAt)
            return EmailCodeCheck.Expired;
        if (attempts >= Math.Max(1, maxAttempts))
            return EmailCodeCheck.NoAttemptsLeft;
        if (Normalize(code) is not { } digits)
            return EmailCodeCheck.Wrong;

        var expected = Encoding.ASCII.GetBytes(storedHash);
        var given = Encoding.ASCII.GetBytes(Hash(userId, email, digits));
        return CryptographicOperations.FixedTimeEquals(expected, given) ? EmailCodeCheck.Accepted : EmailCodeCheck.Wrong;
    }

    /// <summary>
    ///     Seconds to wait before sending a code again: a still valid code went to the same address, by the same means, less
    ///     than <paramref name="minimumSeconds" /> ago (double click, slow mail); 0: a new code can go. Another address (typo
    ///     fixed) never waits, nor does an expired code, nor a delay set to 0.
    /// </summary>
    public static int ResendWaitSeconds(PendingEmailCode? pending, string email, VerificationChannel channel, DateTimeOffset now, int minimumSeconds)
    {
        if (pending is null || minimumSeconds <= 0 || pending.Channel != channel || now >= pending.ExpiresAt
            || !string.Equals(pending.Email.Trim(), email.Trim(), StringComparison.OrdinalIgnoreCase))
            return 0;
        var left = pending.SentAt.AddSeconds(minimumSeconds) - now;
        return left <= TimeSpan.Zero ? 0 : (int)Math.Ceiling(left.TotalSeconds);
    }

    /// <summary>Attempts left after a wrong code (0: a new code is needed).</summary>
    public static int AttemptsLeft(int attempts, int maxAttempts) => Math.Max(0, Math.Max(1, maxAttempts) - attempts);

    /// <summary>Address masked for display ("j•••@example.net"): the first letter, then the domain.</summary>
    public static string Mask(string email)
    {
        var at = email.LastIndexOf('@');
        return at <= 0 ? "•••" : $"{email[0]}•••{email[at..]}";
    }

    /// <summary>
    ///     Should the person be invited to verify their address? Only local accounts of the database, except the rescue account (break-glass)
    ///     which is never bothered; an address verified then changed has to be verified again. Without an address, the person is invited to add one (neutral banner: "Email address to confirm").
    /// </summary>
    public static bool MustVerify(AccountKind kind, bool breakGlass, string? email, DateTimeOffset? verifiedAt) =>
        kind == AccountKind.Local && !breakGlass && (string.IsNullOrWhiteSpace(email) || verifiedAt is null);
}
