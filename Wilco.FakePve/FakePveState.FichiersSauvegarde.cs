using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Wilco.FakePve;

/// <summary>
///     Files of a PBS backup, like Proxmox: GET nodes/{nœud}/storage/{stockage}/file-restore/list ("filepath"
///     path in base64, response { filepath, text, type, leaf, size, mtime }) and /download (file as is, folder as .zip); the
///     first read of a backup waits for <see cref="FakePveOptions.FileRestoreBoot" /> (read VM). Guest agent:
///     POST …/agent/file-write (60 KiB at most, base64 if encode=0) and GET …/agent/file-read; a file never written is read from the
///     system partition of the latest backup (the "current file").
/// </summary>
public sealed partial class FakePveState
{
    private const int AgentContentLimit = 60 * 1024;

    /// <summary>Backups already opened (read VM started): the next read answers right away.</summary>
    private readonly HashSet<string> _OpenedBackups = new(StringComparer.Ordinal);

    /// <summary>Files written by the guest agent: "vmid|path" → bytes.</summary>
    private readonly Dictionary<string, byte[]> _AgentFiles = new(StringComparer.Ordinal);

    /// <summary>Content of a folder of the backup.</summary>
    internal async Task<List<Dictionary<string, object?>>> FileRestoreListAsync(string storage, string? volume, string? filepath, CancellationToken ct)
    {
        var (root, path) = await OpenBackupAsync(storage, volume, filepath, ct);
        var node = FakeBackupFiles.Find(root, path) ?? throw new FakePveException(500, $"path '{path}' not found in backup");
        if (node.Encrypted || FakeBackupFiles.CrossesEncrypted(root, path))
            throw new FakePveException(500, $"mounting '{path.TrimStart('/')}' failed: all mounts failed or no supported file system");
        if (!node.IsFolder)
            throw new FakePveException(500, $"'{path}' is not a directory");
        var at = BackupTime(volume!);
        return node.Children!.Select(child =>
        {
            var childPath = path.TrimEnd('/') + "/" + child.Name;
            return new Dictionary<string, object?>
            {
                ["filepath"] = Convert.ToBase64String(Encoding.UTF8.GetBytes(childPath)),
                ["text"] = child.Name,
                ["type"] = child.Type,
                ["leaf"] = child.IsFolder ? 0 : 1,
                ["size"] = child.IsFolder && child.Type == "d" ? null : child.Size,
                ["mtime"] = child.Type == "v" ? null : at.AddDays(-child.AgeDays).AddMinutes(-StringComparer.Ordinal.GetHashCode(child.Name) % 600).ToUnixTimeSeconds()
            };
        }).ToList();
    }

    /// <summary>A file as is, a folder as .zip ("tar=1": refused here, the application does not ask for it).</summary>
    internal async Task<(byte[] Content, string ContentType)> FileRestoreDownloadAsync(string storage, string? volume, string? filepath, string? tar,
        CancellationToken ct)
    {
        var (root, path) = await OpenBackupAsync(storage, volume, filepath, ct);
        if (tar is "1" or "true")
            throw new FakePveException(501, "tar: not implemented by the fake");
        var node = FakeBackupFiles.Find(root, path) ?? throw new FakePveException(500, $"path '{path}' not found in backup");
        if (node.Encrypted || FakeBackupFiles.CrossesEncrypted(root, path))
            throw new FakePveException(500, $"mounting '{path.TrimStart('/')}' failed: all mounts failed or no supported file system");
        return node.IsFolder ? (FakeBackupFiles.Zip(node, path), "application/zip") : (FakeBackupFiles.Content(node, path), "application/octet-stream");
    }

    private async Task<(FakeBackupFiles.Node Root, string Path)> OpenBackupAsync(string storage, string? volume, string? filepath, CancellationToken ct)
    {
        EnsureAllowed($"/storage/{storage}", "Datastore.AllocateSpace");
        if (volume is null || BackupVolumeRegex().Match(volume) is not { Success: true } match || match.Groups["storage"].Value != storage)
            throw new FakePveException(400, "volume: invalid format");
        bool first;
        lock (_Lock)
        {
            if (_Storages.FirstOrDefault(s => s.Id == storage) is not { Type: "pbs" })
                throw new FakePveException(500, "file-restore is only supported with PBS storage");
            first = _OpenedBackups.Add(volume);
        }

        var vmId = int.Parse(match.Groups["id"].Value, CultureInfo.InvariantCulture);
        EnsureAllowed($"/vms/{vmId}", "VM.Backup");
        if (first && Options.FileRestoreBoot > TimeSpan.Zero)
            await Task.Delay(Options.FileRestoreBoot, ct);
        var path = filepath is null ? "/" : Encoding.UTF8.GetString(Convert.FromBase64String(filepath));
        return (BackupRoot(match.Groups["type"].Value == "ct", vmId), "/" + string.Join('/', path.Split('/', StringSplitOptions.RemoveEmptyEntries)));
    }

    private FakeBackupFiles.Node BackupRoot(bool container, int vmId)
    {
        lock (_Lock)
        {
            var guest = _Guests.FirstOrDefault(g => g.VmId == vmId);
            return FakeBackupFiles.Root(container, guest is not null && IsWindowsGuest(guest), guest?.Name ?? $"vm-{vmId}");
        }
    }

    /// <summary>Tests: OS type of a VM ("win11": Windows backup and files).</summary>
    internal void SetOsType(int vmId, string osType)
    {
        lock (_Lock)
            _Guests.First(g => g.VmId == vmId).Config["ostype"] = osType;
    }

    /// <summary>Tests: file written by the guest agent (null: never written).</summary>
    internal byte[]? AgentFile(int vmId, string file)
    {
        lock (_Lock)
            return _AgentFiles.GetValueOrDefault($"{vmId}|{file}");
    }

    /// <summary>Windows VM (ostype "win…"), or IIS front end of the showcase (dev-web-01: its note says so): Windows backup and files.</summary>
    private static bool IsWindowsGuest(FakeGuest g) =>
        (g.Config.GetValueOrDefault("ostype") ?? "").StartsWith('w') || (g.Config.GetValueOrDefault("description") ?? "").Contains("(IIS)", StringComparison.Ordinal);

    private static DateTimeOffset BackupTime(string volume) =>
        BackupVolumeRegex().Match(volume) is { Success: true } m && DateTimeOffset.TryParse(m.Groups["time"].Value, CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal, out var at)
            ? at
            : DateTimeOffset.UtcNow;

    /// <summary>POST …/agent/file-write: raw content (encode=1, Proxmox encodes it) or already in base64 (encode=0), 60 KiB at most.</summary>
    internal void AgentFileWrite(FakeGuest g, string? file, string? content, string? encode)
    {
        if (string.IsNullOrEmpty(file))
            throw new FakePveException(400, "file: property is missing and it is not optional");
        content ??= "";
        if (content.Length > AgentContentLimit)
            throw new FakePveException(400, $"content: value may only be {AgentContentLimit} characters long");
        EnsureAllowed($"/vms/{g.VmId}", "VM.GuestAgent.FileWrite");
        var bytes = encode is "0" or "false" ? Convert.FromBase64String(content) : Encoding.UTF8.GetBytes(content);
        lock (_Lock)
        {
            EnsureAgent(g);
            _AgentFiles[$"{g.VmId}|{file}"] = bytes;
        }
    }

    /// <summary>GET …/agent/file-read: { content, truncated }; absent file: agent error (500), like Proxmox.</summary>
    internal Dictionary<string, object?> AgentFileRead(FakeGuest g, string? file)
    {
        if (string.IsNullOrEmpty(file))
            throw new FakePveException(400, "file: property is missing and it is not optional");
        EnsureAllowed($"/vms/{g.VmId}", "VM.GuestAgent.FileRead");
        byte[]? bytes;
        lock (_Lock)
        {
            EnsureAgent(g);
            bytes = _AgentFiles.GetValueOrDefault($"{g.VmId}|{file}");
        }

        bytes ??= CurrentFile(g, file);
        if (bytes is null)
            throw new FakePveException(500, $"Agent error: Failed to open file '{file}': No such file or directory");
        // Proxmox returns the bytes read as is in a JSON string (one byte per character outside UTF-8).
        var text = BackupFileText(bytes);
        return new Dictionary<string, object?> { ["content"] = text };
    }

    private static string BackupFileText(byte[] bytes)
    {
        try
        {
            return new UTF8Encoding(false, true).GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            return Encoding.Latin1.GetString(bytes);
        }
    }

    /// <summary>File present in the VM: the one of its system partition ("C:\…" or "/…"), as in the backup.</summary>
    private static byte[]? CurrentFile(FakeGuest g, string file)
    {
        var windows = IsWindowsGuest(g);
        var inside = windows
            ? file.Length > 3 && char.IsAsciiLetter(file[0]) && file[1] == ':' && file[2] == '\\' ? file[3..].Split('\\', StringSplitOptions.RemoveEmptyEntries) : null
            : file.StartsWith('/') ? file.Split('/', StringSplitOptions.RemoveEmptyEntries) : null;
        if (inside is null)
            return null;
        var path = (g.Type == "lxc" ? "/root.pxar.didx/" : "/drive-scsi0.img.fidx/part/2/") + string.Join('/', inside);
        var root = FakeBackupFiles.Root(g.Type == "lxc", windows, g.Name);
        return FakeBackupFiles.Find(root, path) is { IsFolder: false } node ? FakeBackupFiles.Content(node, path) : null;
    }

    private static void EnsureAgent(FakeGuest g)
    {
        if (g.Status != "running")
            throw new FakePveException(500, $"VM {g.VmId} is not running");
        if (!AgentOn(g))
            throw new FakePveException(500, "QEMU guest agent is not running");
    }

    [GeneratedRegex(@"^(?<storage>[A-Za-z0-9][A-Za-z0-9._-]*):backup/(?<type>vm|ct)/(?<id>\d+)/(?<time>[0-9TZ:-]+)$")]
    private static partial Regex BackupVolumeRegex();
}
