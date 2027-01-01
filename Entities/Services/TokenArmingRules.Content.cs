using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Entities.Services;

/// <summary>Exact text of an MCP tool call, as the person who approves it reads it: the approval covers this text alone.</summary>
public static partial class TokenArmingRules
{
    /// <summary>Longest value shown whole (characters); beyond, its start, its length and its fingerprint.</summary>
    public const int MaxShownValue = 20_000;

    private static readonly JsonSerializerOptions _Readable = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>What the description of an argument says when it carries a secret, whatever its name (private key of a certificate, data of a DNS plugin).</summary>
    private const string _NeverLogged = "never logged";

    /// <summary>Arguments whose value is a secret: never recorded nor shown.</summary>
    private static readonly HashSet<string> _SecretArguments = new(StringComparer.OrdinalIgnoreCase)
    {
        "password", "adminPassword", "secret", "token", "tokenSecret", "apiKey", "encryptionKey", "productKey", "keyring"
    };

    /// <summary>
    ///     One line: the tool, then its arguments in a fixed order, those left out with their default value (<paramref name="schema" />, input schema of
    ///     the tool). A secret is replaced by a mark computed with <paramref name="key" />: another secret gives another text, the secret is not in it.
    /// </summary>
    public static string CallContent(string tool, IEnumerable<KeyValuePair<string, JsonElement>> arguments, JsonElement schema, byte[] key)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        var values = new SortedDictionary<string, JsonElement>(StringComparer.Ordinal);
        var secrets = new HashSet<string>(StringComparer.Ordinal);
        if (schema.ValueKind == JsonValueKind.Object && schema.TryGetProperty("properties", out var properties) && properties.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in properties.EnumerateObject().Where(p => p.Value.ValueKind == JsonValueKind.Object))
            {
                if (property.Value.TryGetProperty("default", out var value))
                    values[property.Name] = value;
                if (property.Value.TryGetProperty("description", out var description) && description.ValueKind == JsonValueKind.String
                    && description.GetString()!.Contains(_NeverLogged, StringComparison.OrdinalIgnoreCase))
                    secrets.Add(property.Name);
            }
        }

        foreach (var (name, value) in arguments)
            values[name] = value;
        return $"{tool}({string.Join(", ", values.Where(v => v.Value.ValueKind != JsonValueKind.Null).Select(v => $"{v.Key}: {(Whole(v.Key, v.Value) ? Masked(v.Value.GetRawText(), key) : Shown(v.Key, v.Value, key))}"))})";

        // Variables ("NAME=value") keep their names, each value judged by its own.
        bool Whole(string name, JsonElement value) =>
            secrets.Contains(name) && value.ValueKind == JsonValueKind.String && !name.StartsWith("env", StringComparison.OrdinalIgnoreCase);
    }

    private static string Shown(string name, JsonElement value, byte[] key) => value.ValueKind switch
    {
        _ when _SecretArguments.Contains(name) => Masked(value.GetRawText(), key),
        JsonValueKind.Object => "{" + string.Join(", ", value.EnumerateObject().Select(p => $"{Quoted(p.Name)}: {(DockerCopyRules.IsSecret(p.Name) ? Masked(p.Value.GetRawText(), key) : Shown(p.Name, p.Value, key))}")) + "}",
        JsonValueKind.Array => "[" + string.Join(", ", value.EnumerateArray().Select(v => v.ValueKind == JsonValueKind.String ? Quoted(Assigned(v.GetString()!, key)) : Shown("", v, key))) + "]",
        JsonValueKind.String when name.StartsWith("env", StringComparison.OrdinalIgnoreCase) => Quoted(string.Join('\n', value.GetString()!.Split('\n').Select(l => Assigned(l, key)))),
        JsonValueKind.String => Quoted(value.GetString()!),
        _ => value.GetRawText()
    };

    /// <summary>"NAME=value" whose name says a secret (environment variable, value of a template): the name, then the mark.</summary>
    private static string Assigned(string text, byte[] key) =>
        text.IndexOf('=', StringComparison.Ordinal) is var at and > 0 && DockerCopyRules.IsSecret(text[..at]) ? text[..(at + 1)] + Masked(text[(at + 1)..], key) : text;

    private static string Masked(string value, byte[] key) =>
        "•••#" + Convert.ToHexStringLower(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(value)))[..12];

    private static string Quoted(string value) => value.Length <= MaxShownValue
        ? JsonSerializer.Serialize(value, _Readable)
        : string.Create(CultureInfo.InvariantCulture, $"{JsonSerializer.Serialize(value[..MaxShownValue], _Readable)}… ({value.Length}, SHA-256 {TextRules.Sha256Hex(value)})");
}
