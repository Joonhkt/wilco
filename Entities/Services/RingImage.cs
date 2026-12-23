using System.IO.Compression;
using System.Text;

namespace Entities.Services;

/// <summary>
///     Ring of the report mail as a PNG image (pure core, tested): mail clients (Outlook, Gmail) do not display SVG. Grey track, colored
///     arc clockwise from the top (rounded ends), number in the center drawn with strokes, transparent background; anti-aliased to the pixel.
///     Drawn at twice its display size for high-density screens.
/// </summary>
public static class RingImage
{
    private const int Scale = 2;

    /// <summary>Stroke glyphs, in a box of height 1 (0 at the top): width and paths.</summary>
    private static readonly Dictionary<char, (double Width, (double X, double Y)[][] Strokes)> _Glyphs = BuildGlyphs();

    /// <summary>
    ///     PNG of a ring of <paramref name="size" /> displayed px: <paramref name="fraction" /> (0 to 1) of arc in the given color, or the thin
    ///     track alone (null: a number with no scale); <paramref name="text" /> in the center.
    /// </summary>
    public static byte[] Png(int size, double? fraction, string color, string text, int thickness, double textHeight)
    {
        var px = size * Scale;
        var rgba = new byte[px * px * 4];
        var (cr, cg, cb) = Rgb(color);
        var center = px / 2d;
        var stroke = (fraction is null ? Math.Max(1, thickness / 2.5) : thickness) * Scale;
        var radius = center - stroke / 2 - Scale;
        var arc = fraction is { } f ? Math.Clamp(f, 0, 1) * 2 * Math.PI : 0;
        var (endX, endY) = (center + radius * Math.Sin(arc), center - radius * Math.Cos(arc));
        var (startX, startY) = (center, center - radius);
        // Text too wide for the inside of the ring: smaller.
        var inner = 2 * (radius - stroke / 2) * 0.82;
        var height = Width(text) is > 0 and var width ? Math.Min(textHeight * Scale, inner / width) : textHeight * Scale;
        var glyph = Layout(text, height, center);
        var weight = height * 0.085;

        for (var y = 0; y < px; y++)
        {
            for (var x = 0; x < px; x++)
            {
                var (sx, sy) = (x + 0.5, y + 0.5);
                var (dx, dy) = (sx - center, sy - center);
                var r = Math.Sqrt(dx * dx + dy * dy);
                var track = Coverage(Math.Abs(r - radius), stroke / 2);
                var pixel = Blend(default, (0xE3, 0xE7, 0xED, track));
                if (fraction is not null && arc > 0)
                {
                    var angle = Math.Atan2(dx, -dy);
                    if (angle < 0)
                        angle += 2 * Math.PI;
                    var distance = angle <= arc
                        ? Math.Abs(r - radius)
                        : Math.Min(Distance(sx, sy, startX, startY), Distance(sx, sy, endX, endY));
                    pixel = Blend(pixel, (cr, cg, cb, Coverage(distance, stroke / 2)));
                }

                var ink = glyph.Count == 0 ? 0 : Coverage(glyph.Min(s => Segment(sx, sy, s)), weight);
                pixel = Blend(pixel, (0x0E, 0x1A, 0x2B, ink));
                var i = (y * px + x) * 4;
                (rgba[i], rgba[i + 1], rgba[i + 2], rgba[i + 3]) = ((byte)pixel.R, (byte)pixel.G, (byte)pixel.B, (byte)Math.Round(pixel.A * 255));
            }
        }

        return Encode(px, px, rgba);
    }

    /// <summary>Width (height units) of a text: known glyphs, spaced; an unknown character is skipped.</summary>
    public static double Width(string text) =>
        text.Where(_Glyphs.ContainsKey).Sum(c => _Glyphs[c].Width) + Math.Max(0, text.Count(_Glyphs.ContainsKey) - 1) * 0.14;

    /// <summary>Segments of the centered text, in pixels.</summary>
    private static List<(double X1, double Y1, double X2, double Y2)> Layout(string text, double height, double center)
    {
        var segments = new List<(double, double, double, double)>();
        var x = center - Width(text) * height / 2;
        var top = center - height / 2;
        foreach (var c in text.Where(_Glyphs.ContainsKey))
        {
            var (width, strokes) = _Glyphs[c];
            foreach (var stroke in strokes)
            {
                for (var k = 0; k < stroke.Length; k++)
                {
                    var a = stroke[k];
                    var b = stroke[Math.Min(k + 1, stroke.Length - 1)];
                    if (k + 1 < stroke.Length || stroke.Length == 1)
                        segments.Add((x + a.X * height, top + a.Y * height, x + b.X * height, top + b.Y * height));
                }
            }

            x += (width + 0.14) * height;
        }

        return segments;
    }

    private static double Segment(double px, double py, (double X1, double Y1, double X2, double Y2) s)
    {
        var (vx, vy) = (s.X2 - s.X1, s.Y2 - s.Y1);
        var length = vx * vx + vy * vy;
        var t = length == 0 ? 0 : Math.Clamp(((px - s.X1) * vx + (py - s.Y1) * vy) / length, 0, 1);
        return Distance(px, py, s.X1 + t * vx, s.Y1 + t * vy);
    }

    private static double Distance(double ax, double ay, double bx, double by) => Math.Sqrt((ax - bx) * (ax - bx) + (ay - by) * (ay - by));

    /// <summary>Share of the pixel covered by a stroke of half-width <paramref name="half" /> at this distance from its axis.</summary>
    private static double Coverage(double distance, double half) => Math.Clamp(half + 0.5 - distance, 0, 1);

    /// <summary>Color laid on top ("over" operator), alpha from 0 to 1.</summary>
    private static (double R, double G, double B, double A) Blend((double R, double G, double B, double A) below, (double R, double G, double B, double A) above)
    {
        if (above.A <= 0)
            return below;
        var a = above.A + below.A * (1 - above.A);
        return (Mix(above.R, below.R), Mix(above.G, below.G), Mix(above.B, below.B), a);

        double Mix(double top, double bottom) => (top * above.A + bottom * below.A * (1 - above.A)) / a;
    }

    private static (byte R, byte G, byte B) Rgb(string hex)
    {
        var value = Convert.ToInt32(hex.TrimStart('#'), 16);
        return ((byte)(value >> 16), (byte)(value >> 8), (byte)value);
    }

    // ============================================================================ PNG

    /// <summary>8-bit RGBA PNG, unfiltered lines, zlib-compressed data.</summary>
    internal static byte[] Encode(int width, int height, byte[] rgba)
    {
        var raw = new byte[height * (width * 4 + 1)];
        for (var y = 0; y < height; y++)
            Buffer.BlockCopy(rgba, y * width * 4, raw, y * (width * 4 + 1) + 1, width * 4);

        using var compressed = new MemoryStream();
        using (var zlib = new ZLibStream(compressed, CompressionLevel.Optimal, leaveOpen: true))
            zlib.Write(raw);

        using var png = new MemoryStream();
        png.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        var header = new byte[13];
        WriteInt(header, 0, width);
        WriteInt(header, 4, height);
        (header[8], header[9], header[10], header[11], header[12]) = (8, 6, 0, 0, 0);
        Chunk(png, "IHDR", header);
        Chunk(png, "IDAT", compressed.ToArray());
        Chunk(png, "IEND", []);
        return png.ToArray();
    }

    private static void Chunk(Stream png, string type, byte[] data)
    {
        var length = new byte[4];
        WriteInt(length, 0, data.Length);
        png.Write(length);
        var body = new byte[4 + data.Length];
        Encoding.ASCII.GetBytes(type).CopyTo(body, 0);
        data.CopyTo(body, 4);
        png.Write(body);
        var crc = new byte[4];
        WriteInt(crc, 0, (int)Crc32(body));
        png.Write(crc);
    }

    private static void WriteInt(byte[] buffer, int offset, int value) =>
        (buffer[offset], buffer[offset + 1], buffer[offset + 2], buffer[offset + 3]) = ((byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value);

    private static readonly uint[] _CrcTable = Enumerable.Range(0, 256).Select(n =>
    {
        var c = (uint)n;
        for (var k = 0; k < 8; k++)
            c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
        return c;
    }).ToArray();

    internal static uint Crc32(byte[] data)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var b in data)
            crc = _CrcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
        return crc ^ 0xFFFFFFFFu;
    }

    // ============================================================================ glyphes

    private static Dictionary<char, (double, (double X, double Y)[][])> BuildGlyphs()
    {
        static (double, double)[] Ellipse(double cx, double cy, double rx, double ry) =>
            [.. Enumerable.Range(0, 33).Select(i => (cx + rx * Math.Sin(i * Math.PI / 16), cy - ry * Math.Cos(i * Math.PI / 16)))];

        static (double, double)[] Turn((double X, double Y)[] points) => [.. points.Select(p => (0.55 - p.X, 1 - p.Y))];

        (double, double)[] six =
        [
            (0.47, 0.08), (0.35, 0.02), (0.2, 0.04), (0.08, 0.18), (0.03, 0.45), (0.03, 0.7), (0.1, 0.9), (0.27, 0.99), (0.43, 0.93), (0.52, 0.76),
            (0.5, 0.58), (0.38, 0.46), (0.22, 0.45), (0.09, 0.53), (0.03, 0.66)
        ];
        return new Dictionary<char, (double, (double X, double Y)[][])>
        {
            ['0'] = (0.55, [Ellipse(0.275, 0.5, 0.25, 0.48)]),
            ['1'] = (0.45, [[(0.08, 0.2), (0.3, 0.02), (0.3, 0.98)]]),
            ['2'] = (0.55, [[(0.05, 0.24), (0.12, 0.08), (0.275, 0.02), (0.43, 0.08), (0.5, 0.24), (0.46, 0.42), (0.03, 0.98), (0.52, 0.98)]]),
            ['3'] = (0.55,
            [
                [(0.05, 0.1), (0.2, 0.02), (0.38, 0.03), (0.49, 0.14), (0.49, 0.3), (0.4, 0.43), (0.22, 0.48)],
                [(0.22, 0.48), (0.42, 0.53), (0.52, 0.66), (0.52, 0.82), (0.42, 0.95), (0.25, 0.99), (0.1, 0.95), (0.03, 0.86)]
            ]),
            ['4'] = (0.55, [[(0.4, 0.98), (0.4, 0.02), (0.02, 0.7), (0.54, 0.7)]]),
            ['5'] = (0.55,
            [
                [(0.48, 0.02), (0.1, 0.02), (0.06, 0.45), (0.2, 0.39), (0.35, 0.39), (0.48, 0.48), (0.53, 0.66), (0.5, 0.85), (0.38, 0.97), (0.22, 0.99),
                    (0.08, 0.93), (0.03, 0.85)]
            ]),
            ['6'] = (0.55, [six]),
            ['7'] = (0.55, [[(0.02, 0.02), (0.52, 0.02), (0.2, 0.98)]]),
            ['8'] = (0.55, [Ellipse(0.275, 0.26, 0.21, 0.24), Ellipse(0.275, 0.74, 0.25, 0.25)]),
            ['9'] = (0.55, [Turn(six)]),
            ['%'] = (0.78, [Ellipse(0.16, 0.2, 0.12, 0.17), Ellipse(0.62, 0.8, 0.12, 0.17), [(0.66, 0.02), (0.12, 0.98)]]),
            [','] = (0.16, [[(0.1, 0.88), (0.04, 1.08)]]),
            ['.'] = (0.12, [[(0.06, 0.94)]]),
            ['-'] = (0.42, [[(0.05, 0.6), (0.37, 0.6)]]),
            ['−'] = (0.42, [[(0.05, 0.6), (0.37, 0.6)]]),
            ['—'] = (0.7, [[(0.05, 0.55), (0.65, 0.55)]]),
            ['+'] = (0.5, [[(0.05, 0.58), (0.45, 0.58)], [(0.25, 0.38), (0.25, 0.78)]]),
            ['j'] = (0.3, [[(0.24, 0.36), (0.24, 0.96), (0.16, 1.06), (0.02, 1.06)], [(0.24, 0.12)]]),
            [' '] = (0.18, []),
            [' '] = (0.12, []),
            [' '] = (0.18, [])
        };
    }
}
