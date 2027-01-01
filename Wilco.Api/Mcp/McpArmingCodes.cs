using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Entities.Validation;
using Wilco.Api.Auth;
using Wilco.Api.Services;
using static Entities.Localization.Text;

namespace Wilco.Api.Mcp;

/// <summary>
///     Arming codes typed in the MCP client: in memory only (never in the database, never in a log), one per request,
///     read and modified under a lock (a code is only used once, never more attempts than allowed even with two simultaneous answers). Validity and
///     attempts: the settings of the screen's "Code to copy to arm". Wrong attempts count for the key, not for the code: a new
///     code (new tool call) starts from the key's count. After too many wrong attempts, no more code for this request nor for this key
///     until the request expires (the link remains); the right code resets the key's count to zero. A second count, over 24 hours, is
///     reset neither by a right code nor by the end of a block: a key never gets more wrong attempts per day than the setting.
/// </summary>
internal sealed class McpArmingCodes(ISettingsService settings, TimeProvider time)
{
    private readonly Dictionary<string, McpArmingCodePending> _Pending = new(StringComparer.Ordinal);
    private readonly Dictionary<long, DateTimeOffset> _Barred = [];

    /// <summary>Wrong attempts of each key, and until when they count (expiry of the targeted request, otherwise the validity of a code).</summary>
    private readonly Dictionary<long, (int Count, DateTimeOffset Until)> _Failures = [];

    /// <summary>Wrong attempts of each key over 24 hours from the first one.</summary>
    private readonly Dictionary<long, (int Count, DateTimeOffset Until)> _Daily = [];
    private readonly Lock _Lock = new();

    private static readonly TimeSpan _Day = TimeSpan.FromHours(24);

    public int MaxAttempts => (int)Math.Max(1, settings.GetInteger(SecuritySettings.ArmingCodeAttempts));

    public TimeSpan Validity => TimeSpan.FromSeconds(Math.Max(30, settings.GetInteger(SecuritySettings.ArmingCodeSeconds)));

    /// <summary>
    ///     New code for this request, this key and this person; a code still pending for the same request is forgotten. It already
    ///     carries the key's wrong attempts.
    /// </summary>
    public McpArmingCodePending Start(TokenArmingRequestDto request, long tokenId, string userId)
    {
        var now = time.GetUtcNow();
        lock (_Lock)
        {
            Purge(now);
            var pending = new McpArmingCodePending(Guid.NewGuid().ToString("N"), request.Id, tokenId, userId, ArmingCode.Generate(), now + Validity,
                AttemptsOf(tokenId, now));
            foreach (var same in _Pending.Where(p => p.Value.RequestId == request.Id).Select(p => p.Key).ToList())
                _Pending.Remove(same);
            _Pending[pending.ChallengeId] = pending;
            return pending;
        }
    }

    /// <summary>No more code for this key (too many wrong attempts, all requests included) until the end of the block.</summary>
    public bool KeyBarred(long tokenId)
    {
        lock (_Lock)
            return AttemptsOf(tokenId, time.GetUtcNow()) >= MaxAttempts;
    }

    /// <summary>No more code for this request (too many wrong attempts) until it expires.</summary>
    public bool IsBarred(long requestId)
    {
        lock (_Lock)
            return _Barred.TryGetValue(requestId, out var until) && until > time.GetUtcNow();
    }

    /// <summary>Answer of the person (null: declined or closed); returns the outcome and the code concerned (its request, its attempts).</summary>
    public (McpArmingCodeOutcome Outcome, McpArmingCodePending? Pending) Answer(string challengeId, long tokenId, string userId, string? answer,
        DateTimeOffset requestExpiry)
    {
        var now = time.GetUtcNow();
        lock (_Lock)
        {
            // Wrong attempts of the key made on another code in the meantime: counted on this one too.
            var found = _Pending.GetValueOrDefault(challengeId) is { } pending
                ? pending with { Attempts = Math.Max(pending.Attempts, AttemptsOf(pending.TokenId, now)) }
                : null;
            var (outcome, kept) = McpArmingCodeRules.Answer(found, tokenId, userId, answer, now, MaxAttempts);
            if (outcome == McpArmingCodeOutcome.Unknown)
                return (outcome, null);
            if (kept is null)
                _Pending.Remove(challengeId);
            else
                _Pending[challengeId] = kept;
            var until = requestExpiry > now ? requestExpiry : now + Validity;
            switch (outcome)
            {
                case McpArmingCodeOutcome.Wrong:
                    CountToday(tokenId, now);
                    Fail(tokenId, kept!.Attempts, until);
                    break;
                case McpArmingCodeOutcome.TooMany:
                    // Already at the limit: refused without comparing, nothing more to count.
                    if (found!.Attempts < MaxAttempts)
                        CountToday(tokenId, now);
                    _Barred[found!.RequestId] = until;
                    Fail(tokenId, MaxAttempts, until);
                    break;
                case McpArmingCodeOutcome.Granted:
                    _Failures.Remove(tokenId);
                    break;
            }

            return (outcome, kept ?? found);
        }
    }

    /// <summary>The pending question (its request), without counting anything; null if it does not exist.</summary>
    public McpArmingCodePending? Find(string challengeId)
    {
        lock (_Lock)
            return _Pending.GetValueOrDefault(challengeId);
    }

    public void Drop(string challengeId)
    {
        lock (_Lock)
            _Pending.Remove(challengeId);
    }

    /// <summary>Wrong attempts of the key still counted (under lock).</summary>
    private int FailuresOf(long tokenId, DateTimeOffset now) =>
        _Failures.TryGetValue(tokenId, out var failures) && failures.Until > now ? failures.Count : 0;

    /// <summary>
    ///     Attempts already used by the key on a new code (under lock): its recent wrong ones, or more if the day leaves it fewer than a code
    ///     normally allows.
    /// </summary>
    private int AttemptsOf(long tokenId, DateTimeOffset now)
    {
        var recent = FailuresOf(tokenId, now);
        if (settings.GetInteger(SecuritySettings.ArmingCodeDayAttempts) is not (> 0 and var cap))
            return recent;
        var today = _Daily.TryGetValue(tokenId, out var daily) && daily.Until > now ? daily.Count : 0;
        return (int)Math.Max(recent, MaxAttempts - Math.Max(0, cap - today));
    }

    /// <summary>One more wrong attempt of the key over 24 hours (under lock).</summary>
    private void CountToday(long tokenId, DateTimeOffset now) =>
        _Daily[tokenId] = _Daily.TryGetValue(tokenId, out var daily) && daily.Until > now ? (daily.Count + 1, daily.Until) : (1, now + _Day);

    /// <summary>Key's count raised to <paramref name="count" />, kept at least until <paramref name="until" /> (under lock).</summary>
    private void Fail(long tokenId, int count, DateTimeOffset until)
    {
        var known = _Failures.GetValueOrDefault(tokenId);
        _Failures[tokenId] = (Math.Max(known.Count, count), known.Until > until ? known.Until : until);
    }

    private void Purge(DateTimeOffset now)
    {
        foreach (var expired in _Pending.Where(p => p.Value.ExpiresAt <= now).Select(p => p.Key).ToList())
            _Pending.Remove(expired);
        foreach (var ended in _Barred.Where(b => b.Value <= now).Select(b => b.Key).ToList())
            _Barred.Remove(ended);
        foreach (var ended in _Failures.Where(f => f.Value.Until <= now).Select(f => f.Key).ToList())
            _Failures.Remove(ended);
        foreach (var ended in _Daily.Where(f => f.Value.Until <= now).Select(f => f.Key).ToList())
            _Daily.Remove(ended);
    }
}

/// <summary>Sending the arming code to the person, outside the MCP client: never through a channel that a key reads (neither tool response nor log).</summary>
public interface IMcpArmingCodeSender
{
    /// <summary>Sends the code; false if it could not go out (mail service not configured): the request link is then the only way left.</summary>
    Task<bool> SendAsync(AppUser owner, string code, string what, int seconds, CancellationToken ct);
}

/// <summary>
///     Code by mail to the person's address AND in their wilco bell (never Teams: shared channel); the notification log
///     masks the code, the bell only keeps it in memory and only shows it to the person in session (never to a key).
/// </summary>
internal sealed class MailMcpArmingCodeSender(INotificationService notifications, BellNotices bell) : IMcpArmingCodeSender
{
    public async Task<bool> SendAsync(AppUser owner, string code, string what, int seconds, CancellationToken ct)
    {
        bell.AddArmingCode(owner.Id, code, what, seconds);
        await notifications.SendToUserAsync(owner.Email,
            () => new NotificationText(Messages.Mcp_ArmingCode_MailSubject, F(Messages.Mcp_ArmingCode_MailBody, code, what, seconds)),
            null, owner, hidden: code);
        // The bell is enough: the person reads their code even without a configured mail service.
        return true;
    }
}
