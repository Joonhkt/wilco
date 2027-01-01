using System.Buffers.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace Wilco.Contrats.Modules;

/// <summary>Order of contract 3, from the core to a module. Dates in seconds since 1970.</summary>
// Number: 32 digits in lowercase hexadecimal, used once.
// Module: Identifier of the link with the recipient.
// DryRun: Answer with the steps, do nothing.
public sealed record Order(
    int Contract, string Number, long Issued, long Expires, string Module, string Place, By By, string Function, int Version,
    IReadOnlyDictionary<string, JsonElement> Arguments, bool DryRun, Proof? Proof)
{
    /// <summary>Largest order, in bytes: its envelope then fits in a frame.</summary>
    public const int Longest = 700 * 1024;

    /// <summary>The module refuses it afterwards.</summary>
    public static readonly TimeSpan Lasts = TimeSpan.FromSeconds(60);

    /// <summary>Never the arguments nor the proof.</summary>
    public override string ToString() => $"Order({Number}, {Function} on {Place}, for {By.Id})";
}

/// <summary>Who asks.</summary>
// Job: The schedule that asks for this person.
// Key: The API key that asks for this person.
public sealed record By(string Id, string Name, string? Job, string? Key);

/// <summary>Why a change may run on a production, in the form that the module chose on its server: <see cref="ProofBy" />.</summary>
[JsonConverter(typeof(ProofConverter))]
public abstract record Proof
{
    /// <summary>What a passkey signed: these exact changes, known when the person signed. The module checks it again.</summary>
    // Count: Times that each change may run.
    // Nonce: 32 random bytes, in base64url.
    // Response: JSON of the WebAuthn assertion.
    public sealed record Signed(string Person, string? Job, IReadOnlyList<Change> Changes, int Count, long End, string Nonce, string Response) : Proof
    {
        /// <summary>What the passkey signs; null if the nonce is not 32 bytes.</summary>
        public byte[]? Challenge(string module)
        {
            if (!Base64Url.IsValid(Nonce) || Base64Url.DecodeFromChars(Nonce) is not { Length: 32 } nonce)
                return null;
            return Digests.Hash(nonce,
            [
                "wilco-module-proof-v1", module, Person, Job is null ? "-" : $"+{Job}", ModuleJson.Text(Changes.Count),
                .. Changes.SelectMany(c => new[] { c.Function, ModuleJson.Text(c.Version), c.Place, c.Arguments }),
                ModuleJson.Text(Count), ModuleJson.Text(End)
            ]);
        }
    }

    /// <summary>The arming that the core judged. Without a signature of its own: the core signs the order that holds it.</summary>
    // Arming: 32 random bytes in lowercase hexadecimal, one for each arming.
    // Count: Changes that this arming covers on this place, 1 to 100.
    // End: 25 hours ahead at most.
    public sealed record Armed(string Arming, string Person, string? Job, string Place, int Count, long End) : Proof;

    public sealed override string ToString() => "Proof(***)";
}

/// <summary>The form of a proof is told by its fields.</summary>
internal sealed class ProofConverter : JsonConverter<Proof>
{
    public override Proof? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        IsArmed(reader) ? JsonSerializer.Deserialize(ref reader, Info<Proof.Armed>(options)) : JsonSerializer.Deserialize(ref reader, Info<Proof.Signed>(options));

    public override void Write(Utf8JsonWriter writer, Proof value, JsonSerializerOptions options)
    {
        if (value is Proof.Armed armed)
            JsonSerializer.Serialize(writer, armed, Info<Proof.Armed>(options));
        else
            JsonSerializer.Serialize(writer, (Proof.Signed)value, Info<Proof.Signed>(options));
    }

    // On a copy of the reader: nothing is read yet.
    private static bool IsArmed(Utf8JsonReader reader)
    {
        if (reader.TokenType != JsonTokenType.StartObject)
            return false;
        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            if (reader.ValueTextEquals("arming"))
                return true;
            reader.Skip();
        }

        return false;
    }

    private static JsonTypeInfo<T> Info<T>(JsonSerializerOptions options) => (JsonTypeInfo<T>)options.GetTypeInfo(typeof(T));
}

// Arguments: <see cref="Digests.OfArguments" />.
public sealed record Change(string Function, int Version, string Place, string Arguments);

/// <summary>Signed order.</summary>
// Key: Identifier of the core key that signed.
// Order: JSON of the order, in base64url: the signature covers these very bytes.
// Signature: ECDSA P-256 with SHA-256, 64 bytes, in base64url.
public sealed record Envelope(int Contract, string Key, string Order, string Signature)
{
    /// <summary>Envelope of an order; null if the order is too long to be sent.</summary>
    public static Envelope? Of(Order order, SignataireOrdres signer)
    {
        var bytes = ModuleJson.Write(order);
        return bytes.Length > Modules.Order.Longest
            ? null
            : new Envelope(ModuleContract.Number, signer.Kid, Base64Url.EncodeToString(bytes), Base64Url.EncodeToString(signer.Signature(bytes)));
    }

    /// <summary>Never the order: it may carry a secret.</summary>
    public override string ToString() => $"Envelope({Key}, {Order.Length} chars)";
}

[JsonConverter(typeof(NameConverter<Refusal>))]
public enum Refusal
{
    BadSignature,
    NotForMe,
    Expired,
    AlreadySeen,
    UnknownFunction,
    UnknownPlace,
    BadArgument,
    NotArmed,
    Busy
}

[JsonPolymorphic(TypeDiscriminatorPropertyName = "state")]
[JsonDerivedType(typeof(Done), "done")]
[JsonDerivedType(typeof(Started), "started")]
[JsonDerivedType(typeof(Refused), "refused")]
[JsonDerivedType(typeof(Failed), "failed")]
public abstract record Answer
{
    public sealed record Done(JsonElement Data) : Answer
    {
        public override string ToString() => "Done(***)";
    }

    public sealed record Started(string Task) : Answer;

    public sealed record Refused(Refusal Code, string Text) : Answer;

    // Code: Short and stable.
    // Text: Plain, without a secret.
    public sealed record Failed(string Code, string Text) : Answer;

    /// <summary>Judges the data against the shape: an object for <c>values</c>, objects for <c>table</c>, a string for <c>text</c>, strings for <c>log</c>.</summary>
    public bool Fits(Shape shape) => this is not Done { Data: var data } || shape switch
    {
        Shape.Values => data.ValueKind == JsonValueKind.Object,
        Shape.Table => IsListOf(data, JsonValueKind.Object),
        Shape.Text => data.ValueKind == JsonValueKind.String,
        Shape.Log => IsListOf(data, JsonValueKind.String),
        // Through a stream, never here.
        _ => false
    };

    private static bool IsListOf(JsonElement data, JsonValueKind kind) => data.ValueKind == JsonValueKind.Array && data.EnumerateArray().All(one => one.ValueKind == kind);
}

/// <summary>What happened to an order.</summary>
// Answer: Null for an order that this module never saw, or saw too long ago.
public sealed record Outcome(string Number, Answer? Answer, long Milliseconds);
