using Entities.Interfaces;
using Entities.Models;
using Entities.Services;
using Microsoft.JSInterop;
using static Entities.Localization.Text;

namespace Wilco.Services;

/// <summary>
///     Passkey asked outside an arming window: the console or the backup files of a VM of a production, turning off production arming by passkey
///     in Settings, or a mandate given to an API key.
/// </summary>
internal static class PasskeyBrowser
{
    /// <summary>
    ///     Signs what <paramref name="challenge" /> asks and sends the answer to its door: null if it can be opened (nothing to sign included), otherwise why
    ///     not.
    /// </summary>
    public static async Task<ErrorDetail?> SignOpeningAsync(IJSRuntime js, Task<ApiResponse<PasskeyChallengeDto>> challenge,
        Func<PasskeyResponseRequest, Task<ApiResponse<PasskeyOpeningDto>>> answer)
    {
        var asked = await challenge;
        if (!asked.Success)
            return asked.Error ?? Unsigned(T("La passkey n'a pas répondu."));
        if (asked.Data is not { } defi)
            return null;
        var (signature, error) = await SignAsync(js, defi);
        if (signature is null)
            return error;
        var opened = await answer(signature);
        return opened.Success ? null : opened.Error ?? Unsigned(T("La passkey n'a pas répondu."));
    }

    /// <summary>Signature that turns off production arming by passkey, asked by the browser; without it, why (nothing has changed).</summary>
    public static async Task<(PasskeyResponseRequest? Signature, ErrorDetail? Error)> SignArmingOffAsync(IProxmoxApiClient api, IJSRuntime js)
    {
        var challenge = await api.ProductionPasskeyOffChallengeAsync();
        return challenge.Data is { } defi ? await SignAsync(js, defi) : (null, challenge.Error ?? NoAnswer);
    }

    /// <summary>Signature that takes this datacenter (or PBS server) out of production, asked by the browser; without it, why (nothing has changed).</summary>
    public static async Task<(PasskeyResponseRequest? Signature, ErrorDetail? Error)> SignLeavingProductionAsync(IProxmoxApiClient api, IJSRuntime js, string datacenterId)
    {
        var challenge = await api.PasskeyProtectionChallengeAsync(datacenterId);
        return challenge.Data is { } defi ? await SignAsync(js, defi) : (null, challenge.Error ?? NoAnswer);
    }

    /// <summary>Signature of this challenge, asked by the browser; without it, why.</summary>
    public static async Task<(PasskeyResponseRequest? Signature, ErrorDetail? Error)> SignAsync(IJSRuntime js, PasskeyChallengeDto defi)
    {
        try
        {
            var outcome = PasskeyOutcome.Parse(await js.InvokeAsync<string>("passkeyHelper.get", defi.Options));
            return outcome.Ok
                ? (new PasskeyResponseRequest { ChallengeId = defi.ChallengeId, Response = outcome.Response }, null)
                : (null, Unsigned(outcome.Cancelled ? T("Passkey annulée : rien n'a changé.")
                    : outcome.Error == "Unsupported" ? T("Ce navigateur ne gère pas les passkeys.") : T("La passkey n'a pas répondu.")));
        }
        catch (JSException)
        {
            return (null, Unsigned(T("Passkey indisponible dans ce navigateur.")));
        }
    }

    internal static ErrorDetail NoAnswer => Unsigned(T("La passkey n'a pas répondu."));

    private static ErrorDetail Unsigned(string message) => new() { Code = ApiErrorCodes.InvalidState, Message = message };
}
