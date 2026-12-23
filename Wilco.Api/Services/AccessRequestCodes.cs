using System.Globalization;
using Entities.Models;
using Entities.Resources;
using Entities.Settings;
using Entities.Validation;
using Wilco.Api.Exceptions;

namespace Wilco.Api.Services;

/// <summary>
///     4-digit code to accept an access request (giving admin): same rules as the "Code to copy
///     to arm" ("Code to copy to arm", "Validity" and "Allowed errors" settings of Settings › Security). In memory
///     only, never in a log; one code per request and per admin, read and changed under a lock (single use, never more attempts than
///     allowed). Disabled in Settings: a simple click.
/// </summary>
internal sealed class AccessRequestCodes(ISettingsService settings, TimeProvider time)
{
    private readonly Dictionary<(string RequestId, string UserId), Pending> _Codes = [];
    private readonly Lock _Lock = new();

    private bool Required => settings.GetBoolean(SecuritySettings.ArmingCodeRequired);

    private int MaxAttempts => (int)Math.Max(1, settings.GetInteger(SecuritySettings.ArmingCodeAttempts));

    private TimeSpan Validity => TimeSpan.FromSeconds(Math.Max(30, settings.GetInteger(SecuritySettings.ArmingCodeSeconds)));

    /// <summary>New code for this admin and this request (the old one is forgotten); <c>Required = false</c> if the setting is disabled.</summary>
    public ArmingChallengeDto Start(string requestId, string userId)
    {
        if (!Required)
            return new ArmingChallengeDto { Required = false };
        var now = time.GetUtcNow();
        var pending = new Pending(Guid.NewGuid().ToString("N"), ArmingCode.Generate(), now + Validity);
        lock (_Lock)
        {
            foreach (var expired in _Codes.Where(c => c.Value.ExpiresAt <= now).Select(c => c.Key).ToList())
                _Codes.Remove(expired);
            _Codes[(requestId, userId)] = pending;
        }

        return new ArmingChallengeDto { Required = true, ChallengeId = pending.Id, Code = pending.Code, ExpiresAt = pending.ExpiresAt };
    }

    /// <summary>Checks the copied code (single use); refuses with the same error codes as arming (wrong, expired, to be requested again).</summary>
    public void Verify(string requestId, string userId, ArmRequest? request)
    {
        if (!Required)
            return;
        var key = (requestId, userId);
        lock (_Lock)
        {
            if (request?.ChallengeId is not { Length: > 0 } challengeId || !_Codes.TryGetValue(key, out var pending) || pending.Id != challengeId)
                throw ApiException.ArmingCode(ApiErrorCodes.ArmingCodeRequired, Messages.Error_Arming_CodeRequired);
            if (pending.ExpiresAt <= time.GetUtcNow())
            {
                _Codes.Remove(key);
                throw ApiException.ArmingCode(ApiErrorCodes.ArmingCodeExpired, Messages.Error_Arming_CodeExpired);
            }

            if (!string.Equals(ArmingCode.Normalize(request.Code), pending.Code, StringComparison.Ordinal))
            {
                var attempts = pending.Attempts + 1;
                if (attempts >= MaxAttempts)
                {
                    _Codes.Remove(key);
                    throw ApiException.ArmingCode(ApiErrorCodes.ArmingCodeExpired, Messages.Error_Arming_CodeTooMany);
                }

                _Codes[key] = pending with { Attempts = attempts };
                throw ApiException.ArmingCode(ApiErrorCodes.ArmingCodeWrong, string.Format(CultureInfo.CurrentCulture, Messages.Error_Arming_CodeWrong, MaxAttempts - attempts));
            }

            _Codes.Remove(key);
        }
    }

    private sealed record Pending(string Id, string Code, DateTimeOffset ExpiresAt, int Attempts = 0)
    {
        /// <summary>Never the code in a log or a trace.</summary>
        public override string ToString() => $"Code d'accès {Id} ({Attempts} essais faux)";
    }
}
