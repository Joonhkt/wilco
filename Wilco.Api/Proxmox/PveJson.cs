using System.Text.Json;
using System.Text.Json.Serialization;
using Entities.Services;

namespace Wilco.Api.Proxmox;

/// <summary>
///     Tolerant reading of Proxmox answers: numbers sometimes as strings, booleans as 0/1,
///     properties absent depending on the version.
/// </summary>
internal static class PveJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        NumberHandling = JsonNumberHandling.AllowReadingFromString, PropertyNameCaseInsensitive = true
    };

    /// <summary>Value of a property as text, whatever its JSON type (QEMU/LXC config).</summary>
    public static string? Text(JsonElement element) => JsonRead.Text(element);

    /// <summary>Objects of an array; empty if the element is not an array, entries that are not objects are discarded.</summary>
    public static IEnumerable<JsonElement> Objects(JsonElement array) =>
        array.ValueKind == JsonValueKind.Array ? array.EnumerateArray().Where(i => i.ValueKind == JsonValueKind.Object) : [];

    /// <summary>Configuration QEMU/LXC (valeurs heterogenes) en dictionnaire texte.</summary>
    public static Dictionary<string, string> TextMap(JsonElement element)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (element.ValueKind != JsonValueKind.Object)
            return map;
        foreach (var property in element.EnumerateObject())
        {
            if (Text(property.Value) is { } value)
                map[property.Name] = value;
        }

        return map;
    }
}
