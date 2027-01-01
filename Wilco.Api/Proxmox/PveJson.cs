using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Entities.Services;

namespace Wilco.Api.Proxmox;

/// <summary>
///     Tolerant reading of Proxmox answers: numbers sometimes as strings, booleans as 0/1,
///     properties absent depending on the version, or present with null (the tokens of an account that has none).
/// </summary>
internal static class PveJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        NumberHandling = JsonNumberHandling.AllowReadingFromString, PropertyNameCaseInsensitive = true,
        TypeInfoResolver = new DefaultJsonTypeInfoResolver { Modifiers = { KeepDefaults } }
    };

    /// <summary>A null received for a property that is never null (empty list, empty text) leaves its default value, as if it were absent.</summary>
    private static void KeepDefaults(JsonTypeInfo type)
    {
        foreach (var property in type.Properties)
        {
            if (property.Set is not { } set || property.IsSetNullable || property.PropertyType.IsValueType)
                continue;
            property.Set = (target, value) =>
            {
                if (value is not null)
                    set(target, value);
            };
        }
    }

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
