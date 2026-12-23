using System.Globalization;
using System.Text.Json;

namespace Entities.Services;

/// <summary>Expiry of a datacenter's API token (pure core): "user@realm!name" and the "expire" field (Unix seconds, 0 or missing: never).</summary>
public static class TokenExpiryRules
{
    /// <summary>User and name of the token from its full identifier; null if the identifier does not have the "user@realm!name" shape.</summary>
    public static (string User, string Name)? Parse(string? tokenId)
    {
        if (tokenId is null || tokenId.IndexOf('!', StringComparison.Ordinal) is not (> 0 and var bang) || bang == tokenId.Length - 1 || !tokenId[..bang].Contains('@', StringComparison.Ordinal))
            return null;
        return (tokenId[..bang], tokenId[(bang + 1)..]);
    }

    /// <summary>
    ///     Expiry date read in the response of GET /access/users/{user}/token/{nom}; null if the token never expires or if nothing is
    ///     readable.
    /// </summary>
    public static DateTimeOffset? Expiry(JsonElement data)
    {
        if (data.ValueKind != JsonValueKind.Object || !data.TryGetProperty("expire", out var expire))
            return null;
        var seconds = expire.ValueKind switch
        {
            JsonValueKind.Number when expire.TryGetInt64(out var n) => n,
            JsonValueKind.String when long.TryParse(expire.GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out var n) => n,
            _ => 0
        };
        return seconds > 0 ? DateTimeOffset.FromUnixTimeSeconds(seconds) : null;
    }

    /// <summary>The token expires in less than <paramref name="days" /> days (or has already expired).</summary>
    public static bool Soon(DateTimeOffset expiry, DateTimeOffset now, int days) => expiry - now < TimeSpan.FromDays(days);
}
