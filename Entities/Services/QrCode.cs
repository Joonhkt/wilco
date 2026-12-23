using System.Globalization;
using System.Text;

namespace Entities.Services;

/// <summary>
///     QR code of a text (pure core, tested; no library): byte mode, M correction, versions 1 to 10 (up to 213 bytes, enough for
///     an otpauth:// address), mask chosen by the penalties of the standard (ISO/IEC 18004: runs, blocks, balance), rendered as SVG. Used for the
///     TOTP of root@pam, shown only once.
/// </summary>
public sealed class QrCode
{
    private static readonly int[] _EccPerBlock = [0, 10, 16, 26, 18, 24, 16, 18, 22, 22, 26];
    private static readonly int[] _Blocks = [0, 1, 1, 1, 2, 2, 4, 4, 4, 5, 5];

    /// <summary>Largest supported version.</summary>
    public const int MaxVersion = 10;

    private readonly bool[,] _Modules;
    private readonly bool[,] _Function;

    private QrCode(int version)
    {
        Version = version;
        Size = version * 4 + 17;
        _Modules = new bool[Size, Size];
        _Function = new bool[Size, Size];
    }

    public int Version { get; }

    /// <summary>Side, in modules (21 for version 1).</summary>
    public int Size { get; }

    /// <summary>Retained mask (0 to 7).</summary>
    public int Mask { get; private set; }

    /// <summary>Dark module at (x, y): column, row.</summary>
    public bool this[int x, int y] => _Modules[y, x];

    /// <summary>Code of the text (UTF-8); null if it exceeds version 10.</summary>
    public static QrCode? Encode(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var data = Encoding.UTF8.GetBytes(text);
        for (var version = 1; version <= MaxVersion; version++)
        {
            var capacity = DataCodewords(version);
            var countBits = version < 10 ? 8 : 16;
            if (4 + countBits + data.Length * 8 > capacity * 8)
                continue;
            var bits = new List<bool>();
            Append(bits, 0b0100, 4);
            Append(bits, data.Length, countBits);
            foreach (var b in data)
                Append(bits, b, 8);
            Append(bits, 0, Math.Min(4, capacity * 8 - bits.Count));
            Append(bits, 0, (8 - bits.Count % 8) % 8);
            for (var pad = 0xEC; bits.Count < capacity * 8; pad ^= 0xEC ^ 0x11)
                Append(bits, pad, 8);
            var codewords = new byte[capacity];
            for (var i = 0; i < bits.Count; i++)
                codewords[i >> 3] |= (byte)((bits[i] ? 1 : 0) << (7 - (i & 7)));
            var qr = new QrCode(version);
            qr.Draw(Interleave(version, codewords));
            return qr;
        }

        return null;
    }

    /// <summary>SVG of the code, a margin of 4 modules around, dark modules in <paramref name="dark" /> on <paramref name="light" />.</summary>
    public string ToSvg(string dark = "#000", string light = "#fff")
    {
        var path = new StringBuilder();
        for (var y = 0; y < Size; y++)
            for (var x = 0; x < Size; x++)
                if (this[x, y])
                    path.Append(CultureInfo.InvariantCulture, $"M{x + 4},{y + 4}h1v1h-1z");
        var side = Size + 8;
        return $"<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 {side} {side}\" shape-rendering=\"crispEdges\" role=\"img\">"
               + $"<rect width=\"{side}\" height=\"{side}\" fill=\"{light}\"/><path d=\"{path}\" fill=\"{dark}\"/></svg>";
    }

    // ------------------------------------------------------------------ capacity, correction

    private static int RawDataModules(int version)
    {
        var result = (16 * version + 128) * version + 64;
        if (version >= 2)
        {
            var align = version / 7 + 2;
            result -= (25 * align - 10) * align - 55;
            if (version >= 7)
                result -= 36;
        }

        return result;
    }

    /// <summary>Data bytes of a version (M correction).</summary>
    public static int DataCodewords(int version) => RawDataModules(version) / 8 - _EccPerBlock[version] * _Blocks[version];

    private static void Append(List<bool> bits, int value, int length)
    {
        for (var i = length - 1; i >= 0; i--)
            bits.Add(((value >> i) & 1) != 0);
    }

    private static byte[] Interleave(int version, byte[] data)
    {
        var blocks = _Blocks[version];
        var ecc = _EccPerBlock[version];
        var raw = RawDataModules(version) / 8;
        var shortBlocks = blocks - raw % blocks;
        var shortLength = raw / blocks;
        var divisor = Divisor(ecc);
        var list = new List<byte[]>();
        for (int i = 0, k = 0; i < blocks; i++)
        {
            var length = shortLength - ecc + (i < shortBlocks ? 0 : 1);
            var dat = data.AsSpan(k, length).ToArray();
            k += length;
            // Short blocks completed with an empty byte (never written): all have the same length for interleaving.
            byte[] padding = i < shortBlocks ? [0] : [];
            list.Add([.. dat, .. padding, .. Remainder(dat, divisor)]);
        }

        var result = new List<byte>(raw);
        for (var i = 0; i < list[0].Length; i++)
            for (var j = 0; j < list.Count; j++)
                if (i != shortLength - ecc || j >= shortBlocks)
                    result.Add(list[j][i]);
        return [.. result];
    }

    private static byte[] Divisor(int degree)
    {
        var result = new byte[degree];
        result[degree - 1] = 1;
        byte root = 1;
        for (var i = 0; i < degree; i++)
        {
            for (var j = 0; j < degree; j++)
            {
                result[j] = Multiply(result[j], root);
                if (j + 1 < degree)
                    result[j] ^= result[j + 1];
            }

            root = Multiply(root, 0x02);
        }

        return result;
    }

    private static byte[] Remainder(byte[] data, byte[] divisor)
    {
        var result = new byte[divisor.Length];
        foreach (var b in data)
        {
            var factor = (byte)(b ^ result[0]);
            Array.Copy(result, 1, result, 0, result.Length - 1);
            result[^1] = 0;
            for (var i = 0; i < result.Length; i++)
                result[i] ^= Multiply(divisor[i], factor);
        }

        return result;
    }

    private static byte Multiply(byte x, byte y)
    {
        var z = 0;
        for (var i = 7; i >= 0; i--)
        {
            z = (z << 1) ^ ((z >> 7) * 0x11D);
            z ^= ((y >> i) & 1) * x;
        }

        return (byte)z;
    }

    // ------------------------------------------------------------------ dessin

    private void Draw(byte[] codewords)
    {
        for (var i = 0; i < Size; i++)
        {
            Set(6, i, i % 2 == 0);
            Set(i, 6, i % 2 == 0);
        }

        Finder(3, 3);
        Finder(Size - 4, 3);
        Finder(3, Size - 4);
        var positions = AlignmentPositions();
        for (var i = 0; i < positions.Length; i++)
            for (var j = 0; j < positions.Length; j++)
                if (!(i == 0 && j == 0) && !(i == 0 && j == positions.Length - 1) && !(i == positions.Length - 1 && j == 0))
                    Alignment(positions[i], positions[j]);
        FormatBits(0);
        VersionBits();
        Codewords(codewords);

        var best = (Mask: 0, Penalty: int.MaxValue);
        for (var mask = 0; mask < 8; mask++)
        {
            ApplyMask(mask);
            FormatBits(mask);
            var penalty = Penalty();
            if (penalty < best.Penalty)
                best = (mask, penalty);
            ApplyMask(mask);
        }

        Mask = best.Mask;
        ApplyMask(Mask);
        FormatBits(Mask);
    }

    private void Set(int x, int y, bool dark)
    {
        _Modules[y, x] = dark;
        _Function[y, x] = true;
    }

    private void Finder(int x, int y)
    {
        for (var dy = -4; dy <= 4; dy++)
            for (var dx = -4; dx <= 4; dx++)
            {
                var distance = Math.Max(Math.Abs(dx), Math.Abs(dy));
                if (x + dx >= 0 && x + dx < Size && y + dy >= 0 && y + dy < Size)
                    Set(x + dx, y + dy, distance != 2 && distance != 4);
            }
    }

    private void Alignment(int x, int y)
    {
        for (var dy = -2; dy <= 2; dy++)
            for (var dx = -2; dx <= 2; dx++)
                Set(x + dx, y + dy, Math.Max(Math.Abs(dx), Math.Abs(dy)) != 1);
    }

    private int[] AlignmentPositions()
    {
        if (Version == 1)
            return [];
        var count = Version / 7 + 2;
        var step = (Version * 4 + count * 2 + 1) / (count * 2 - 2) * 2;
        var result = new int[count];
        result[0] = 6;
        for (int i = count - 1, position = Size - 7; i >= 1; i--, position -= step)
            result[i] = position;
        return result;
    }

    private void FormatBits(int mask)
    {
        // M correction: bits 00; remainder of the BCH code (0x537), then the fixed mask 0x5412.
        var data = mask;
        var rem = data;
        for (var i = 0; i < 10; i++)
            rem = (rem << 1) ^ ((rem >> 9) * 0x537);
        var bits = ((data << 10) | rem) ^ 0x5412;
        bool Bit(int i) => ((bits >> i) & 1) != 0;
        for (var i = 0; i <= 5; i++)
            Set(8, i, Bit(i));
        Set(8, 7, Bit(6));
        Set(8, 8, Bit(7));
        Set(7, 8, Bit(8));
        for (var i = 9; i < 15; i++)
            Set(14 - i, 8, Bit(i));
        for (var i = 0; i < 8; i++)
            Set(Size - 1 - i, 8, Bit(i));
        for (var i = 8; i < 15; i++)
            Set(8, Size - 15 + i, Bit(i));
        Set(8, Size - 8, true);
    }

    private void VersionBits()
    {
        if (Version < 7)
            return;
        var rem = Version;
        for (var i = 0; i < 12; i++)
            rem = (rem << 1) ^ ((rem >> 11) * 0x1F25);
        var bits = (Version << 12) | rem;
        for (var i = 0; i < 18; i++)
        {
            var bit = ((bits >> i) & 1) != 0;
            int a = Size - 11 + i % 3, b = i / 3;
            Set(a, b, bit);
            Set(b, a, bit);
        }
    }

    private void Codewords(byte[] data)
    {
        var i = 0;
        for (var right = Size - 1; right >= 1; right -= 2)
        {
            if (right == 6)
                right = 5;
            for (var vert = 0; vert < Size; vert++)
                for (var j = 0; j < 2; j++)
                {
                    var x = right - j;
                    var y = ((right + 1) & 2) == 0 ? Size - 1 - vert : vert;
                    if (!_Function[y, x] && i < data.Length * 8)
                    {
                        _Modules[y, x] = ((data[i >> 3] >> (7 - (i & 7))) & 1) != 0;
                        i++;
                    }
                }
        }
    }

    private void ApplyMask(int mask)
    {
        for (var y = 0; y < Size; y++)
            for (var x = 0; x < Size; x++)
            {
                var invert = mask switch
                {
                    0 => (x + y) % 2 == 0,
                    1 => y % 2 == 0,
                    2 => x % 3 == 0,
                    3 => (x + y) % 3 == 0,
                    4 => (x / 3 + y / 2) % 2 == 0,
                    5 => x * y % 2 + x * y % 3 == 0,
                    6 => (x * y % 2 + x * y % 3) % 2 == 0,
                    _ => ((x + y) % 2 + x * y % 3) % 2 == 0
                };
                if (invert && !_Function[y, x])
                    _Modules[y, x] = !_Modules[y, x];
            }
    }

    /// <summary>Penalties: runs of 5 modules or more (rows, columns), 2×2 blocks of one color, deviation from 50% dark.</summary>
    private int Penalty()
    {
        var penalty = 0;
        for (var a = 0; a < Size; a++)
        {
            int rowRun = 1, colRun = 1;
            for (var b = 1; b < Size; b++)
            {
                rowRun = _Modules[a, b] == _Modules[a, b - 1] ? rowRun + 1 : 1;
                colRun = _Modules[b, a] == _Modules[b - 1, a] ? colRun + 1 : 1;
                penalty += (rowRun == 5 ? 3 : rowRun > 5 ? 1 : 0) + (colRun == 5 ? 3 : colRun > 5 ? 1 : 0);
            }
        }

        var dark = 0;
        for (var y = 0; y < Size; y++)
            for (var x = 0; x < Size; x++)
            {
                if (_Modules[y, x])
                    dark++;
                if (x + 1 < Size && y + 1 < Size && _Modules[y, x] == _Modules[y, x + 1] && _Modules[y, x] == _Modules[y + 1, x]
                    && _Modules[y, x] == _Modules[y + 1, x + 1])
                    penalty += 3;
            }

        var total = Size * Size;
        return penalty + (Math.Abs(dark * 20 - total * 10) + total - 1) / total * 10;
    }
}
