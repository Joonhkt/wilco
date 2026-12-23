using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Wilco.Api.Middleware;

/// <summary>
///     Enumeration of a request body: a number with no value in the enumeration ("size = 9", "-1") is refused, instead of being
///     accepted as is by System.Text.Json (model validation saw it as an ordinary value). Reading throws a
///     <see cref="JsonException" /> with the field's path: <see cref="BindingErrorTexts" /> turns it into "valeur inconnue" with the allowed values.
///     The contract does not change (numbers, never names); an enumeration that carries its own converter keeps its own.
/// </summary>
internal sealed class DefinedEnumJsonConverterFactory : JsonConverterFactory
{
    // The converters of the options come before the type's attribute: an enumeration that carries its own (names as text) is left to that one.
    public override bool CanConvert(Type typeToConvert) => typeToConvert.IsEnum && !typeToConvert.IsDefined(typeof(JsonConverterAttribute), inherit: false);

    public override JsonConverter CreateConverter(Type typeToConvert, JsonSerializerOptions options) =>
        (JsonConverter)Activator.CreateInstance(typeof(DefinedEnumConverter<>).MakeGenericType(typeToConvert))!;
}

internal sealed class DefinedEnumConverter<T> : JsonConverter<T> where T : struct, Enum
{
    private static readonly bool _IsFlags = typeof(T).IsDefined(typeof(FlagsAttribute), inherit: false);
    private static readonly long _AllBits = Enum.GetValues<T>().Aggregate(0L, (all, v) => all | Convert.ToInt64(v, CultureInfo.InvariantCulture));

    public override T Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt64(out var number) && TryDefined(number, out var value))
            return value;
        throw new JsonException();
    }

    public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options) =>
        writer.WriteNumberValue(Convert.ToInt64(value, CultureInfo.InvariantCulture));

    public override T ReadAsPropertyName(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        var text = reader.GetString();
        if (long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number) ? TryDefined(number, out var byNumber) : Enum.TryParse(text, ignoreCase: true, out byNumber) && Enum.IsDefined(byNumber))
            return byNumber;
        throw new JsonException();
    }

    public override void WriteAsPropertyName(Utf8JsonWriter writer, T value, JsonSerializerOptions options) =>
        writer.WritePropertyName(Convert.ToInt64(value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture));

    /// <summary>True if the number is a value of the enumeration (for [Flags]: a combination of its bits) and fits in its type.</summary>
    private static bool TryDefined(long number, out T value)
    {
        value = default;
        var candidate = (T)Enum.ToObject(typeof(T), number);
        if (Convert.ToInt64(candidate, CultureInfo.InvariantCulture) != number)
            return false;
        value = candidate;
        return _IsFlags ? (number & ~_AllBits) == 0 : Enum.IsDefined(candidate);
    }
}
