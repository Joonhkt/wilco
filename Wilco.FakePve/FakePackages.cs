using System.Collections.Concurrent;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace Wilco.FakePve;

/// <summary>
///     Fake application package repository: <c>GET /paquets/{fichier}</c> serves a zip archive with its <c>manifest.yaml</c> sheet
///     (a generic application for Windows and one for Debian); <see cref="Tamper" /> changes the served archive (its checksum changes).
/// </summary>
public sealed class FakePackagesState
{
    /// <summary>Windows package: version, web port, generated database password.</summary>
    public const string Windows = "application-demo-2.4.1.zip";

    /// <summary>Debian package without questions.</summary>
    public const string Debian = "outil-demo-1.0.0.zip";

    private const string WindowsManifest = """
        name: Application de démonstration
        version: 2.4.1
        systems: [windows-2022, windows-2025]
        install: "installeur.exe install --version 2.4.1 --port {port_web} --db-password {db_password} --host {machine} --silent"
        update: "installeur.exe update --version 2.4.1 --silent"
        port: 8443
        parameters:
          - { name: port_web, label: Port web, type: number, default: "8443" }
          - { name: db_password, label: Mot de passe de la base, type: secret }
        """;

    private const string DebianManifest = """
        name: Outil de démonstration
        version: 1.0.0
        systems: [debian-12, debian-13]
        install: "./installer.sh --quiet"
        """;

    private readonly ConcurrentDictionary<string, int> _Tampered = new(StringComparer.Ordinal);

    /// <summary>The served archive changes (one more file): its checksum is no longer the recorded one.</summary>
    public void Tamper(string file) => _Tampered.AddOrUpdate(file, 1, (_, n) => n + 1);

    /// <summary>SHA-256 checksum (lowercase hexadecimal) of the archive served now.</summary>
    public string Sha256(string file) => Convert.ToHexStringLower(SHA256.HashData(Archive(file) ?? []));

    internal byte[]? Archive(string file)
    {
        var manifest = file switch
        {
            Windows => WindowsManifest,
            Debian => DebianManifest,
            _ => null
        };
        if (manifest is null)
            return null;
        using var memory = new MemoryStream();
        using (var zip = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
        {
            // Fixed date: the same archive always has the same checksum.
            Add(zip, "manifest.yaml", manifest);
            Add(zip, "installeur.txt", "faux installeur");
            if (_Tampered.TryGetValue(file, out var n))
                Add(zip, "ajout.txt", $"changé {n} fois");
        }

        return memory.ToArray();
    }

    private static void Add(ZipArchive zip, string name, string text)
    {
        var entry = zip.CreateEntry(name, CompressionLevel.NoCompression);
        entry.LastWriteTime = new DateTimeOffset(2026, 11, 14, 12, 0, 0, TimeSpan.Zero);
        using var stream = entry.Open();
        stream.Write(Encoding.UTF8.GetBytes(text));
    }
}

internal static class FakePackagesApi
{
    public static void Map(IEndpointRouteBuilder group, FakePackagesState state) =>
        group.MapGet("/{file}", (string file) => state.Archive(file) is { } bytes ? Results.File(bytes, "application/zip", file) : Results.NotFound());
}
