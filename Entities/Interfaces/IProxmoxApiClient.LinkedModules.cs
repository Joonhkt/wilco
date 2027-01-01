using Entities.Models;

namespace Entities.Interfaces;

/// <summary>
///     Modules of contract 3, behind the tunnel. After <see cref="ApiErrorCodes.PasskeySignatureRequired" />, the person signs and the same call is sent
///     again: through <see cref="PasskeySettingChallengeAsync" /> with the context of the refusal, or <see cref="ModuleCallChallengeAsync" /> without one.
/// </summary>
public partial interface IProxmoxApiClient
{
    Task<ApiResponse<ModulesDto>> GetLinkedModulesAsync(CancellationToken ct = default);
    Task<ApiResponse<ModuleDto>> GetLinkedModuleAsync(string id, CancellationToken ct = default);

    /// <summary>The module, after asking it for the health of its places (10 s at most).</summary>
    Task<ApiResponse<ModuleDto>> GetLinkedModuleHealthAsync(string id, CancellationToken ct = default);

    /// <summary>Adds or replaces a module; <paramref name="core" />: https address of wilco as seen by the admin.</summary>
    Task<ApiResponse<ModuleInvitationDto>> AddModuleAsync(ModuleAddRequest request, string core, CancellationToken ct = default);

    /// <summary>The module comes back under its new identifier if it was just linked.</summary>
    Task<ApiResponse<ModuleDto>> AcceptModuleAsync(string id, ModuleAcceptanceRequest request, CancellationToken ct = default);

    Task<ApiResponse<ModuleDto>> RefuseModuleFunctionsAsync(string id, ModuleRefuseRequest request, CancellationToken ct = default);

    /// <summary>Cancels an invitation or removes a linked module; its schedules are paused unless <paramref name="deleteSchedules" />.</summary>
    Task<ApiResponse<bool>> RemoveModuleAsync(string id, bool deleteSchedules, CancellationToken ct = default);

    Task<ApiResponse<ModuleAnswerDto>> CallModuleAsync(ModuleCallRequest request, CancellationToken ct = default);

    /// <summary>What the passkey signs for this exact call.</summary>
    Task<ApiResponse<PasskeyChallengeDto>> ModuleCallChallengeAsync(ModuleCallRequest request, CancellationToken ct = default);

    /// <summary><paramref name="change" />: the context of the refusal.</summary>
    Task<ApiResponse<PasskeyChallengeDto>> PasskeySettingChallengeAsync(string change, CancellationToken ct = default);

    /// <summary>Keeps the signature for 2 minutes: the same change, once.</summary>
    Task<ApiResponse<bool>> PasskeySettingAsync(PasskeyResponseRequest request, CancellationToken ct = default);

    /// <summary>Servers of the product of this module that no module serves and that the person may change.</summary>
    Task<ApiResponse<IReadOnlyList<ModuleFreeServerDto>>> GetServersToLinkAsync(string id, CancellationToken ct = default);

    /// <summary>How to give back to wilco each server that this module serves.</summary>
    Task<ApiResponse<IReadOnlyList<ModuleWayBackDto>>> GetWaysBackAsync(string id, CancellationToken ct = default);

    /// <summary>Links a server that wilco reaches itself to a place of its module. <see cref="ModuleErrorCodes.PlaceUnproven" />: a person compares them first.</summary>
    Task<ApiResponse<ModulePlaceLinkedDto>> LinkPlaceAsync(ModulePlaceLinkRequest request, CancellationToken ct = default);

    /// <summary>Who keeps the server of a form, or who may keep a new one (<paramref name="record" /> null).</summary>
    Task<ApiResponse<PlaceOfferDto>> GetPlaceAsync(PlaceForm form, string? record, CancellationToken ct = default);

    /// <summary>What answers at an address, read by the module: a person compares it.</summary>
    Task<ApiResponse<PlacePrintDto>> ProbePlaceAsync(PlaceForm form, PlaceProbeRequest request, CancellationToken ct = default);

    /// <summary>The key with which a module opens a server.</summary>
    Task<ApiResponse<PlaceKeyDto>> AskPlaceKeyAsync(PlaceForm form, PlaceKeyRequest request, CancellationToken ct = default);
}
