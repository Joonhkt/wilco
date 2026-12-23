using System.Text.Json;
using System.Text.Json.Serialization;

namespace Wilco.Contrats;

/// <summary>
///     UTF-8 JSON serialization of the contract, by source generator. Strict reading: unknown field, required field absent or forbidden
///     null = message refused. A version N only adds optional fields (parameters with a default value).
/// </summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    UseStringEnumConverter = true,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    RespectNullableAnnotations = true,
    RespectRequiredConstructorParameters = true)]
[JsonSerializable(typeof(Ordre))]
[JsonSerializable(typeof(Resultat))]
[JsonSerializable(typeof(Bonjour))]
[JsonSerializable(typeof(EnveloppeSignee))]
[JsonSerializable(typeof(MessageSync))]
[JsonSerializable(typeof(AnnonceCle))]
[JsonSerializable(typeof(EtatTrousseau))]
internal sealed partial class ContratJsonContext : JsonSerializerContext;

/// <summary>Reading and writing of the contract messages.</summary>
public static class SerialisationContrat
{
    /// <summary>UTF-8 bytes of an order (the signed payload).</summary>
    public static byte[] Ecrire(Ordre ordre) => JsonSerializer.SerializeToUtf8Bytes(ordre, ContratJsonContext.Default.Ordre);

    /// <summary>UTF-8 bytes of a result.</summary>
    public static byte[] Ecrire(Resultat resultat) => JsonSerializer.SerializeToUtf8Bytes(resultat, ContratJsonContext.Default.Resultat);

    /// <summary>UTF-8 bytes of a hello.</summary>
    public static byte[] Ecrire(Bonjour bonjour) => JsonSerializer.SerializeToUtf8Bytes(bonjour, ContratJsonContext.Default.Bonjour);

    /// <summary>UTF-8 bytes of an envelope.</summary>
    public static byte[] Ecrire(EnveloppeSignee enveloppe) =>
        JsonSerializer.SerializeToUtf8Bytes(enveloppe, ContratJsonContext.Default.EnveloppeSignee);

    /// <summary>UTF-8 bytes of a key announcement (the signed payload).</summary>
    public static byte[] Ecrire(AnnonceCle annonce) => JsonSerializer.SerializeToUtf8Bytes(annonce, ContratJsonContext.Default.AnnonceCle);

    /// <summary>UTF-8 bytes of the state of a keyring (connector file).</summary>
    public static byte[] Ecrire(EtatTrousseau etat) => JsonSerializer.SerializeToUtf8Bytes(etat, ContratJsonContext.Default.EtatTrousseau);

    /// <summary>Announcement read, or null if it is malformed. Only call on a payload whose signature is verified.</summary>
    public static AnnonceCle? LireAnnonce(ReadOnlySpan<byte> utf8) => Lire(utf8, ContratJsonContext.Default.AnnonceCle);

    /// <summary>Keyring state read, or null if it is malformed.</summary>
    public static EtatTrousseau? LireEtatTrousseau(ReadOnlySpan<byte> utf8) => Lire(utf8, ContratJsonContext.Default.EtatTrousseau);

    /// <summary>Order read, or null if it is malformed. Only call on a payload whose signature is verified.</summary>
    public static Ordre? LireOrdre(ReadOnlySpan<byte> utf8) => Lire(utf8, ContratJsonContext.Default.Ordre);

    /// <summary>Result read, or null if it is malformed.</summary>
    public static Resultat? LireResultat(ReadOnlySpan<byte> utf8) => Lire(utf8, ContratJsonContext.Default.Resultat);

    /// <summary>Hello read, or null if it is malformed.</summary>
    public static Bonjour? LireBonjour(ReadOnlySpan<byte> utf8) => Lire(utf8, ContratJsonContext.Default.Bonjour);

    /// <summary>Envelope read, or null if it is malformed.</summary>
    public static EnveloppeSignee? LireEnveloppe(ReadOnlySpan<byte> utf8) => Lire(utf8, ContratJsonContext.Default.EnveloppeSignee);

    /// <summary>Common strict reading: null if the JSON is malformed or of a refused type.</summary>
    internal static T? Lire<T>(ReadOnlySpan<byte> utf8, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> info) where T : class
    {
        try
        {
            return JsonSerializer.Deserialize(utf8, info);
        }
        catch (JsonException)
        {
            return null;
        }
        catch (NotSupportedException)
        {
            return null;
        }
    }
}
