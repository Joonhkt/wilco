using System.Net;
using System.Text.Json;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     Pure core of the "Client network" block: addresses read from a variable of the client's Semaphore environment, in any of the forms
///     found there ("203.0.113.24", "203.0.113.24, 203.0.113.25", list of texts, list of objects { ip, comment }, NAT rule { public,
///     private }, VPN peer { peer, networks }), and host name of an application address.
/// </summary>
public static class ClientNetworkRules
{
    private static readonly string[] _ValueNames = ["ip", "address", "network", "cidr", "peer", "value", "host"];
    private static readonly string[] _LabelNames = ["comment", "label", "name", "description"];

    /// <summary>Addresses in the <paramref name="variable" /> variable of the extra variables (JSON); empty if it is missing or unreadable.</summary>
    public static IReadOnlyList<ClientNetworkEntryDto> Entries(string? extraVarsJson, string? variable)
    {
        if (string.IsNullOrWhiteSpace(extraVarsJson) || string.IsNullOrWhiteSpace(variable))
            return [];
        try
        {
            using var document = JsonDocument.Parse(extraVarsJson);
            return document.RootElement.ValueKind == JsonValueKind.Object && document.RootElement.TryGetProperty(variable.Trim(), out var value)
                ? Entries(value)
                : [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    /// <summary>Text of a variable (string, number, or list of texts joined by line breaks); null if it is missing or empty.</summary>
    public static string? Text(string? extraVarsJson, string? variable)
    {
        if (string.IsNullOrWhiteSpace(extraVarsJson) || string.IsNullOrWhiteSpace(variable))
            return null;
        try
        {
            using var document = JsonDocument.Parse(extraVarsJson);
            if (document.RootElement.ValueKind != JsonValueKind.Object || !document.RootElement.TryGetProperty(variable.Trim(), out var value))
                return null;
            var text = value.ValueKind switch
            {
                JsonValueKind.String => value.GetString(),
                JsonValueKind.Number => value.GetRawText(),
                JsonValueKind.Array => string.Join('\n', value.EnumerateArray().Where(v => v.ValueKind == JsonValueKind.String).Select(v => v.GetString())),
                _ => null
            };
            return TextRules.NullIfBlank(text);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    ///     Host name of an application address: "https://app.acme.example:8443/app" → "app.acme.example", "app.acme.example" → itself;
    ///     null if it is neither an address nor a name.
    /// </summary>
    public static string? Host(string? urlOrHost)
    {
        var text = urlOrHost?.Trim();
        if (string.IsNullOrEmpty(text))
            return null;
        if (!text.Contains("://", StringComparison.Ordinal))
            text = "https://" + text;
        return Uri.TryCreate(text, UriKind.Absolute, out var uri) && !string.IsNullOrEmpty(uri.Host) && Uri.CheckHostName(uri.Host) != UriHostNameType.Unknown
            ? uri.Host
            : null;
    }

    /// <summary>
    ///     Does the domain point to the client: is a resolved address one of the expected addresses (public IPs, VM IPs), or in
    ///     one of the expected networks ("203.0.113.0/28")? Null: nothing to compare, or nothing resolved.
    /// </summary>
    public static bool? DnsMatches(IReadOnlyCollection<string> resolved, IEnumerable<string> expected)
    {
        var targets = expected.Select(e => e.Trim()).Where(e => e.Length > 0).ToList();
        if (resolved.Count == 0 || targets.Count == 0)
            return null;
        return resolved.Any(address => IPAddress.TryParse(address, out var ip) && targets.Any(target => Contains(target, ip)));
    }

    private static bool Contains(string target, IPAddress ip)
    {
        // A NAT rule ("203.0.113.24:443 → 10.20.30.11:443") counts as its public address.
        var head = target.Split([' ', '→', '>'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? target;
        if (head.Contains('/', StringComparison.Ordinal))
            return IPNetwork.TryParse(head, out var network) && network.Contains(ip);
        var colon = head.LastIndexOf(':');
        if (colon > 0 && head.Count(c => c == ':') == 1)
            head = head[..colon];
        return IPAddress.TryParse(head, out var address) && address.Equals(ip);
    }

    private static List<ClientNetworkEntryDto> Entries(JsonElement value)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.String:
                return
                [
                    .. (value.GetString() ?? "").Split([',', ';', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                        .Select(v => new ClientNetworkEntryDto(v))
                ];
            case JsonValueKind.Array:
                return [.. value.EnumerateArray().SelectMany(Entries)];
            case JsonValueKind.Object:
            {
                var label = Property(value, _LabelNames);
                if (Property(value, ["public"]) is { } outside && Property(value, ["private", "internal"]) is { } inside)
                    return [new ClientNetworkEntryDto($"{outside} → {inside}", label)];
                var entries = new List<ClientNetworkEntryDto>();
                if (Property(value, _ValueNames) is { } main)
                    entries.Add(new ClientNetworkEntryDto(main, label));
                if (value.TryGetProperty("networks", out var networks) && networks.ValueKind == JsonValueKind.Array)
                {
                    entries.AddRange(networks.EnumerateArray().Where(n => n.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(n.GetString()))
                        .Select(n => new ClientNetworkEntryDto(n.GetString()!.Trim(), Messages.ClientChecks_Network_RemoteNetwork)));
                }

                return entries;
            }
            case JsonValueKind.Number:
                return [new ClientNetworkEntryDto(value.GetRawText())];
            default:
                return [];
        }
    }

    private static string? Property(JsonElement value, IEnumerable<string> names) =>
        names.Select(n => value.TryGetProperty(n, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString()?.Trim() : null)
            .FirstOrDefault(v => !string.IsNullOrEmpty(v));
}
