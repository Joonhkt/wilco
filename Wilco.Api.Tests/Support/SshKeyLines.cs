using System.Buffers.Binary;
using System.Text;

namespace Wilco.Api.Tests.Support;

/// <summary>OpenSSH public key lines for the tests: ED25519 and RSA of a given size, in the real format (SSH blob in base64).</summary>
internal static class SshKeyLines
{
    public static string Ed25519(string name, byte seed = 1) =>
        $"ssh-ed25519 {Convert.ToBase64String(Blob(Text("ssh-ed25519"), Field([.. Enumerable.Repeat(seed, 32)])))} {name}";

    public static string Rsa(int bits, string name)
    {
        var n = new byte[bits / 8 + 1];
        n[1] = 0xC5;
        return $"ssh-rsa {Convert.ToBase64String(Blob(Text("ssh-rsa"), Field([1, 0, 1]), Field(n)))} {name}";
    }

    private static byte[] Text(string value) => Field(Encoding.ASCII.GetBytes(value));

    private static byte[] Field(byte[] value)
    {
        var field = new byte[4 + value.Length];
        BinaryPrimitives.WriteUInt32BigEndian(field, (uint)value.Length);
        value.CopyTo(field, 4);
        return field;
    }

    private static byte[] Blob(params byte[][] fields) => [.. fields.SelectMany(f => f)];
}
