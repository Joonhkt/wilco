using System.Collections.Frozen;
using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace Wilco.Contrats.Modules;

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    RespectNullableAnnotations = true,
    RespectRequiredConstructorParameters = true,
    AllowOutOfOrderMetadataProperties = true,
    AllowDuplicateProperties = false)]
[JsonSerializable(typeof(Hello))]
[JsonSerializable(typeof(Declaration))]
[JsonSerializable(typeof(Order))]
[JsonSerializable(typeof(Envelope))]
[JsonSerializable(typeof(Outcome))]
[JsonSerializable(typeof(AllHealth))]
[JsonSerializable(typeof(Parameter))]
[JsonSerializable(typeof(Proof.Signed), TypeInfoPropertyName = "SignedProof")]
[JsonSerializable(typeof(Proof.Armed), TypeInfoPropertyName = "ArmedProof")]
internal sealed partial class ModuleJsonContext : JsonSerializerContext;

/// <summary>JSON of the contract, read strictly: an unknown, repeated or missing field refuses the whole text.</summary>
public static class ModuleJson
{
    // Texts as they are: escaped, an order could grow beyond a frame.
    private static readonly ModuleJsonContext _Json =
        new(new JsonSerializerOptions(ModuleJsonContext.Default.Options) { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });

    public static byte[] Write<T>(T value) where T : class => JsonSerializer.SerializeToUtf8Bytes(value, Info<T>());

    /// <summary>Null if the text is refused.</summary>
    public static T? Read<T>(ReadOnlySpan<byte> utf8) where T : class
    {
        try
        {
            return AreTextsSound(utf8) ? JsonSerializer.Deserialize(utf8, Info<T>()) : null;
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or InvalidOperationException)
        {
            return null;
        }
    }

    public static JsonElement Element<T>(T value) where T : class => JsonSerializer.SerializeToElement(value, Info<T>());

    /// <summary>Text of a value; null if it is not one, or if half a character is missing.</summary>
    public static string? TextOf(JsonElement value)
    {
        try
        {
            return value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    internal static string Text(long number) => number.ToString(CultureInfo.InvariantCulture);

    internal static string Quoted(string? text) => $"\"{JavaScriptEncoder.UnsafeRelaxedJsonEscaping.Encode(text ?? "")}\"";

    private static JsonTypeInfo<T> Info<T>() => (JsonTypeInfo<T>)(_Json.GetTypeInfo(typeof(T)) ?? throw new NotSupportedException(typeof(T).Name));

    /// <summary>What is kept as an element is not read here: an escaped half character in it would only be found later.</summary>
    private static bool AreTextsSound(ReadOnlySpan<byte> utf8)
    {
        var reader = new Utf8JsonReader(utf8);
        while (reader.Read())
            if (reader.TokenType is JsonTokenType.String or JsonTokenType.PropertyName && reader.ValueIsEscaped)
                _ = reader.GetString();
        return true;
    }
}

/// <summary>Names of the contract, <c>yes-no</c>: exactly these, never a number nor another case.</summary>
internal sealed class NameConverter<T> : JsonConverter<T> where T : struct, Enum
{
    private static readonly FrozenDictionary<T, string> _Names = Enum.GetValues<T>().ToFrozenDictionary(v => v, v => JsonNamingPolicy.KebabCaseLower.ConvertName(v.ToString()));
    private static readonly FrozenDictionary<string, T> _Values = _Names.ToFrozenDictionary(n => n.Value, n => n.Key);

    public static string NameOf(T value) => _Names[value];

    public override T Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        reader.TokenType == JsonTokenType.String && _Values.TryGetValue(reader.GetString()!, out var value) ? value : throw new JsonException();

    public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options) => writer.WriteStringValue(_Names[value]);
}
