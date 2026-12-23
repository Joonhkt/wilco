using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using Entities.Models;

namespace Wilco.Api.Services;

/// <summary>
///     Cursor of the Tasks page taken on a task hidden from the person (read in the archive, out of scope): its UPID encrypted (AES-GCM, process
///     key), never in clear text (node, type, VM number and account of a hidden task); only revealed on the
///     next read. After a restart, the cursor starts again from the beginning of its second (nothing hidden leaks from it).
/// </summary>
internal static class TaskCursorProtection
{
    private const string Prefix = "~";
    private const int NonceSize = 12;
    private const int TagSize = 16;
    private static readonly byte[] _Key = RandomNumberGenerator.GetBytes(32);

    /// <summary>Opaque cursor.</summary>
    public static TaskCursor Hide(TaskCursor cursor)
    {
        ArgumentNullException.ThrowIfNull(cursor);
        var plain = Encoding.UTF8.GetBytes(cursor.Upid);
        var sealedBox = new byte[NonceSize + TagSize + plain.Length];
        var nonce = sealedBox.AsSpan(0, NonceSize);
        RandomNumberGenerator.Fill(nonce);
        using var aes = new AesGcm(_Key, TagSize);
        aes.Encrypt(nonce, plain, sealedBox.AsSpan(NonceSize + TagSize), sealedBox.AsSpan(NonceSize, TagSize), Associated(cursor.Before));
        return cursor with { Upid = Prefix + Base64Url.EncodeToString(sealedBox) };
    }

    /// <summary>Original cursor; an unreadable opaque cursor (restart, forged text) starts again from the beginning of its second.</summary>
    public static TaskCursor? Reveal(TaskCursor? cursor)
    {
        if (cursor is null || !cursor.Upid.StartsWith(Prefix, StringComparison.Ordinal))
            return cursor;
        try
        {
            var sealedBox = Base64Url.DecodeFromChars(cursor.Upid.AsSpan(Prefix.Length));
            if (sealedBox.Length < NonceSize + TagSize)
                return cursor with { Upid = "" };
            var plain = new byte[sealedBox.Length - NonceSize - TagSize];
            using var aes = new AesGcm(_Key, TagSize);
            aes.Decrypt(sealedBox.AsSpan(0, NonceSize), sealedBox.AsSpan(NonceSize + TagSize), sealedBox.AsSpan(NonceSize, TagSize), plain, Associated(cursor.Before));
            return cursor with { Upid = Encoding.UTF8.GetString(plain) };
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException)
        {
            return cursor with { Upid = "" };
        }
    }

    private static byte[] Associated(long before) => BitConverter.GetBytes(before);
}
