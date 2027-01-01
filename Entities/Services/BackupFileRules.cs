using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     Files of a PBS backup: Proxmox paths (file-restore/list and /download, path in base64), displayed
///     names (disk, partition), original folder in the VM, reasons to gray out "Restore into the VM" (guest agent, 60 KB at most),
///     content sent to the agent, name of the .zip, search. Pure core.
/// </summary>
public static partial class BackupFileRules
{
    /// <summary>
    ///     Largest content Proxmox accepts for agent/file-write ("content" field, 60 KiB): a Proxmox limit, not a setting. A
    ///     binary file goes as base64 (one third more): 45 KiB at most.
    /// </summary>
    public const int AgentWriteLimit = 60 * 1024;

    /// <summary>"Beside": the copy from the backup carries this suffix, the current one does not move.</summary>
    public const string BesideSuffix = ".restauré";

    /// <summary>"Instead": the current one is first copied under this suffix.</summary>
    public const string BeforeSuffix = ".avant";

    /// <summary>Copies of the replaced file kept side by side, at most (each one is looked for through the guest agent).</summary>
    public const int MaxKeptCopies = 20;

    /// <summary>Name of the nth copy of the replaced file: ".avant", then ".avant-2"…</summary>
    public static string KeptName(string target, int copy) =>
        copy <= 1 ? target + BeforeSuffix : string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{target}{BeforeSuffix}-{copy}");

    /// <summary>Maximum length of a path (backup or VM).</summary>
    public const int MaxPathLength = 1024;

    /// <summary>Browsable backup: PBS only (Proxmox does not browse a vzdump archive).</summary>
    public static bool IsBrowsable(BackupDto backup)
    {
        ArgumentNullException.ThrowIfNull(backup);
        return backup.Format is "pbs-vm" or "pbs-ct";
    }

    /// <summary>
    ///     Volume of a PBS backup ("pbs:backup/vm/101/2026-10-23T04:22:13Z"): its storage, container or VM, its number; null if it does not have
    ///     this form (a vzdump archive cannot be browsed).
    /// </summary>
    public static (string Storage, bool Container, int VmId)? ParseVolume(string? volume) =>
        volume is { Length: <= MaxPathLength } && VolumeRegex().Match(volume) is { Success: true } m
        && int.TryParse(m.Groups["id"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var id)
            ? (m.Groups["storage"].Value, m.Groups["type"].Value == "ct", id)
            : null;

    /// <summary>
    ///     Clean path within the backup: "/" at the start, non-empty segments, without ".", "..", control character or "\"; null if it
    ///     is not. The root is "/".
    /// </summary>
    public static string? Normalize(string? path)
    {
        if (path is null || path.Length > MaxPathLength || path.Any(c => char.IsControl(c) || c == '\\'))
            return null;
        var segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        return segments.Any(s => s is "." or "..") ? null : "/" + string.Join('/', segments);
    }

    /// <summary>Path as Proxmox expects it (file-restore: "filepath" in base64).</summary>
    public static string Encode(string path) => Convert.ToBase64String(Encoding.UTF8.GetBytes(path));

    /// <summary>Target that a passkey signs for a file or a folder of a backup, its path as sent to Proxmox (<see cref="Encode" />).</summary>
    public static string SignedTarget(string volume, string encodedPath) =>
        SignedTargetPrefix + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(volume + "\n" + encodedPath)));

    public const string SignedTargetPrefix = "file/";

    /// <summary>"filepath" of a Proxmox answer turned back into a path; null if it is not base64.</summary>
    public static string? Decode(string? encoded)
    {
        if (string.IsNullOrEmpty(encoded))
            return null;
        var buffer = new byte[encoded.Length];
        return Convert.TryFromBase64String(encoded, buffer, out var written) ? Encoding.UTF8.GetString(buffer, 0, written) : null;
    }

    public static IReadOnlyList<string> Segments(string path) => path.Split('/', StringSplitOptions.RemoveEmptyEntries);

    public static string Join(string folder, string name) => folder.TrimEnd('/') + "/" + name;

    public static string Parent(string path)
    {
        var segments = Segments(path);
        return segments.Count <= 1 ? "/" : "/" + string.Join('/', segments.Take(segments.Count - 1));
    }

    public static string Name(string path) => Segments(path) is { Count: > 0 } s ? s[^1] : "/";

    /// <summary>
    ///     Nature of an item from the Proxmox "type" (d folder, f file, h hard link, l link, v virtual) and its place: at the root,
    ///     a disk (archive); under "part", "lvm" or "zpool", a partition; another virtual one is browsed like a folder.
    /// </summary>
    public static BackupFileKind Kind(string? type, string path)
    {
        var segments = Segments(path);
        return type switch
        {
            "v" when segments.Count == 1 => BackupFileKind.Disk,
            // Proxmox types the partitions of a disk as "d" (otherwise, "1, 2, 3, 4" with no icon or "Partition N" in the tree): the path
            // of a disk ("drive-…") identifies them, not the type; under a container, a "part" folder remains a folder.
            "v" or "d" when segments.Count >= 3 && segments[1] is "part" or "lvm" or "zpool" && IsPartitionDepth(segments) && DiskRegex().IsMatch(segments[0]) => BackupFileKind.Partition,
            "v" or "d" => BackupFileKind.Directory,
            "f" or "h" => BackupFileKind.File,
            "l" => BackupFileKind.Link,
            _ => BackupFileKind.Other
        };
    }

    /// <summary>Root item to hide: the internal files of the backup (index.json.blob, qemu-server.conf.blob, log).</summary>
    public static bool IsInternal(string path) =>
        Segments(path) is [var only] && (only.EndsWith(".blob", StringComparison.Ordinal) || only.EndsWith(".log", StringComparison.Ordinal));

    /// <summary>
    ///     Displayed name of a segment: "drive-scsi0.img.fidx" → "Disk scsi0", "root.pxar.didx" → "root", "part" → "Partitions",
    ///     "2" under "part" → "Partition 2"; a folder keeps its name.
    /// </summary>
    public static string Label(string path)
    {
        var segments = Segments(path);
        if (segments.Count == 0)
            return "/";
        var name = segments[^1];
        if (segments.Count == 1)
        {
            return DiskRegex().Match(name) is { Success: true } disk
                ? string.Format(CultureInfo.CurrentCulture, Messages.BackupFiles_Disk, disk.Groups["drive"].Value)
                : PxarRegex().Match(name) is { Success: true } pxar ? pxar.Groups["name"].Value : name;
        }

        return segments.Count == 2 && name == "part" ? Messages.BackupFiles_Partitions
            : segments.Count == 3 && segments[1] == "part" ? string.Format(CultureInfo.CurrentCulture, Messages.BackupFiles_Partition, name)
            : name;
    }

    /// <summary>Short name of a segment for the breadcrumb ("scsi0 › Partition 2 › inetpub"): the disk without "Disk".</summary>
    public static string ShortLabel(string path) =>
        Segments(path) is [var only] && DiskRegex().Match(only) is { Success: true } disk ? disk.Groups["drive"].Value : Label(path);

    /// <summary>
    ///     Folders in the partition's file system, without the disk or the partition: "/drive-scsi0.img.fidx/part/2/inetpub/wwwroot"
    ///     → [inetpub, wwwroot]; container ("/root.pxar.didx/etc") → [etc]; null outside a file system (root, disk).
    /// </summary>
    public static IReadOnlyList<string>? InFileSystem(string path)
    {
        var segments = Segments(path);
        if (segments.Count == 0)
            return null;
        if (PxarRegex().IsMatch(segments[0]))
            return segments.Skip(1).ToList();
        var skip = segments.Count >= 2 ? segments[1] switch { "part" or "zpool" => 3, "lvm" => 4, "raw" => 2, _ => 1 } : 1;
        return segments.Count >= skip ? segments.Skip(skip).ToList() : null;
    }

    /// <summary>
    ///     Original folder in the VM, suggested in "Put back into": Windows "C:\inetpub\wwwroot\", otherwise "/etc/nginx". The drive
    ///     letter is not in the backup: C:, editable.
    /// </summary>
    public static string TargetDirectory(bool windows, string folderPath)
    {
        var inside = InFileSystem(folderPath) ?? [];
        return windows ? @"C:\" + string.Concat(inside.Select(s => s + @"\")) : "/" + string.Join('/', inside);
    }

    public static bool IsWindows(string? osType) => osType?.StartsWith('w') == true;

    /// <summary>
    ///     Windows partition based on its root ("Windows" and "Program Files" or "Users"): the Proxmox OS type may be missing or
    ///     wrong ("other"), the content of the backup does not lie.
    /// </summary>
    public static bool LooksLikeWindows(IEnumerable<string> rootNames)
    {
        var names = rootNames.ToHashSet(StringComparer.OrdinalIgnoreCase);
        return names.Contains("Windows") && (names.Contains("Program Files") || names.Contains("Users"));
    }

    /// <summary>Root of the file system that contains this path ("/drive-scsi0.img.fidx/part/2"); null outside a partition.</summary>
    public static string? FileSystemRoot(string path)
    {
        var segments = Segments(path);
        var inside = InFileSystem(path);
        return inside is null || segments.Count == 0 || segments.Count - inside.Count < 1 ? null
            : "/" + string.Join('/', segments.Take(segments.Count - inside.Count));
    }

    /// <summary>Path of the file in a folder of the VM, with that folder's separator ("C:\…\web.config", "/etc/hosts").</summary>
    public static string TargetFile(string directory, string name)
    {
        var windows = WindowsPathRegex().IsMatch(directory);
        var separator = windows ? '\\' : '/';
        return directory.TrimEnd(separator) + separator + name;
    }

    /// <summary>
    ///     VM folder accepted: full path ("C:\folder\" or "/folder"), without "..", control character or character forbidden
    ///     by Windows; null if it is valid, otherwise the message.
    /// </summary>
    public static string? TargetDirectoryError(string? directory)
    {
        var d = directory?.Trim() ?? "";
        var windows = WindowsPathRegex().IsMatch(d);
        var valid = d.Length is > 0 and <= MaxPathLength
                    && (windows || d.StartsWith('/'))
                    && !d.Any(char.IsControl)
                    && !(windows ? d[2..].Any(c => c is '/' or ':' or '*' or '?' or '"' or '<' or '>' or '|') : d.Contains('\\', StringComparison.Ordinal))
                    && !d.Split('/', '\\').Any(s => s is "." or "..");
        return valid ? null : Messages.BackupFiles_Error_Target;
    }

    /// <summary>
    ///     Reason to gray out "Restore into the VM" (null: possible): a single file, a running QEMU VM with the guest agent, 60 KB at
    ///     most. In the order in which the person can fix it.
    /// </summary>
    public static string? RestoreRefusal(IReadOnlyList<BackupFileEntry> selection, bool container, bool running, bool agent)
    {
        ArgumentNullException.ThrowIfNull(selection);
        if (container)
            return Messages.BackupFiles_Refusal_Container;
        if (selection.Count > 1)
            return Messages.BackupFiles_Refusal_Many;
        if (selection is [{ Kind: not BackupFileKind.File }])
            return Messages.BackupFiles_Refusal_Folder;
        if (selection is [{ Size: > AgentWriteLimit }])
            return Messages.BackupFiles_Refusal_TooBig;
        if (!running)
            return Messages.BackupFiles_Refusal_Stopped;
        return agent ? null : Messages.BackupFiles_Refusal_NoAgent;
    }

    /// <summary>
    ///     Content sent to agent/file-write: a UTF-8 text as is (Proxmox encodes it, "encode=1"), a binary already in base64
    ///     ("encode=0"); null if it exceeds the Proxmox limit (<see cref="AgentWriteLimit" />).
    /// </summary>
    public static (string Content, bool Encode)? AgentPayload(byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        // The Proxmox limit is on bytes: a text with accents has more bytes than characters.
        if (bytes.Length > AgentWriteLimit)
            return null;
        if (IsText(bytes, out var text))
            return text.Length <= AgentWriteLimit ? (text, true) : null;
        var encoded = Convert.ToBase64String(bytes);
        return encoded.Length <= AgentWriteLimit ? (encoded, false) : null;
    }

    /// <summary>Strict UTF-8 text, without a null character or byte order mark: sent as is to the agent.</summary>
    public static bool IsText(byte[] bytes, out string text)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        text = "";
        if (bytes.AsSpan().Contains((byte)0) || bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble))
            return false;
        try
        {
            text = new UTF8Encoding(false, true).GetString(bytes);
            return true;
        }
        catch (DecoderFallbackException)
        {
            return false;
        }
    }

    /// <summary>Content read back by the agent (agent/file-read, text) identical to the backup file.</summary>
    public static bool SameContent(byte[] original, string? readBack) =>
        readBack is not null && (IsText(original, out var text) ? text == readBack : Encoding.Latin1.GetBytes(readBack).AsSpan().SequenceEqual(original));

    /// <summary>
    ///     Name of the downloaded file: a file keeps its name; a folder "images.zip"; several items: the open folder as .zip
    ///     ("wwwroot.zip", "sauvegarde.zip" at the root).
    /// </summary>
    public static string DownloadName(IReadOnlyList<BackupFileEntry> selection, string folderPath)
    {
        ArgumentNullException.ThrowIfNull(selection);
        return selection switch
        {
            [{ Kind: BackupFileKind.File } file] => SafeFileName(file.Name),
            [var one] => SafeFileName(one.Name) + ".zip",
            _ => SafeFileName(Segments(folderPath) is { Count: > 0 } s && InFileSystem(folderPath) is { Count: > 0 } ? s[^1] : Messages.BackupFiles_ZipName) + ".zip"
        };
    }

    /// <summary>File name without a separator or control character (Content-Disposition header, .zip entry).</summary>
    public static string SafeFileName(string name)
    {
        var safe = new string(name.Select(c => char.IsControl(c) || c is '/' or '\\' or '"' or ':' or '*' or '?' or '<' or '>' or '|' ? '_' : c).ToArray()).Trim();
        return safe is "" or "." or ".." ? "fichier" : safe;
    }

    /// <summary>Name found by the search: contains the text, ignoring case and accents.</summary>
    public static bool Matches(string name, string? query) =>
        !string.IsNullOrWhiteSpace(query)
        && CultureInfo.InvariantCulture.CompareInfo.IndexOf(name, query.Trim(), CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) >= 0;

    /// <summary>Folder of a result, relative to the search folder ("api\", "admin/"), empty if it is directly in it.</summary>
    public static string RelativeFolder(string searchRoot, string entryPath, bool windows)
    {
        var root = Segments(searchRoot);
        var parent = Segments(Parent(entryPath));
        var inside = parent.Skip(root.Count).ToList();
        if (inside.Count == 0)
            return "";
        var separator = windows ? @"\" : "/";
        return string.Join(separator, inside) + separator;
    }

    /// <summary>Proxmox refusal for a partition it cannot mount ("mounting '…' failed: all mounts failed or no supported file system"): encrypted, unknown system.</summary>
    public static bool IsUnmountable(string? message) =>
        message is not null && message.Contains("mount", StringComparison.OrdinalIgnoreCase) && message.Contains("failed", StringComparison.OrdinalIgnoreCase);

    /// <summary>Guest agent error for a missing file (Linux "No such file or directory", Windows "cannot find the file").</summary>
    public static bool IsMissingFile(string? message) =>
        message is not null && (message.Contains("No such file", StringComparison.OrdinalIgnoreCase)
                                || message.Contains("cannot find the file", StringComparison.OrdinalIgnoreCase)
                                || message.Contains("cannot find the path", StringComparison.OrdinalIgnoreCase));

    /// <summary>Size of a partition (LVM and ZFS included): 3 segments under "part" and "zpool", 4 under "lvm".</summary>
    private static bool IsPartitionDepth(IReadOnlyList<string> segments) =>
        segments[1] switch { "lvm" => segments.Count == 4, _ => segments.Count == 3 };

    [GeneratedRegex(@"^(?<storage>[A-Za-z][A-Za-z0-9._-]*):backup/(?<type>vm|ct)/(?<id>\d{1,9})/(?<time>\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}Z)$")]
    private static partial Regex VolumeRegex();

    [GeneratedRegex(@"^drive-(?<drive>[a-z]+\d+)\.img\.fidx$")]
    private static partial Regex DiskRegex();

    [GeneratedRegex(@"^(?<name>.+)\.pxar\.didx$")]
    private static partial Regex PxarRegex();

    [GeneratedRegex(@"^[A-Za-z]:\\")]
    private static partial Regex WindowsPathRegex();
}
