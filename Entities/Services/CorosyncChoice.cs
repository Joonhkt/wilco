using System.Globalization;

namespace Entities.Services;

/// <summary>
///     Choice of the "Add the link" dialog, sent back to the API as is (<c>HealthFixDto.Shown</c>): "network|node=address;node=address",
///     nodes in order. The API reads it back and revalidates everything (network still common, each address, reply from the other nodes).
/// </summary>
public static class CorosyncChoice
{
    public static string Format(string network, IReadOnlyDictionary<string, string> addresses)
    {
        ArgumentNullException.ThrowIfNull(addresses);
        return string.Create(CultureInfo.InvariantCulture,
            $"{network.Trim()}|{string.Join(';', addresses.OrderBy(a => a.Key, StringComparer.Ordinal).Select(a => $"{a.Key}={a.Value.Trim()}"))}");
    }

    /// <summary>Network and addresses per node; null if the text does not have this shape (unreadable network, duplicate node, empty entry).</summary>
    public static (string Network, IReadOnlyDictionary<string, string> Addresses)? Parse(string? shown)
    {
        var parts = (shown ?? "").Split('|');
        if (parts.Length != 2 || NetworkAddress.NetworkOf(parts[0]) is not { } network || network != parts[0].Trim())
            return null;
        var addresses = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var entry in parts[1].Split(';'))
        {
            var pair = entry.Split('=');
            if (pair.Length != 2 || pair[0].Trim().Length == 0 || !addresses.TryAdd(pair[0].Trim(), pair[1].Trim()))
                return null;
        }
        return (network, addresses);
    }
}
