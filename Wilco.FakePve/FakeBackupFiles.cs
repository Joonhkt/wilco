using System.IO.Compression;
using System.Text;

namespace Wilco.FakePve;

/// <summary>
///     Content of a PBS backup as seen by file-restore, in Proxmox format: at the root the disks
///     ("drive-scsi0.img.fidx", type "v"), below "part" then the partitions ("1", "2"), then the folders ("d") and files
///     ("f"). Windows VM: EFI, C: (inetpub, wwwroot…) and a second disk encrypted by BitLocker (unreadable, 500 like Proxmox); Linux:
///     /etc, /var/www, /home; container: "root.pxar.didx". Fixed sizes and dates, content derived from the path (same file, same bytes).
/// </summary>
internal static class FakeBackupFiles
{
    private const long Mib = 1L << 20;

    /// <summary>An element of the tree: folder (children), file (size, text if any) or unreadable partition.</summary>
    internal sealed record Node(string Name, string Type, long Size, int AgeDays, IReadOnlyList<Node>? Children = null, string? Text = null,
        bool Encrypted = false)
    {
        public bool IsFolder => Children is not null;
    }

    private static Node Dir(string name, int age, params Node[] children) => new(name, "d", 0, age, children);

    private static Node File(string name, long size, int age, string? text = null) => new(name, "f", text is null ? size : Encoding.UTF8.GetByteCount(text), age,
        Text: text);

    /// <summary>Root of the backup of a VM (Windows or not) or of a container.</summary>
    internal static Node Root(bool container, bool windows, string name)
    {
        if (container)
            return new Node("/", "d", 0, 0, [new Node("root.pxar.didx", "v", 8L << 30, 0, LinuxTree(name).Children)]);
        var system = windows ? WindowsTree(name) : LinuxTree(name);
        var disks = new List<Node>
        {
            new("drive-scsi0.img.fidx", "v", 60L << 30, 0,
            [
                new Node("part", "v", 0, 0,
                [
                    new Node("1", "v", 100 * Mib, 0, [Dir("EFI", 120, Dir("Boot", 120, File("bootx64.efi", 1_520_000, 120)))]),
                    new Node("2", "v", (long)(59.4 * (1L << 30)), 0, system.Children)
                ])
            ])
        };
        if (windows)
        {
            disks.Add(new Node("drive-scsi1.img.fidx", "v", 200L << 30, 0,
                [new Node("part", "v", 0, 0, [new Node("1", "v", 200L << 30, 0, [], Encrypted: true)])]));
        }

        return new Node("/", "d", 0, 0, disks);
    }

    private static Node WindowsTree(string name) => Dir("/", 0,
        Dir("inetpub", 40,
            Dir("logs", 2, Dir("LogFiles", 2)),
            Dir("wwwroot", 1,
                Dir("admin", 9, File("web.config", 1_126, 9, WebConfig(name, "admin", 1_126)), File("index.html", 18_400, 9)),
                Dir("api", 1, File("web.config", 1_843, 1, WebConfig(name, "api", 1_843)), File("appsettings.json", 2_210, 1, Json(name, 2_210))),
                Dir("App_Data", 51),
                Dir("css", 3, File("site.css", 38_200, 3), File("print.css", 4_100, 40)),
                Dir("images", 3, File("logo.png", 24_800, 60), File("banner.jpg", 2_480_000, 3), File("fond.jpg", 3_120_000, 3),
                    File("icones.svg", 61_200, 20)),
                Dir("js", 2, File("app.js", 412_000, 2), File("vendor.js", 1_830_000, 30)),
                File("appsettings.json", 2_355, 1, Json(name, 2_355)),
                File("favicon.ico", 15_360, 234),
                File("Global.asax", 1_126, 51, "<%@ Application Codebehind=\"Global.asax.cs\" Inherits=\"Site.Global\" Language=\"C#\" %>\r\n"),
                File("index.html", 131_400, 2),
                File("robots.txt", 96, 234, "User-agent: *\r\nDisallow: /admin/\r\nDisallow: /api/\r\n"),
                File("web.config", 4_301, 1, WebConfig(name, "site", 4_301)))),
        Dir("Program Files", 60, Dir("IIS", 60, File("README.txt", 2_000, 60))),
        Dir("ProgramData", 30),
        Dir("Users", 20, Dir("Administrateur", 20, Dir("Documents", 20, File("notes.txt", 812, 20, Notes(name, 812))))),
        Dir("Windows", 30, Dir("System32", 30, Dir("drivers", 30, Dir("etc", 30, File("hosts", 824, 30, Hosts(name, 824)))))));

    private static Node LinuxTree(string name) => Dir("/", 0,
        Dir("etc", 1,
            File("fstab", 612, 90, "UUID=6b1c0e2a / ext4 errors=remount-ro 0 1\n/swapfile none swap sw 0 0\n"),
            File("hosts", 221, 30, Hosts(name, 221)),
            File("hostname", name.Length + 1, 90, name + "\n"),
            Dir("nginx", 4, File("nginx.conf", 1_482, 40, Nginx(name, 1_482)),
                Dir("sites-enabled", 4, File("default", 954, 4, Nginx(name, 954))))),
        Dir("home", 10, Dir("deploy", 10, File(".bashrc", 3_771, 100), File("notes.txt", 812, 10, Notes(name, 812)))),
        Dir("srv", 30),
        Dir("var", 1,
            Dir("log", 0, File("syslog", 12_400_000, 0), File("auth.log", 380_000, 0)),
            Dir("www", 2, Dir("html", 2, File("index.html", 131_400, 2), File("robots.txt", 64, 120, "User-agent: *\nDisallow: /admin/\n")))));

    private static string Pad(string text, int size, string comment)
    {
        var builder = new StringBuilder(text);
        var line = 0;
        while (Encoding.UTF8.GetByteCount(builder.ToString()) < size)
            builder.Append(comment.Replace("{n}", (++line).ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal));
        var bytes = Encoding.UTF8.GetBytes(builder.ToString());
        return Encoding.UTF8.GetString(bytes, 0, Math.Min(size, bytes.Length));
    }

    private static string WebConfig(string vm, string part, int size) => Pad(
        $"<?xml version=\"1.0\" encoding=\"utf-8\"?>\r\n<configuration>\r\n  <appSettings>\r\n    <add key=\"Site\" value=\"{vm}\" />\r\n" +
        $"    <add key=\"Partie\" value=\"{part}\" />\r\n  </appSettings>\r\n  <system.webServer>\r\n    <defaultDocument enabled=\"true\" />\r\n" +
        "  </system.webServer>\r\n</configuration>\r\n", size, "<!-- reglage {n} -->\r\n");

    private static string Json(string vm, int size) => Pad($"{{\r\n  \"Site\": \"{vm}\",\r\n  \"Logging\": {{ \"LogLevel\": {{ \"Default\": \"Information\" }} }}\r\n}}\r\n",
        size, " ");

    private static string Hosts(string vm, int size) => Pad($"127.0.0.1 localhost\n127.0.1.1 {vm}\n", size, "# ligne {n}\n");

    private static string Nginx(string vm, int size) => Pad($"server {{\n  listen 80;\n  server_name {vm};\n  root /var/www/html;\n}}\n", size, "# {n}\n");

    private static string Notes(string vm, int size) => Pad($"Notes de {vm}\n", size, "- point {n}\n");

    /// <summary>Element at the given path ("/drive-scsi0.img.fidx/part/2/inetpub"); null if it does not exist.</summary>
    internal static Node? Find(Node root, string path)
    {
        var node = root;
        foreach (var segment in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (node.Encrypted)
                return node;
            node = node.Children?.FirstOrDefault(c => c.Name == segment);
            if (node is null)
                return null;
        }

        return node;
    }

    /// <summary>Encrypted partition crossed by this path: Proxmox does not mount it.</summary>
    internal static bool CrossesEncrypted(Node root, string path)
    {
        var node = root;
        foreach (var segment in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            node = node.Children?.FirstOrDefault(c => c.Name == segment);
            if (node is null)
                return false;
            if (node.Encrypted)
                return true;
        }

        return false;
    }

    /// <summary>Bytes of a file: its text, otherwise bytes derived from its path.</summary>
    internal static byte[] Content(Node file, string path)
    {
        if (file.Text is { } text)
            return Encoding.UTF8.GetBytes(text);
        var bytes = new byte[file.Size];
        new Random(StringComparer.Ordinal.GetHashCode(path) ^ (int)file.Size).NextBytes(bytes);
        return bytes;
    }

    /// <summary>A folder as .zip, like file-restore/download without "tar": each file under its relative path.</summary>
    internal static byte[] Zip(Node folder, string path)
    {
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, true))
            Add(zip, folder, path, folder.Name.Trim('/') is { Length: > 0 } top ? top + "/" : "");
        return buffer.ToArray();

        static void Add(ZipArchive zip, Node node, string path, string prefix)
        {
            if (node.Children is { Count: 0 })
                zip.CreateEntry(prefix);
            foreach (var child in node.Children ?? [])
            {
                var childPath = path.TrimEnd('/') + "/" + child.Name;
                if (child.IsFolder)
                    Add(zip, child, childPath, prefix + child.Name + "/");
                else
                {
                    var entry = zip.CreateEntry(prefix + child.Name, CompressionLevel.Fastest);
                    using var stream = entry.Open();
                    stream.Write(Content(child, childPath));
                }
            }
        }
    }
}
