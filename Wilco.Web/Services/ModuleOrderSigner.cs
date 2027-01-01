using System.Text.Json;
using Entities.Models;
using Entities.Resources;
using Microsoft.JSInterop;

namespace Wilco.Services;

/// <summary>
///     Order of a page to a module, refused for want of a signature: the one window that shows what the module would do and asks for the passkey.
///     <see cref="ProxmoxApiClient" /> then sends the same request again, whatever page it comes from.
/// </summary>
internal sealed class ModuleOrderSigner(IDialogService dialogs, IJSRuntime js) : IDisposable
{
    // A window that opens answers "no" for the one before it.
    private readonly SemaphoreSlim _Gate = new(1, 1);

    /// <summary>What is to be signed; null: another error, or the passkey of a setting or of an arming, that its own page asks for.</summary>
    public static ModuleToSignDto? ToSign(ErrorDetail? refusal)
    {
        if (refusal is not { Code: ApiErrorCodes.PasskeySignatureRequired, Context: { Length: > 0 } context })
            return null;
        try
        {
            return JsonSerializer.Deserialize<ModuleToSignDto>(context);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>The proof to send with the request; null: given up, or no answer from the passkey.</summary>
    public async Task<ModuleProofDto?> SignAsync(ModuleToSignDto order)
    {
        await _Gate.WaitAsync();
        try
        {
            if (!await dialogs.ConfirmAsync(Messages.Ui_ModuleSign_Title, string.Join('\n', order.Steps), Messages.Ui_ModuleSign_Confirm, icon: "bi-fingerprint"))
                return null;
            var (signature, _) = await PasskeyBrowser.SignAsync(js, order.Challenge);
            return signature is null ? null : new ModuleProofDto { ChallengeId = signature.ChallengeId ?? "", Response = signature.Response ?? "" };
        }
        finally
        {
            _Gate.Release();
        }
    }

    public void Dispose() => _Gate.Dispose();
}
