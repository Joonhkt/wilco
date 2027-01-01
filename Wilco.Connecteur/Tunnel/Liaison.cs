using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace Wilco.Connecteur.Tunnel;

/// <summary>
///     Shared computations of a connector enrollment, done IDENTICALLY on the VM and in the core. Pure core:
///     <list type="bullet">
///         <item>fingerprint of the internal CA, pinned in the <c>enroler</c> command;</item>
///         <item>link code of 12 characters derived from the request's public key and the CA: the VM displays it from ITS key, the core
///         from the received request; a request substituted along the way gives another code;</item>
///         <item>number of the connector, which ends with a mark of that key: given by the core, checked by the VM.</item>
///     </list>
/// </summary>
public static class Liaison
{
    private static readonly byte[] _Marque = Encoding.ASCII.GetBytes("wilco-liaison-v2");

    // Without I, O, 0 and 1, that are read for one another.
    private const string Caracteres = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
    private const int LongueurCode = 12;

    /// <summary>Of a code as it is shown and kept, dashes included.</summary>
    public const int LongueurTexte = 14;

    // Of a number (CertificatsTunnel.IdValide), and of the mark at its end.
    private const int LongueurNumero = 63;
    private const int LongueurMarque = 16;

    /// <summary>SHA-256 fingerprint of a certificate, in uppercase hexadecimal separated by ":" (form of the command to copy).</summary>
    public static string Empreinte(X509Certificate2 certificat) => Empreinte(certificat.RawData);

    /// <summary>SHA-256 fingerprint of DER bytes, in uppercase hexadecimal separated by ":".</summary>
    public static string Empreinte(ReadOnlySpan<byte> der) => string.Join(':', Convert.ToHexString(SHA256.HashData(der)).Chunk(2).Select(c => new string(c)));

    /// <summary>True if <paramref name="empreinte" /> designates this certificate (case, ":" and spaces ignored).</summary>
    public static bool MemeEmpreinte(string? empreinte, X509Certificate2 certificat) =>
        empreinte is not null && CryptographicOperations.FixedTimeEquals(
            Encoding.ASCII.GetBytes(Normaliser(empreinte)), Encoding.ASCII.GetBytes(Normaliser(Empreinte(certificat))));

    /// <summary>
    ///     Link code, XXXX-XXXX-XXXX: first 60 bits of SHA-256(marque ‖ SPKI public key ‖ CA DER), 5 per character. Long enough that no other key giving
    ///     the same code can be looked for during a link. A connector or a core older than this code shows 6 digits, never the same.
    /// </summary>
    public static string Code(ReadOnlySpan<byte> clePublique, ReadOnlySpan<byte> acDer)
    {
        var tout = new byte[_Marque.Length + clePublique.Length + acDer.Length];
        _Marque.CopyTo(tout, 0);
        clePublique.CopyTo(tout.AsSpan(_Marque.Length));
        acDer.CopyTo(tout.AsSpan(_Marque.Length + clePublique.Length));
        var bits = BinaryPrimitives.ReadUInt64BigEndian(SHA256.HashData(tout));
        return string.Join('-', Enumerable.Range(0, LongueurCode).Select(i => Caracteres[(int)(bits >> (59 - 5 * i)) & 31]).Chunk(4).Select(c => new string(c)));
    }

    /// <summary>
    ///     Number of a connector: <paramref name="debut" />, then a mark of the key that its VM draws at its enrollment. A connector installed again never
    ///     has the number of the one before: what was signed for that one is worth nothing any more.
    /// </summary>
    public static string Numero(string debut, ReadOnlySpan<byte> clePublique) =>
        $"{debut[..Math.Min(debut.Length, LongueurNumero - 1 - LongueurMarque)].TrimEnd('-')}-{Marque(clePublique)}";

    /// <summary>True if this number carries the mark of this key.</summary>
    public static bool PorteLaMarque(string numero, ReadOnlySpan<byte> clePublique) =>
        numero.EndsWith("-" + Marque(clePublique), StringComparison.Ordinal);

    private static string Marque(ReadOnlySpan<byte> clePublique) =>
        Convert.ToHexStringLower(SHA256.HashData([.. "wilco-connecteur-v1"u8, .. clePublique]))[..LongueurMarque];

    private static string Normaliser(string empreinte) =>
        new([.. empreinte.Where(c => !char.IsWhiteSpace(c) && c != ':').Select(char.ToUpperInvariant)]);
}
