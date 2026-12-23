using System.Globalization;
using System.Text.Json;

namespace Entities.Services;

/// <summary>
///     Reading of <see cref="JsonElement" /> without exceptions (pure core, tested): missing property, null value or one of another type
///     give null (or false); an element that is not an object never raises one. Two families: strict reading by name
///     (<see cref="Str" />, <see cref="StrOrNum" />, <see cref="Int(JsonElement, string)" />, <see cref="Long(JsonElement, string)" />,
///     <see cref="IsTrue" />) and tolerant reading of an already found value (<see cref="Prop" />, <see cref="Text(JsonElement)" />, <see cref="Long(JsonElement?)" />,
///     <see cref="Int(JsonElement?)" />, <see cref="Double" />, <see cref="Bool(JsonElement?, bool)" />): numbers as text, booleans as 0/1 depending on the version.
/// </summary>
public static class JsonRead
{
    /// <summary>Text of a property; null if missing or if it is not a JSON string.</summary>
    public static string? Str(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    /// <summary>Text of a string or number property (the number as raw text); null otherwise.</summary>
    public static string? StrOrNum(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value)
            ? value.ValueKind switch
            {
                JsonValueKind.String => value.GetString(),
                JsonValueKind.Number => value.GetRawText(),
                _ => null
            }
            : null;

    /// <summary>32-bit integer of a number property; null if missing, not a number or out of range ("5" as text: null).</summary>
    public static int? Int(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value)
        && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number)
            ? number
            : null;

    /// <summary>64-bit integer of a number property; null if missing, not a whole number ("5" as text: null).</summary>
    public static long? Long(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value)
        && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number)
            ? number
            : null;

    /// <summary>True only if the property is the JSON boolean <c>true</c>.</summary>
    public static bool IsTrue(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

    /// <summary>Property of an object; null if the element is not an object, if it is missing or is null.</summary>
    public static JsonElement? Prop(JsonElement? element, string name) =>
        element is { ValueKind: JsonValueKind.Object } value && value.TryGetProperty(name, out var property)
                                                         && property.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined)
            ? property
            : null;

    /// <summary>Goes down property by property; null as soon as a link is missing.</summary>
    public static JsonElement? Path(JsonElement? element, params ReadOnlySpan<string> names)
    {
        foreach (var name in names)
            element = Prop(element, name);
        return element;
    }

    /// <summary>Value as text, whatever its JSON type (string, number, boolean); null for null, object or array.</summary>
    public static string? Text(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.String => element.GetString(),
        JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => element.GetRawText(),
        _ => null
    };

    /// <inheritdoc cref="Text(JsonElement)" />
    public static string? Text(JsonElement? element) => element is { } value ? Text(value) : null;

    /// <summary>64-bit integer of a JSON number (decimal truncated) or of a numeric string; null otherwise.</summary>
    public static long? Long(JsonElement? element) => element switch
    {
        { ValueKind: JsonValueKind.Number } number when number.TryGetInt64(out var integer) => integer,
        { ValueKind: JsonValueKind.Number } number when number.TryGetDouble(out var real) => (long)real,
        { ValueKind: JsonValueKind.String } text when long.TryParse(text.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) => parsed,
        _ => null
    };

    /// <summary>32-bit integer of a value read by <see cref="Long(JsonElement?)" />; null out of range.</summary>
    public static int? Int(JsonElement? element) => Long(element) is { } value and >= int.MinValue and <= int.MaxValue ? (int)value : null;

    /// <summary>Real of a JSON number or of a numeric string (invariant culture); null otherwise.</summary>
    public static double? Double(JsonElement? element) => element switch
    {
        { ValueKind: JsonValueKind.Number } number when number.TryGetDouble(out var real) => real,
        { ValueKind: JsonValueKind.String } text when double.TryParse(text.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) => parsed,
        _ => null
    };

    /// <summary>JSON boolean, 0/1, or text "1", "true", "yes", "on"; <paramref name="fallback" /> if missing or of another type.</summary>
    public static bool Bool(JsonElement? element, bool fallback = false) => element switch
    {
        { ValueKind: JsonValueKind.True } => true,
        { ValueKind: JsonValueKind.False } => false,
        { ValueKind: JsonValueKind.Number } number => number.TryGetDouble(out var value) && value != 0,
        { ValueKind: JsonValueKind.String } text => text.GetString() is "1" or "true" or "yes" or "on",
        _ => fallback
    };

    /// <summary>Items of an array; empty if the element is missing or is not an array.</summary>
    public static IEnumerable<JsonElement> Array(JsonElement? element) =>
        element is { ValueKind: JsonValueKind.Array } array ? array.EnumerateArray() : [];
}
