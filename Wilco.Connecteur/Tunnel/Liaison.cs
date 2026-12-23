using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace Wilco.Connecteur.Tunnel;

/// <summary>
///     Shared computations of a connector enrollment, done IDENTICALLY on the VM and in the core. Pure core:
///     <list type="bullet">
///         <item>fingerprint of the internal CA, pinned in the <c>enroler</c> command;</item>
///         <item>6-digit link code derived from the request's public key and the CA: the VM displays it from ITS key, the core
///         from the received request; a request substituted along the way gives another code.</item>
///     </list>
/// </summary>
public static class Liaison
{
    private static readonly byte[] _Marque = Encoding.ASCII.GetBytes("wilco-liaison-v1");

    /// <summary>SHA-256 fingerprint of a certificate, in uppercase hexadecimal separated by ":" (form of the command to copy).</summary>
    public static string Empreinte(X509Certificate2 certificat) => Empreinte(certificat.RawData);

    /// <summary>SHA-256 fingerprint of DER bytes, in uppercase hexadecimal separated by ":".</summary>
    public static string Empreinte(ReadOnlySpan<byte> der) => string.Join(':', Convert.ToHexString(SHA256.HashData(der)).Chunk(2).Select(c => new string(c)));

    /// <summary>True if <paramref name="empreinte" /> designates this certificate (case, ":" and spaces ignored).</summary>
    public static bool MemeEmpreinte(string? empreinte, X509Certificate2 certificat) =>
        empreinte is not null && CryptographicOperations.FixedTimeEquals(
            Encoding.ASCII.GetBytes(Normaliser(empreinte)), Encoding.ASCII.GetBytes(Normaliser(Empreinte(certificat))));

    /// <summary>Link code: 6 digits = SHA-256(marque ‖ SPKI public key ‖ CA DER) reduced modulo 10⁶.</summary>
    public static string Code(ReadOnlySpan<byte> clePublique, ReadOnlySpan<byte> acDer)
    {
        var tout = new byte[_Marque.Length + clePublique.Length + acDer.Length];
        _Marque.CopyTo(tout, 0);
        clePublique.CopyTo(tout.AsSpan(_Marque.Length));
        acDer.CopyTo(tout.AsSpan(_Marque.Length + clePublique.Length));
        var nombre = BinaryPrimitives.ReadUInt64BigEndian(SHA256.HashData(tout)) % 1_000_000UL;
        return nombre.ToString("D6", System.Globalization.CultureInfo.InvariantCulture);
    }

    private static string Normaliser(string empreinte) =>
        new([.. empreinte.Where(c => !char.IsWhiteSpace(c) && c != ':').Select(char.ToUpperInvariant)]);
}
