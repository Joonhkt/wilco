using System.Text.Json;
using Entities.Models;

namespace Wilco.Api.Proxmox;

/// <summary>
///     Targets of the web links of an access point (pure core, tested): the nodes of a cluster with their IP (GET /cluster/status), the datastores
///     of a PBS (GET /admin/datastore). They are computed once, when the access point is added, then kept in the database (JSON).
/// </summary>
internal static class WebLinkTargets
{
    private static readonly JsonSerializerOptions _Json = new(JsonSerializerDefaults.Web);

    /// <summary>Cluster nodes by name (a standalone node included), with the IP the cluster gives for their direct interface.</summary>
    public static IReadOnlyList<WebLinkTargetDto> Nodes(IEnumerable<PveClusterStatusItem> status) =>
        status
            .Where(s => s.Type == "node" && !string.IsNullOrWhiteSpace(s.Name))
            .GroupBy(s => s.Name!.Trim(), StringComparer.Ordinal)
            .Select(g => new WebLinkTargetDto(g.Key, g.Select(s => s.Ip?.Trim()).FirstOrDefault(ip => !string.IsNullOrEmpty(ip))))
            .OrderBy(t => t.Name, StringComparer.Ordinal)
            .ToList();

    /// <summary>Datastores of the PBS server, by name, without duplicates.</summary>
    public static IReadOnlyList<WebLinkTargetDto> Datastores(IEnumerable<string> stores) =>
        stores
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Select(s => s.Trim())
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .Select(s => new WebLinkTargetDto(s))
            .ToList();

    public static string Serialize(IReadOnlyList<WebLinkTargetDto> targets) => JsonSerializer.Serialize(targets, _Json);

    /// <summary>Targets kept in the database; an unreadable JSON gives an empty list (the links are regenerated on demand).</summary>
    public static IReadOnlyList<WebLinkTargetDto> Deserialize(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return [];
        try
        {
            return JsonSerializer.Deserialize<List<WebLinkTargetDto>>(json, _Json)?.Where(t => !string.IsNullOrWhiteSpace(t.Name)).ToList() ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }
}
