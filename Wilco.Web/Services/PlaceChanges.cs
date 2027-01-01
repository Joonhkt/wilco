using Entities.Interfaces;
using Entities.Models;
using static Entities.Localization.Text;

namespace Wilco.Services;

/// <summary>What the removal of a server ends in the module that serves it.</summary>
/// <param name="Stays">What the module keeps, in words; null: it forgets the server with its secret.</param>
/// <param name="Lines">Of its key, to take off the server.</param>
public sealed record PlaceLeaving(string? Stays, IReadOnlyList<PlaceLineDto> Lines);

/// <summary>Changes of a form that a module may do.</summary>
internal static class PlaceChanges
{
    /// <summary>
    ///     Its approval is asked by the present windows: the passkey by the client of the API (<see cref="ModuleOrderSigner" />), the arming of production here.
    ///     Then it leaves again, once. <paramref name="label" />: what is done, for the window.
    /// </summary>
    public static async Task<ApiResponse<TData>> SendAsync<TData>(IProxmoxApiClient api, IDialogService dialogs, string label, Func<Task<ApiResponse<TData>>> send)
    {
        var answer = await send();
        if (answer.Error?.Code != ApiErrorCodes.DatacenterLocked || await ModuleSigning.ToArmAsync(api, T("ce changement, une fois")) is not { } target)
            return answer;
        return await dialogs.ConfirmAsync(new ConfirmDialogRequest(label, T("La production doit être armée."), T("Continuer"), Target: target)) ? await send() : answer;
    }

    /// <summary>
    ///     Before a removal is confirmed. Null for a server that no module serves, and when the answer does not come: the removal itself says why.
    /// </summary>
    public static async Task<PlaceLeaving?> LeavingAsync(IProxmoxApiClient api, PlaceForm form, string record)
    {
        if ((await api.GetPlaceAsync(form, record)).Data?.Served is not { } served)
            return null;
        if (served.Stays is { } stays)
            return new PlaceLeaving(stays, []);
        var key = served.HasKey ? (await api.AskPlaceKeyAsync(form, new PlaceKeyRequest(PlaceKeyStep.Read, record))).Data : null;
        return new PlaceLeaving(null, key?.Lines ?? []);
    }
}
