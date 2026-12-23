using System.Security.Cryptography;
using System.Text;
using Entities.Validation;

namespace Entities.Services;

/// <summary>Outcome of an arming code entered in the MCP client (Claude Code).</summary>
public enum McpArmingCodeOutcome
{
    /// <summary>Right code: the request is granted, as with "Allow".</summary>
    Granted,

    /// <summary>Wrong code, tries remain: the question is asked again.</summary>
    Wrong,

    /// <summary>Last try wrong: refusal, no more code for this request (the link remains).</summary>
    TooMany,

    /// <summary>Code expired: back to the request link.</summary>
    Expired,

    /// <summary>Question refused or closed in the client: back to the request link.</summary>
    Declined,

    /// <summary>Unknown question, or from another key or person: back to the link, nothing is counted.</summary>
    Unknown
}

/// <summary>Pending code: the arming request, the key and the person it is bound to, its expiry, its wrong tries.</summary>
public sealed record McpArmingCodePending(string ChallengeId, long RequestId, long TokenId, string UserId, string Code, DateTimeOffset ExpiresAt, int Attempts = 0)
{
    /// <summary>Never the code in a log or a trace (a record would write it).</summary>
    public override string ToString() => $"Code d'armement {ChallengeId} (demande n° {RequestId}, {Attempts} essais faux)";
}

/// <summary>
///     Arming of an MCP key by a 4-digit code entered in the client ("4-digit code"): the MCP client asks the person for the code
///     (elicitation, never the model), wilco sent it elsewhere (email); same rules as the "Code to copy to arm" of the screen
///     (single use, validity and tries from Settings). The code is bound to only one request, one key and one person.
/// </summary>
public static class McpArmingCodeRules
{
    /// <summary>Prefix of the state returned to the client (MRTR): only the question identifier appears in it, never the code.</summary>
    public const string StatePrefix = "wilco-arming:";

    private static readonly System.Buffers.SearchValues<char> _Hex = System.Buffers.SearchValues.Create("0123456789abcdef");

    /// <summary>Key of the question in the server-to-client request.</summary>
    public const string InputKey = "arming_code";

    /// <summary>Field of the form requested from the client.</summary>
    public const string CodeField = "code";

    public static string State(string challengeId) => StatePrefix + challengeId;

    /// <summary>Question identifier carried by the state returned by the client; null for another state or a tampered one.</summary>
    public static string? ChallengeOf(string? state) =>
        state is { Length: > 0 } s && s.StartsWith(StatePrefix, StringComparison.Ordinal) && s.Length - StatePrefix.Length is > 0 and <= 64
                                   && s.AsSpan(StatePrefix.Length).IndexOfAnyExcept(_Hex) < 0
            ? s[StatePrefix.Length..]
            : null;

    /// <summary>
    ///     One answer: <paramref name="answer" /> null when the person refused or closed the question. Returns the outcome and the code to keep
    ///     (null: forgotten, single use; a counted wrong one keeps it with one more try).
    /// </summary>
    public static (McpArmingCodeOutcome Outcome, McpArmingCodePending? Kept) Answer(McpArmingCodePending? pending, long tokenId, string userId, string? answer,
        DateTimeOffset now, int maxAttempts)
    {
        if (pending is null || pending.TokenId != tokenId || !string.Equals(pending.UserId, userId, StringComparison.Ordinal))
            return (McpArmingCodeOutcome.Unknown, pending);
        if (pending.ExpiresAt <= now)
            return (McpArmingCodeOutcome.Expired, null);
        if (answer is null)
            return (McpArmingCodeOutcome.Declined, null);
        // No more tries allowed (wrong tries of the key, including on another code): refusal before any comparison, even of the right code.
        if (pending.Attempts >= Math.Max(1, maxAttempts))
            return (McpArmingCodeOutcome.TooMany, null);
        if (Same(ArmingCode.Normalize(answer), pending.Code))
            return (McpArmingCodeOutcome.Granted, null);
        var attempts = pending.Attempts + 1;
        return attempts >= Math.Max(1, maxAttempts)
            ? (McpArmingCodeOutcome.TooMany, null)
            : (McpArmingCodeOutcome.Wrong, pending with { Attempts = attempts });
    }

    /// <summary>Tries still allowed on this code.</summary>
    public static int Left(McpArmingCodePending pending, int maxAttempts) => Math.Max(0, Math.Max(1, maxAttempts) - pending.Attempts);

    /// <summary>Constant-time comparison: the duration does not tell how many digits are right.</summary>
    private static bool Same(string typed, string code) =>
        CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(typed), Encoding.ASCII.GetBytes(code));
}
