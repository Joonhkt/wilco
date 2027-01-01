using Entities.Interfaces;
using Entities.Models;
using Entities.Services;
using Microsoft.JSInterop;
using static Entities.Localization.Text;

namespace Wilco.Services;

/// <summary>Writes of the Modules pages: when the API asks for a passkey, the person signs and the same write is sent again, once.</summary>
internal static class ModuleSigning
{
    /// <summary>Accept or remove a module: the refusal holds the change to sign.</summary>
    public static async Task<ApiResponse<T>> SendAsync<T>(IProxmoxApiClient api, IJSRuntime js, Func<Task<ApiResponse<T>>> write)
    {
        var answer = await write();
        if (answer.Error is not { Code: ApiErrorCodes.PasskeySignatureRequired, Context: { Length: > 0 } change })
            return answer;
        var (signature, error) = await SignAsync(js, await api.PasskeySettingChallengeAsync(change));
        if (signature is null)
            return ApiResponse<T>.Fail(error!);
        var kept = await api.PasskeySettingAsync(signature);
        return kept.Success ? await write() : ApiResponse<T>.Fail(kept.Error ?? answer.Error);
    }

    /// <summary>
    ///     The production to arm for a change outside Proxmox: a backup server where no datacenter is one, like the API counts them; null: none is declared.
    ///     With <paramref name="server" />, that datacenter or that backup server only, unless it is a test: what is locked is then the place of the module.
    /// </summary>
    public static async Task<OperationTarget?> ToArmAsync(IProxmoxApiClient api, string scope, string? server = null)
    {
        var all = (await api.GetDatacentersAsync()).Data ?? [];
        if (server is not null || all.All(d => d.Protection != DatacenterProtection.Production))
        {
            IReadOnlyList<DatacenterDto> both = [.. all, .. (await api.GetPbsServersAsync()).Data ?? []];
            all = both.FirstOrDefault(d => d.Id == server && d.Protection == DatacenterProtection.Production) is { } itself ? [itself] : both;
        }

        return ProductionArmingRules.ToArm(all, d => d.Protection) is [var first, ..]
            ? new OperationTarget(new DatacenterRef(first.Id, first.Name, first.Protection), scope, first.Kind)
            : null;
    }

    /// <summary>Order to a module: its signature is for this place, this function and these arguments only.</summary>
    public static async Task<ApiResponse<ModuleAnswerDto>> CallAsync(IProxmoxApiClient api, IJSRuntime js, ModuleCallRequest request)
    {
        var answer = await OrderAsync(api, request);
        if (answer.Error is not { Code: ApiErrorCodes.PasskeySignatureRequired })
            return answer;
        var (signature, error) = await SignAsync(js, await api.ModuleCallChallengeAsync(request));
        return signature is null
            ? ApiResponse<ModuleAnswerDto>.Fail(error!)
            : await OrderAsync(api, request with { Proof = new ModuleProofDto { ChallengeId = signature.ChallengeId ?? "", Response = signature.Response ?? "" } });
    }

    /// <summary>An answer lost on the way: the order may have started, as when the module itself is cut.</summary>
    private static async Task<ApiResponse<ModuleAnswerDto>> OrderAsync(IProxmoxApiClient api, ModuleCallRequest request)
    {
        var answer = await api.CallModuleAsync(request);
        return answer.Error is { Code: ApiErrorCodes.TransportError } lost
            ? ApiResponse<ModuleAnswerDto>.Fail(lost with { Code = ModuleErrorCodes.OutcomeUnknown, Message = T("Réponse perdue : personne ne sait comment l'action a fini.") })
            : answer;
    }

    private static async Task<(PasskeyResponseRequest? Signature, ErrorDetail? Error)> SignAsync(IJSRuntime js, ApiResponse<PasskeyChallengeDto> challenge) =>
        challenge.Data is { } asked ? await PasskeyBrowser.SignAsync(js, asked) : (null, challenge.Error ?? PasskeyBrowser.NoAnswer);
}
