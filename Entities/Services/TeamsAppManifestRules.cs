using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Entities.Services;

/// <summary>What is needed to write the manifest: Entra application, configured name, public address (https), readable description.</summary>
public sealed record TeamsAppManifestInput(string ClientId, string AppName, string PublicUrl, string Description);

/// <summary>
///     Pure core of the wilco Teams app: the small package (manifest.json + two icons) that the Teams administrator
///     uploads once so that personal notifications (activity feed, Graph <c>sendActivityNotification</c>) arrive. The name comes
///     from the application setting (never hardcoded); the identifier of the Teams app is derived in a stable way from the Entra one.
/// </summary>
public static class TeamsAppManifestRules
{
    /// <summary>Declared activity type (the same as the one sent by <c>GraphPersonalTeams</c>).</summary>
    public const string ActivityType = "wilcoAlert";

    private const string Schema = "https://developer.microsoft.com/json-schemas/teams/v1.17/MicrosoftTeams.schema.json";

    private const string AccentColor = "#1F3A5F";

    private static readonly JsonSerializerOptions _Json = new() { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>Stable identifier of the Teams app: a GUID derived from the Entra application identifier.</summary>
    public static Guid AppId(string clientId)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes("teams-app:" + clientId.Trim().ToLowerInvariant()));
        var bytes = hash.AsSpan(0, 16).ToArray();
        bytes[6] = (byte)((bytes[6] & 0x0F) | 0x50);
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80);
        return new Guid(bytes);
    }

    /// <summary>manifest.json (schema 1.17).</summary>
    public static string Manifest(TeamsAppManifestInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var url = input.PublicUrl.TrimEnd('/');
        var host = new Uri(url).Host;
        var manifest = new JsonObject
        {
            ["$schema"] = Schema,
            ["manifestVersion"] = "1.17",
            ["version"] = "1.0.0",
            ["id"] = AppId(input.ClientId).ToString(),
            ["developer"] = new JsonObject { ["name"] = input.AppName, ["websiteUrl"] = url, ["privacyUrl"] = url, ["termsOfUseUrl"] = url },
            ["name"] = new JsonObject { ["short"] = Cut(input.AppName, 30), ["full"] = Cut(input.AppName, 100) },
            ["description"] = new JsonObject { ["short"] = Cut(input.Description, 80), ["full"] = Cut(input.Description, 4000) },
            ["icons"] = new JsonObject { ["color"] = "color.png", ["outline"] = "outline.png" },
            ["accentColor"] = AccentColor,
            ["activities"] = new JsonObject
            {
                ["activityTypes"] = new JsonArray(new JsonObject
                {
                    ["type"] = ActivityType, ["description"] = "Alerte", ["templateText"] = "{message}",
                }),
            },
            ["webApplicationInfo"] = new JsonObject { ["id"] = input.ClientId.Trim(), ["resource"] = $"api://{host}/{input.ClientId.Trim()}" },
        };
        return manifest.ToJsonString(_Json);
    }

    /// <summary>File name: "&lt;application name&gt;-teams.zip" in lowercase, letters and digits only.</summary>
    public static string FileName(string appName)
    {
        var slug = new string([.. appName.ToLowerInvariant().Where(char.IsAsciiLetterOrDigit)]);
        return (slug.Length == 0 ? "app" : slug) + "-teams.zip";
    }

    /// <summary>The package: manifest.json, color.png (192×192) and outline.png (32×32).</summary>
    public static byte[] Package(TeamsAppManifestInput input)
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            Add(zip, "manifest.json", Encoding.UTF8.GetBytes(Manifest(input)));
            Add(zip, "color.png", ColorIcon());
            Add(zip, "outline.png", OutlineIcon());
        }

        return stream.ToArray();
    }

    /// <summary>192×192 color icon: navy background, white ring.</summary>
    public static byte[] ColorIcon() => Png(192, (x, y) =>
    {
        var d = Distance(x, y, 192);
        return d is >= 52 and <= 76 ? (255, 255, 255, 255) : (0x1F, 0x3A, 0x5F, 255);
    });

    /// <summary>32×32 outline icon: white on transparent (Teams requirement).</summary>
    public static byte[] OutlineIcon() => Png(32, (x, y) =>
    {
        var d = Distance(x, y, 32);
        return d is >= 8 and <= 12 ? (255, 255, 255, 255) : (0, 0, 0, 0);
    });

    private static double Distance(int x, int y, int size)
    {
        var c = (size - 1) / 2.0;
        return Math.Sqrt(((x - c) * (x - c)) + ((y - c) * (y - c)));
    }

    private static string Cut(string value, int max) => value.Length <= max ? value : value[..max];

    private static void Add(ZipArchive zip, string name, byte[] content)
    {
        var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
        using var output = entry.Open();
        output.Write(content);
    }

    /// <summary>8-bit RGBA PNG without an image library (square of <paramref name="size" />, pixel given by <paramref name="pixel" />).</summary>
    private static byte[] Png(int size, Func<int, int, (int R, int G, int B, int A)> pixel)
    {
        var raw = new byte[size * ((size * 4) + 1)];
        var i = 0;
        for (var y = 0; y < size; y++)
        {
            raw[i++] = 0;
            for (var x = 0; x < size; x++)
            {
                var (r, g, b, a) = pixel(x, y);
                raw[i++] = (byte)r;
                raw[i++] = (byte)g;
                raw[i++] = (byte)b;
                raw[i++] = (byte)a;
            }
        }

        using var data = new MemoryStream();
        using (var z = new ZLibStream(data, CompressionLevel.Optimal, leaveOpen: true))
            z.Write(raw);
        using var png = new MemoryStream();
        png.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        var header = new byte[13];
        WriteInt(header, 0, size);
        WriteInt(header, 4, size);
        header[8] = 8;
        header[9] = 6;
        Chunk(png, "IHDR", header);
        Chunk(png, "IDAT", data.ToArray());
        Chunk(png, "IEND", []);
        return png.ToArray();
    }

    private static void Chunk(Stream png, string type, byte[] data)
    {
        var length = new byte[4];
        WriteInt(length, 0, data.Length);
        png.Write(length);
        var body = new byte[4 + data.Length];
        Encoding.ASCII.GetBytes(type, body);
        data.CopyTo(body, 4);
        png.Write(body);
        var crc = new byte[4];
        WriteInt(crc, 0, unchecked((int)Crc32(body)));
        png.Write(crc);
    }

    private static void WriteInt(byte[] target, int offset, int value)
    {
        target[offset] = (byte)(value >> 24);
        target[offset + 1] = (byte)(value >> 16);
        target[offset + 2] = (byte)(value >> 8);
        target[offset + 3] = (byte)value;
    }

    private static uint Crc32(byte[] data)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var b in data)
        {
            crc ^= b;
            for (var k = 0; k < 8; k++)
                crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
        }

        return ~crc;
    }
}
