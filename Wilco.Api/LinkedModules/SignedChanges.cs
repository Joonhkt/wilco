using Entities.Models;
using Entities.Resources;
using Wilco.Api.Auth;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;
using Wilco.Connecteur.Zone.Passkeys;

namespace Wilco.Api.LinkedModules;

/// <summary>
///     Changes that an administrator signs before sending the same write again: the refusal says which one, their passkey signs this very text, and the write
///     then uses the signature up. One is kept for each person, for two minutes.
/// </summary>
internal sealed class SignedChanges(ServicePasskeys passkeys, TimeProvider time)
{
    internal static readonly TimeSpan Lasts = TimeSpan.FromMinutes(2);
    private const int _LongestChange = 2100;

    // Subject of the passkey service: a signature of a setting never passes for one of these, nor the other way round.
    private const string _Subject = "signed-change";
    private readonly Lock _Lock = new();
    private readonly Dictionary<string, Kept> _Asked = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Kept> _Signed = new(StringComparer.Ordinal);

    private sealed record Kept(string Change, DateTimeOffset Until);

    /// <summary>Challenge for an active passkey of this administrator.</summary>
    public async Task<PasskeyChallengeDto> ChallengeAsync(AppUser user, string? change, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(change) || change.Length > _LongestChange)
            throw ApiException.Validation(Messages.Error_Validation_Data);
        var sent = (await passkeys.DefiReglageAsync(user.Id, PasskeyService.IsAdmin(user), _Subject, change, ct)).Valeur ?? throw Refused();
        lock (_Lock)
        {
            Clean(_Asked);
            _Asked[sent.Id] = new Kept(change, time.GetUtcNow() + Lasts);
        }

        return new PasskeyChallengeDto { ChallengeId = sent.Id, Options = sent.Options, Simulated = passkeys.Simule };
    }

    public async Task SignAsync(AppUser user, PasskeyResponseRequest response, CancellationToken ct)
    {
        Kept? asked;
        lock (_Lock)
            _Asked.Remove(response.ChallengeId ?? "", out asked);
        if (asked is null
            || !await passkeys.SignerReglageAsync(response.ChallengeId, response.Response, user.Id, PasskeyService.IsAdmin(user), _Subject, asked.Change, ct))
            throw Refused();
        lock (_Lock)
        {
            Clean(_Signed);
            _Signed[user.Id] = new Kept(asked.Change, time.GetUtcNow() + Lasts);
        }
    }

    /// <summary>Uses up the signature of this person. Not of this very change: refused, and the refusal says what to sign.</summary>
    public void Require(AppUser user, string change)
    {
        Kept? signed;
        lock (_Lock)
            _Signed.Remove(user.Id, out signed);
        if (signed?.Change != change || signed.Until <= time.GetUtcNow())
        {
            throw new ApiException(ApiErrorCodes.PasskeySignatureRequired, Messages.Error_Setting_PasskeySignature, StatusCodes.Status403Forbidden,
                context: change);
        }
    }

    private void Clean(Dictionary<string, Kept> kept)
    {
        var now = time.GetUtcNow();
        foreach (var old in kept.Where(k => k.Value.Until <= now).Select(k => k.Key).ToList())
            kept.Remove(old);
    }

    private static ApiException Refused() => ApiException.Forbidden(Messages.Error_Setting_PasskeySignature);
}
