using Entities.Models;

namespace Entities.Interfaces;

public partial interface IProxmoxApiClient
{
    // --- Rights › "Give rights" wizard and "What does … have access to" ---

    /// <summary>"What does … have access to": <paramref name="principal" /> = "user:&lt;id&gt;", "group:&lt;id&gt;" or the identifier of a person who came through OpenID or the directory.</summary>
    Task<ApiResponse<AccessExplanationDto>> GetAccessExplanationAsync(string principal, CancellationToken ct = default);

    /// <summary>What a VM pool needs to run (storages, networks, ISOs): the wizard's suggestions.</summary>
    Task<ApiResponse<SuggestionsDto>> GetPoolSuggestionsAsync(string datacenterId, string pool, CancellationToken ct = default);
}
