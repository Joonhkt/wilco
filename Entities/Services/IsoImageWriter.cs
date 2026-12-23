using System.Buffers.Binary;
using System.Text;

namespace Entities.Services;

/// <summary>File at the root of an ISO written by wilco.</summary>
public sealed record IsoImageFile(string Name, byte[] Content);

/// <summary>
///     Minimal ISO 9660 with Joliet (pure core): a few files at the root, exact long names read by Windows (Joliet, UCS-2),
///     and whole names in uppercase (level 2, 30 characters) for the rest: "Autounattend.xml" and "AUTOUNATTEND.XML;1", never truncated
///     to 8.3. Serves the answer ISO of the unattended installation of Windows (autounattend.xml).
///     Layout: sectors 0-15 empty, 16 primary descriptor, 17 Joliet, 18 terminator, 19-22 path tables, 23-24 roots, then the files.
/// </summary>
public static class IsoImageWriter
{
    public const int Sector = 2048;

    private const int _Pvd = 16, _Svd = 17, _End = 18, _PathL = 19, _PathM = 20, _JPathL = 21, _JPathM = 22, _Root = 23, _JRoot = 24, _Data = 25;

    /// <summary>Complete ISO image (size a multiple of 2048), dated <paramref name="at" />.</summary>
    public static byte[] Build(string volumeLabel, IReadOnlyList<IsoImageFile> files, DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(files);
        var placed = new List<(IsoImageFile File, int Extent, string Short)>();
        var next = _Data;
        foreach (var file in files)
        {
            placed.Add((file, next, PrimaryName(file.Name, placed.Select(p => p.Short))));
            next += Math.Max(1, (file.Content.Length + Sector - 1) / Sector);
        }

        var total = next;
        var image = new byte[total * Sector];
        var label = new string([.. volumeLabel.ToUpperInvariant().Where(c => char.IsAsciiLetterOrDigit(c) || c == '_').Take(32)]);

        WriteDescriptor(image.AsSpan(_Pvd * Sector, Sector), 1, label, total, _PathL, _PathM, _Root, at, joliet: false);
        WriteDescriptor(image.AsSpan(_Svd * Sector, Sector), 2, label, total, _JPathL, _JPathM, _JRoot, at, joliet: true);
        var end = image.AsSpan(_End * Sector, Sector);
        end[0] = 255;
        Encoding.ASCII.GetBytes("CD001", end[1..6]);
        end[6] = 1;

        WritePathTables(image, _PathL, _PathM, _Root);
        WritePathTables(image, _JPathL, _JPathM, _JRoot);

        WriteDirectory(image.AsSpan(_Root * Sector, Sector), _Root,
            [.. placed.OrderBy(p => p.Short, StringComparer.Ordinal).Select(p => (Encoding.ASCII.GetBytes(p.Short + ";1"), p.Extent, p.File.Content.Length))], at);
        WriteDirectory(image.AsSpan(_JRoot * Sector, Sector), _JRoot,
            [.. placed.Select(p => (Encoding.BigEndianUnicode.GetBytes(p.File.Name), p.Extent, p.File.Content.Length)).OrderBy(p => p.Item1, ByteOrder.Instance)], at);

        foreach (var (file, extent, _) in placed)
            file.Content.CopyTo(image.AsSpan(extent * Sector));
        return image;
    }

    /// <summary>ISO 9660 level 2 name in uppercase, at most 30 characters ("Autounattend.xml" → "AUTOUNATTEND.XML"), unique among <paramref name="taken" />.</summary>
    public static string PrimaryName(string name, IEnumerable<string> taken)
    {
        var dot = name.LastIndexOf('.');
        var stem = Clean(dot > 0 ? name[..dot] : name);
        var ext = dot > 0 ? Clean(name[(dot + 1)..]) : "";
        ext = ext.Length > 3 ? ext[..3] : ext;
        var used = taken.ToHashSet(StringComparer.Ordinal);
        for (var i = 0; ; i++)
        {
            var suffix = i == 0 ? "" : "~" + i.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var room = 30 - (ext.Length > 0 ? ext.Length + 1 : 0) - suffix.Length;
            var baseName = stem.Length > room ? stem[..room] : stem;
            var candidate = baseName + suffix + (ext.Length > 0 ? "." + ext : "");
            if (!used.Contains(candidate))
                return candidate;
        }
    }

    private static string Clean(string text)
    {
        var cleaned = new string([.. text.ToUpperInvariant().Select(c => char.IsAsciiLetterOrDigit(c) ? c : '_')]);
        return cleaned.Length == 0 ? "_" : cleaned;
    }

    private static void WriteDescriptor(Span<byte> d, byte type, string label, int totalSectors, int pathL, int pathM, int root, DateTimeOffset at, bool joliet)
    {
        d[0] = type;
        Encoding.ASCII.GetBytes("CD001", d[1..6]);
        d[6] = 1;
        Text(d.Slice(8, 32), "", joliet);
        Text(d.Slice(40, 32), label, joliet);
        Both32(d[80..], totalSectors);
        if (joliet)
        {
            d[88] = 0x25;
            d[89] = 0x2F;
            d[90] = 0x45;
        }

        Both16(d[120..], 1);
        Both16(d[124..], 1);
        Both16(d[128..], Sector);
        Both32(d[132..], 10);
        BinaryPrimitives.WriteInt32LittleEndian(d[140..], pathL);
        BinaryPrimitives.WriteInt32BigEndian(d[148..], pathM);
        Record(d.Slice(156, 34), [0], root, Sector, at, directory: true);
        Text(d.Slice(190, 128), "", joliet);
        Text(d.Slice(318, 128), "", joliet);
        Text(d.Slice(446, 128), "WILCO", joliet);
        Text(d.Slice(574, 128), "WILCO", joliet);
        Text(d.Slice(702, 37), "", joliet);
        Text(d.Slice(739, 37), "", joliet);
        Text(d.Slice(776, 37), "", joliet);
        LongDate(d.Slice(813, 17), at);
        LongDate(d.Slice(830, 17), at);
        LongDate(d.Slice(847, 17), null);
        LongDate(d.Slice(864, 17), at);
        d[881] = 1;
    }

    private static void WritePathTables(byte[] image, int sectorL, int sectorM, int root)
    {
        var l = image.AsSpan(sectorL * Sector, 10);
        l[0] = 1;
        BinaryPrimitives.WriteInt32LittleEndian(l[2..], root);
        BinaryPrimitives.WriteInt16LittleEndian(l[6..], 1);
        var m = image.AsSpan(sectorM * Sector, 10);
        m[0] = 1;
        BinaryPrimitives.WriteInt32BigEndian(m[2..], root);
        BinaryPrimitives.WriteInt16BigEndian(m[6..], 1);
    }

    private static void WriteDirectory(Span<byte> sector, int self, IReadOnlyList<(byte[] Name, int Extent, int Length)> entries, DateTimeOffset at)
    {
        var offset = Record(sector, [0], self, Sector, at, directory: true);
        offset += Record(sector[offset..], [1], self, Sector, at, directory: true);
        foreach (var (name, extent, length) in entries)
            offset += Record(sector[offset..], name, extent, length, at, directory: false);
    }

    private static int Record(Span<byte> r, byte[] name, int extent, int length, DateTimeOffset at, bool directory)
    {
        var size = 33 + name.Length + (name.Length % 2 == 0 ? 1 : 0);
        r[0] = (byte)size;
        Both32(r[2..], extent);
        Both32(r[10..], length);
        var utc = at.UtcDateTime;
        r[18] = (byte)(utc.Year - 1900);
        r[19] = (byte)utc.Month;
        r[20] = (byte)utc.Day;
        r[21] = (byte)utc.Hour;
        r[22] = (byte)utc.Minute;
        r[23] = (byte)utc.Second;
        r[25] = directory ? (byte)2 : (byte)0;
        Both16(r[28..], 1);
        r[32] = (byte)name.Length;
        name.CopyTo(r[33..]);
        return size;
    }

    private static void Both16(Span<byte> s, int value)
    {
        BinaryPrimitives.WriteInt16LittleEndian(s, (short)value);
        BinaryPrimitives.WriteInt16BigEndian(s[2..], (short)value);
    }

    private static void Both32(Span<byte> s, int value)
    {
        BinaryPrimitives.WriteInt32LittleEndian(s, value);
        BinaryPrimitives.WriteInt32BigEndian(s[4..], value);
    }

    // Text field padded with spaces (ASCII), or in big-endian UCS-2 for Joliet.
    private static void Text(Span<byte> field, string text, bool joliet)
    {
        if (joliet)
        {
            for (var i = 0; i + 1 < field.Length; i += 2)
            {
                field[i] = 0;
                field[i + 1] = 0x20;
            }

            Encoding.BigEndianUnicode.GetBytes(text.AsSpan(0, Math.Min(text.Length, field.Length / 2)), field);
            if (field.Length % 2 == 1)
                field[^1] = 0;
            return;
        }

        field.Fill(0x20);
        Encoding.ASCII.GetBytes(text.AsSpan(0, Math.Min(text.Length, field.Length)), field);
    }

    private static void LongDate(Span<byte> field, DateTimeOffset? at)
    {
        var text = at is { } a ? a.UtcDateTime.ToString("yyyyMMddHHmmss", System.Globalization.CultureInfo.InvariantCulture) + "00" : "0000000000000000";
        Encoding.ASCII.GetBytes(text, field);
        field[16] = 0;
    }

    private sealed class ByteOrder : IComparer<byte[]>
    {
        public static readonly ByteOrder Instance = new();

        public int Compare(byte[]? x, byte[]? y) => x.AsSpan().SequenceCompareTo(y);
    }
}
