using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Wilco.Contrats.Modules;

/// <summary>
///     What a person accepts or signs is named by a digest that every language computes alike: SHA-256 of texts in UTF-8, each after its length in
///     bytes (4 bytes, big endian). Never of a JSON: two serializers do not write the same one.
/// </summary>
public static class Digests
{
    // Without I, O, 0 and 1, that are read for one another.
    private const string Letters = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";

    public static string Of(IEnumerable<string> texts) => Convert.ToHexStringLower(Hash([], texts));

    internal static byte[] Hash(ReadOnlySpan<byte> start, IEnumerable<string> texts) => Hash(start, texts.Select(Encoding.UTF8.GetBytes));

    private static byte[] Hash(ReadOnlySpan<byte> start, IEnumerable<byte[]> fields)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(start);
        Span<byte> length = stackalloc byte[4];
        foreach (var field in fields)
        {
            BinaryPrimitives.WriteInt32BigEndian(length, field.Length);
            hash.AppendData(length);
            hash.AppendData(field);
        }

        return hash.GetHashAndReset();
    }

    /// <summary>Everything that a function declares: one letter changed, and it waits for a new acceptance, even under the same version.</summary>
    public static string OfFunction(Function function) =>
        Of([
            "wilco-function-v1", function.Name, ModuleJson.Text(function.Version), Name(function.Kind), Name(function.Root),
            function.Keys is false ? "people" : "keys", ModuleJson.Text(function.Seconds), Name(function.Result), ModuleJson.Text(function.Parameters.Count),
            .. function.Parameters.SelectMany(p => (string[])[p.Name, p.Optional ? "optional" : "required", .. Limits(p.Accepts)])
        ]);

    /// <summary>The arguments, sorted by name: the only thing of them that is signed or kept.</summary>
    public static string OfArguments(IReadOnlyDictionary<string, JsonElement> arguments) =>
        Of([
            "wilco-arguments-v1",
            .. arguments.OrderBy(a => a.Key, StringComparer.Ordinal).SelectMany(a =>
                (string[])(ModuleJson.TextOf(a.Value) is { } text ? [a.Key, "text", text] : [a.Key, "value", a.Value.GetRawText()]))
        ]);

    /// <summary>
    ///     Code that a person compares between the screen and the module: its key, the authority and the very bytes of its declaration, so that nobody
    ///     changes one of them on the way.
    /// </summary>
    public static string LinkCode(byte[] publicKey, byte[] authority, byte[] declaration)
    {
        var bits = BinaryPrimitives.ReadUInt64BigEndian(Hash([], [Encoding.UTF8.GetBytes("wilco-module-link-v1"), publicKey, authority, declaration]));
        return string.Join('-', Enumerable.Range(0, 12).Select(i => Letters[(int)(bits >> (59 - 5 * i)) & 31]).Chunk(4).Select(c => new string(c)));
    }

    /// <summary>
    ///     Says which passkey this is, to compare by voice: <c>0a1b-2c3d-4e5f-6071-8293</c>. It covers the person and the right of an administrator. Each
    ///     part comes after its length on 8 bytes, unlike the other digests.
    /// </summary>
    public static string OfPasskey(string id, byte[] publicKey, string person, bool admin)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Span<byte> length = stackalloc byte[8];
        foreach (var part in (byte[][])[Encoding.UTF8.GetBytes(id), publicKey, Encoding.UTF8.GetBytes(person), [admin ? (byte)1 : (byte)0]])
        {
            BinaryPrimitives.WriteInt64BigEndian(length, part.Length);
            hash.AppendData(length);
            hash.AppendData(part);
        }

        return string.Join('-', Convert.ToHexStringLower(hash.GetHashAndReset().AsSpan(0, 10)).Chunk(4).Select(group => new string(group)));
    }

    /// <summary>In the form of <see cref="OfPasskey" />.</summary>
    public static bool IsPasskey(string? fingerprint) =>
        fingerprint is { Length: 24 } && fingerprint.Select((c, i) => i % 5 == 4 ? c == '-' : char.IsAsciiHexDigitLower(c)).All(isRight => isRight);

    public static string Name(Kind kind) => NameConverter<Kind>.NameOf(kind);

    public static string Name(Shape shape) => NameConverter<Shape>.NameOf(shape);

    public static string Name(bool root) => root ? "root" : "plain";

    private static string[] Limits(Accepts accepts) => accepts switch
    {
        Accepts.Text { Max: var max } => ["text", ModuleJson.Text(max)],
        Accepts.Secret { Max: var max } => ["secret", ModuleJson.Text(max)],
        Accepts.Number { Min: var min, Max: var max } => ["number", ModuleJson.Text(min), ModuleJson.Text(max)],
        Accepts.YesNo => ["yes-no"],
        Accepts.Choice { Values: var values } => ["choice", ModuleJson.Text(values.Count), .. values],
        _ => throw new NotSupportedException()
    };
}
