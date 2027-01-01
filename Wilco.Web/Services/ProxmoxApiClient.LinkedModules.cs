using Entities.Models;

namespace Wilco.Services;

public sealed partial class ProxmoxApiClient
{
    // --- Modules of contract 3 ---

    public Task<ApiResponse<ModulesDto>> GetLinkedModulesAsync(CancellationToken ct = default) => GetAsync<ModulesDto>("/modules", ct);

    public Task<ApiResponse<ModuleDto>> GetLinkedModuleAsync(string id, CancellationToken ct = default) => GetAsync<ModuleDto>($"/modules/{E(id)}", ct);

    public Task<ApiResponse<ModuleDto>> GetLinkedModuleHealthAsync(string id, CancellationToken ct = default) =>
        GetAsync<ModuleDto>($"/modules/{E(id)}/health", ct);

    public Task<ApiResponse<ModuleInvitationDto>> AddModuleAsync(ModuleAddRequest request, string core, CancellationToken ct = default) =>
        PostAsync<ModuleInvitationDto>($"/modules?core={E(core)}", request, ct);

    public Task<ApiResponse<ModuleDto>> AcceptModuleAsync(string id, ModuleAcceptanceRequest request, CancellationToken ct = default) =>
        PostAsync<ModuleDto>($"/modules/{E(id)}/accept", request, ct);

    public Task<ApiResponse<ModuleDto>> RefuseModuleFunctionsAsync(string id, ModuleRefuseRequest request, CancellationToken ct = default) =>
        PostAsync<ModuleDto>($"/modules/{E(id)}/refuse", request, ct);

    public Task<ApiResponse<bool>> RemoveModuleAsync(string id, bool deleteSchedules, CancellationToken ct = default) =>
        SendApiAsync<bool>(() => http.DeleteAsync(Url($"/modules/{E(id)}?schedules={(deleteSchedules ? "delete" : "pause")}"), ct), ct);

    public Task<ApiResponse<ModuleAnswerDto>> CallModuleAsync(ModuleCallRequest request, CancellationToken ct = default) =>
        PostAsync<ModuleAnswerDto>("/modules/call", request, ct);

    public Task<ApiResponse<PasskeyChallengeDto>> ModuleCallChallengeAsync(ModuleCallRequest request, CancellationToken ct = default) =>
        PostAsync<PasskeyChallengeDto>("/modules/call/challenge", request, ct);

    public Task<ApiResponse<PasskeyChallengeDto>> PasskeySettingChallengeAsync(string change, CancellationToken ct = default) =>
        PostAsync<PasskeyChallengeDto>("/me/passkeys/settings/challenge", new PasskeySettingRequest { Change = change }, ct);

    public Task<ApiResponse<bool>> PasskeySettingAsync(PasskeyResponseRequest request, CancellationToken ct = default) =>
        PostAsync<bool>("/me/passkeys/settings", request, ct);

    public Task<ApiResponse<IReadOnlyList<ModuleFreeServerDto>>> GetServersToLinkAsync(string id, CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<ModuleFreeServerDto>>($"/modules/{E(id)}/servers", ct);

    public Task<ApiResponse<IReadOnlyList<ModuleWayBackDto>>> GetWaysBackAsync(string id, CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<ModuleWayBackDto>>($"/modules/{E(id)}/ways-back", ct);

    public Task<ApiResponse<ModulePlaceLinkedDto>> LinkPlaceAsync(ModulePlaceLinkRequest request, CancellationToken ct = default) =>
        PostAsync<ModulePlaceLinkedDto>("/modules/places/link", request, ct);

    public Task<ApiResponse<PlaceOfferDto>> GetPlaceAsync(PlaceForm form, string? record, CancellationToken ct = default) =>
        GetAsync<PlaceOfferDto>(PlaceRoute(form) + (record is null || form.Kind == PlaceFormKind.Docker ? "" : $"?record={E(record)}"), ct);

    public Task<ApiResponse<PlacePrintDto>> ProbePlaceAsync(PlaceForm form, PlaceProbeRequest request, CancellationToken ct = default) =>
        PostAsync<PlacePrintDto>($"{PlaceRoute(form)}/probe", request, ct);

    public Task<ApiResponse<PlaceKeyDto>> AskPlaceKeyAsync(PlaceForm form, PlaceKeyRequest request, CancellationToken ct = default) =>
        PostAsync<PlaceKeyDto>($"{PlaceRoute(form)}/key", request, ct);

    // The guest of a Docker host is its record.
    private static string PlaceRoute(PlaceForm form) => form.Kind switch
    {
        PlaceFormKind.Docker => $"{Docker(form.DatacenterId, form.VmId)}/place",
        PlaceFormKind.HaProxy => "/reverse-proxies/place",
        _ => "/pbs/place"
    };
}
