using System.Text.Json;
using System.Text.Json.Serialization;
using Entities.Services;

namespace Wilco.Api.Data;

/// <summary>Texts of a JSON column cleaned as they are written (<see cref="TextRules.Storable" />): <c>jsonb</c> refuses U+0000, even escaped.</summary>
internal sealed class StorableTextConverter : JsonConverter<string>
{
    public override string? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => reader.GetString();

    public override void Write(Utf8JsonWriter writer, string value, JsonSerializerOptions options) => writer.WriteStringValue(TextRules.Storable(value));

    public override string ReadAsPropertyName(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => reader.GetString()!;

    public override void WriteAsPropertyName(Utf8JsonWriter writer, string value, JsonSerializerOptions options) => writer.WritePropertyName(TextRules.Storable(value));
}
