using System.Collections.Concurrent;
using System.Security.Claims;
using System.Text.Json;

namespace Wilco.Api.Services.Connexion;

/// <summary>
///     Entra ID group overage (pure core, tested): beyond about 200 groups the identity token no longer carries the list but
///     a marker, <c>hasgroups</c> set to true or <c>_claim_names</c> that points to <c>groups</c>. The groups are then read through Microsoft Graph.
/// </summary>
internal static class GroupOverage
{
    public static bool IsOverage(IEnumerable<Claim> claims)
    {
        foreach (var claim in claims)
        {
            if (claim.Type == "hasgroups" && bool.TryParse(claim.Value, out var has) && has)
                return true;
            if (claim.Type == "_claim_names" && NamesGroups(claim.Value))
                return true;
        }

        return false;
    }

    private static bool NamesGroups(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.ValueKind == JsonValueKind.Object && document.RootElement.TryGetProperty("groups", out _);
        }
        catch (JsonException)
        {
            return false;
        }
    }
}

/// <summary>
///     Cache of the groups read through Graph, by provider and person (pure core, tested): duration set by the setting
///     <c>securite.connexion.graph-groupes-cache</c>; a failure is never kept.
/// </summary>
internal sealed class GraphGroupsCache(TimeProvider time)
{
    private readonly ConcurrentDictionary<string, (IReadOnlyList<GraphGroup> Groups, DateTimeOffset Until)> _Entries = new(StringComparer.Ordinal);

    public bool TryGet(string providerId, string userId, out IReadOnlyList<GraphGroup> groups)
    {
        if (_Entries.TryGetValue(Key(providerId, userId), out var entry) && entry.Until > time.GetUtcNow())
        {
            groups = entry.Groups;
            return true;
        }

        groups = [];
        return false;
    }

    public void Set(string providerId, string userId, IReadOnlyList<GraphGroup> groups, TimeSpan ttl)
    {
        var now = time.GetUtcNow();
        foreach (var expired in _Entries.Where(e => e.Value.Until <= now).Select(e => e.Key))
            _Entries.TryRemove(expired, out _);
        _Entries[Key(providerId, userId)] = (groups, now + ttl);
    }

    private static string Key(string providerId, string userId) => providerId + "|" + userId.ToLowerInvariant();
}
