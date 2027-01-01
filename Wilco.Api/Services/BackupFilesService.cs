using Wilco.Connecteur.Proxmox;
using Wilco.Connecteur.Zone;
using Wilco.Contrats;
using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Entities.Validation;
using Wilco.Api.Auth;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Services;

/// <summary>Download ready to be written into the response: name, type, known size, operation no., and the writing of the stream.</summary>
public sealed record BackupFileDownload(string FileName, string ContentType, long? Length, string? OperationNumber, Func<Stream, CancellationToken, Task> WriteAsync);

/// <summary>
///     Files of a PBS backup of a VM: browse (file-restore/list), search in a folder and its
///     subfolders, download (file-restore/download: file as is, folder or selection as a .zip, streamed, nothing kept), restore
///     a file into the VM through the guest agent (agent/file-write, 60 KB at most, under the arming veto, read back and compared).
/// </summary>
public interface IBackupFilesService
{
    Task<BackupFileListDto> ListAsync(string datacenterId, int vmId, string? volume, string? path, CancellationToken ct);

    Task<BackupFileSearchDto> SearchAsync(string datacenterId, int vmId, string? volume, string? path, string? query, CancellationToken ct);

    /// <summary>Token permissions missing to browse the PBS backups of the VM (null: nothing missing, or unreadable).</summary>
    Task<string?> TokenRefusalAsync(string datacenterId, int vmId, IReadOnlyList<string> storages, CancellationToken ct);

    Task<BackupFileDownload> DownloadAsync(string datacenterId, int vmId, string? volume, IReadOnlyList<string> paths, IReadOnlySet<string> folders, AppUser user,
        CancellationToken ct);

    /// <summary>VM and files that a passkey is about to sign for a download, checked as on download: a backup of this VM, clean paths, returned as sent to Proxmox (base64).</summary>
    Task<(GuestContext Guest, IReadOnlyList<string> Files)> ToSignAsync(string datacenterId, int vmId, BackupFilesPasskeyRequest request, CancellationToken ct);

    Task<BackupFileRestoreResult> RestoreAsync(string datacenterId, int vmId, BackupFileRestoreRequest request, AppUser user, CancellationToken ct);
}

internal sealed class BackupFilesService(IInventoryService inventory, IProxmoxClientFactory clients, IAuditService audit, ISettingsService settings,
    BackupListCache backupLists, ILogger<BackupFilesService> logger, IGuestOperationsService guests) : IBackupFilesService
{
    public async Task<BackupFileListDto> ListAsync(string datacenterId, int vmId, string? volume, string? path, CancellationToken ct)
    {
        var (context, storage, folder) = await ResolveAsync(datacenterId, vmId, volume, path, AuditActions.BackupFileDownload, ct);
        var reader = clients.CreateReader(context.Datacenter);
        return new BackupFileListDto { Path = folder, Entries = await ReadFolderAsync(reader, context, storage, volume!, folder, ct) };
    }

    public async Task<BackupFileSearchDto> SearchAsync(string datacenterId, int vmId, string? volume, string? path, string? query, CancellationToken ct)
    {
        if (query is { Length: > BackupFileLimits.MaxQueryLength })
            throw ApiException.Validation(string.Format(CultureInfo.CurrentCulture, Messages.BackupFiles_QueryTooLong, BackupFileLimits.MaxQueryLength));
        if (string.IsNullOrWhiteSpace(query))
            throw ApiException.Validation(Messages.Error_Validation_Data);
        var (context, storage, folder) = await ResolveAsync(datacenterId, vmId, volume, path, AuditActions.BackupFileDownload, ct);
        var reader = clients.CreateReader(context.Datacenter);
        var maxFolders = (int)settings.GetInteger(FichiersSauvegardeSettings.SearchFolders);
        var maxResults = (int)settings.GetInteger(FichiersSauvegardeSettings.SearchResults);

        // Opened folder then its subfolders, breadth first: nearby results first; an unreadable partition is skipped.
        var results = new List<BackupFileEntry>();
        var queue = new Queue<string>([folder]);
        var read = 0;
        var truncated = false;
        while (queue.Count > 0)
        {
            if (read >= maxFolders || results.Count >= maxResults)
            {
                truncated = true;
                break;
            }

            var current = queue.Dequeue();
            read++;
            IReadOnlyList<BackupFileEntry> entries;
            try
            {
                entries = await ReadFolderAsync(reader, context, storage, volume!, current, ct);
            }
            catch (ApiException ex) when (ex.Code == ApiErrorCodes.BackupFilesUnreadable)
            {
                continue;
            }

            foreach (var entry in entries)
            {
                if (BackupFileRules.Matches(entry.Name, query) && results.Count < maxResults)
                    results.Add(entry);
                if (entry.Kind is BackupFileKind.Disk or BackupFileKind.Partition or BackupFileKind.Directory)
                    queue.Enqueue(entry.Path);
            }
        }

        return new BackupFileSearchDto { Results = results, Truncated = truncated };
    }

    public async Task<string?> TokenRefusalAsync(string datacenterId, int vmId, IReadOnlyList<string> storages, CancellationToken ct)
    {
        var context = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        var reader = clients.CreateReader(context.Datacenter);
        List<RestoreRight> required = [new($"/vms/{vmId.ToString(CultureInfo.InvariantCulture)}", "VM.Backup")];
        required.AddRange(storages.Where(s => ProxmoxValidator.StorageId(s) is null).Distinct(StringComparer.Ordinal)
            .Select(s => new RestoreRight($"/storage/{s}", RestoreAccessRules.AllocateSpace)));
        try
        {
            var missing = await TokenPrivileges.MissingAsync(reader, required, ct);
            return missing.Count == 0 ? null
                : string.Format(CultureInfo.CurrentCulture, Messages.BackupFiles_Error_Token, context.Datacenter.Name, RestoreAccessRules.Describe(missing));
        }
        catch (ProxmoxApiException ex)
        {
            // Unreadable permissions: the dot stays; Proxmox will state its refusal on opening.
            logger.LogDebug(ex, "Droits du jeton de {Datacenter} illisibles", context.Datacenter.Name);
            return null;
        }
    }

    public async Task<BackupFileDownload> DownloadAsync(string datacenterId, int vmId, string? volume, IReadOnlyList<string> paths, IReadOnlySet<string> folders,
        AppUser user, CancellationToken ct)
    {
        var (context, storage, items) = await ResolveItemsAsync(datacenterId, vmId, volume, paths, ct);
        var selection = items.Select(p => new BackupFileEntry
        {
            Path = p, Name = BackupFileRules.Name(p), Kind = folders.Contains(p) ? BackupFileKind.Directory : BackupFileKind.File
        }).ToList();
        var parent = BackupFileRules.Parent(items[0]);
        var name = BackupFileRules.DownloadName(selection, parent);
        var reader = clients.CreateWriter(context.Datacenter, user);
        var timeout = OpenTimeout;
        var details = $"volume={volume}; {string.Join(", ", items)}";

        // One item: the Proxmox stream as is (opened before the audit: a refusal comes back as an error, audited as such).
        if (items.Count == 1)
        {
            ProxmoxDownload download;
            try
            {
                download = await OpenAsync(reader, context, storage, volume!, items[0], timeout, ct);
            }
            catch (ApiException ex)
            {
                await AuditAsync(user, AuditActions.BackupFileDownload, context, false, $"{details}; {ex.Message}", TimeSpan.Zero);
                throw;
            }

            var number = await AuditAsync(user, AuditActions.BackupFileDownload, context, true, details, TimeSpan.Zero);
            var type = selection[0].Kind == BackupFileKind.Directory ? "application/zip" : "application/octet-stream";
            return new BackupFileDownload(name, type, download.Length, number, async (target, token) =>
            {
                await using (download)
                    await download.Content.CopyToAsync(target, token);
            });
        }

        // Several items: a .zip written on the fly; a folder goes into it as a .zip (the Proxmox one), without keeping anything.
        // The first item is opened before the audit (a refusal comes back as an error, audited as such); a later failure, during writing, is audited as failed.
        ProxmoxDownload first;
        try
        {
            first = await OpenAsync(reader, context, storage, volume!, selection[0].Path, timeout, ct);
        }
        catch (ApiException ex)
        {
            await AuditAsync(user, AuditActions.BackupFileDownload, context, false, $"{details}; {ex.Message}", TimeSpan.Zero);
            throw;
        }

        var multi = await AuditAsync(user, AuditActions.BackupFileDownload, context, true, details, TimeSpan.Zero);
        return new BackupFileDownload(name, "application/zip", null, multi, async (target, token) =>
        {
            // The next items belong to the same operation.
            OperationScope.Current = multi;
            ProxmoxDownload? pending = first;
            var current = selection[0];
            try
            {
                await using var zip = await ZipArchive.CreateAsync(target, ZipArchiveMode.Create, true, Encoding.UTF8, token);
                foreach (var item in selection)
                {
                    current = item;
                    await using var download = pending ?? await OpenAsync(reader, context, storage, volume!, item.Path, timeout, token);
                    pending = null;
                    var entryName = BackupFileRules.SafeFileName(item.Name) + (item.Kind == BackupFileKind.Directory ? ".zip" : "");
                    var entry = zip.CreateEntry(entryName, CompressionLevel.Fastest);
                    await using var stream = await entry.OpenAsync(token);
                    await download.Content.CopyToAsync(stream, token);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                if (pending is not null)
                    await pending.DisposeAsync();
                await AuditAsync(user, AuditActions.BackupFileDownload, context, false, $"{details}; {current.Path}: {ex.Message}", TimeSpan.Zero);
                throw;
            }
        });
    }

    public async Task<BackupFileRestoreResult> RestoreAsync(string datacenterId, int vmId, BackupFileRestoreRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (BackupFileRules.TargetDirectoryError(request.TargetDirectory) is { } targetError)
            throw ApiException.Validation(targetError);
        var (context, storage, path) = await ResolveAsync(datacenterId, vmId, request.Volume, request.Path, AuditActions.BackupFileRestore, ct);
        if (context.Guest.Type == GuestType.Lxc)
            throw ApiException.InvalidState(Messages.BackupFiles_Refusal_Container);
        if (path == "/" || BackupFileRules.InFileSystem(path) is not { Count: > 0 })
            throw ApiException.Validation(Messages.BackupFiles_Error_NotAFile);
        var reader = clients.CreateWriter(context.Datacenter, user);
        var stopwatch = Stopwatch.StartNew();

        var target = BackupFileRules.TargetFile(request.TargetDirectory.Trim(), BackupFileRules.Name(path));
        var details = $"volume={request.Volume}; {path} → {target}";
        try
        {
            // The file read from the backup, 60 KB at most (beyond that, reading stops: the agent would not write it); a refused
            // download (encrypted archive, timeout) is audited like the other failures.
            byte[] bytes;
            await using (var download = await OpenAsync(reader, context, storage, request.Volume, path, OpenTimeout, ct))
                bytes = await ReadAtMostAsync(download.Content, BackupFileRules.AgentWriteLimit + 1, ct);
            // Too big for the agent: refused before any write, audited as a refusal.
            if (BackupFileRules.AgentPayload(bytes) is not { } payload)
            {
                throw ApiException.InvalidState(bytes.Length > BackupFileRules.AgentWriteLimit
                    ? Messages.BackupFiles_Refusal_TooBig
                    : Messages.BackupFiles_Refusal_Binary);
            }

            // File already in the VM? "Beside": the copy as .restauré; "Instead": the current one is first kept as .avant.
            var current = await ReadAgentFileAsync(user, context, target, ct);
            var written = current is null || request.Mode == BackupFileRestoreMode.Replace ? target : target + BackupFileRules.BesideSuffix;
            string? kept = null;
            var writer = clients.CreateWriter(context.Datacenter, user);
            if (current is not null && request.Mode == BackupFileRestoreMode.Replace)
            {
                // A file already kept is never overwritten: the copy takes the next number.
                for (var copy = 1; kept is null && copy <= BackupFileRules.MaxKeptCopies; copy++)
                    if (await ReadAgentFileAsync(user, context, BackupFileRules.KeptName(target, copy), ct) is null)
                        kept = BackupFileRules.KeptName(target, copy);
                if (kept is null)
                    throw ApiException.InvalidState(string.Format(CultureInfo.CurrentCulture, Messages.BackupFiles_Refusal_TooManyKept, BackupFileRules.BeforeSuffix));
                // In bytes (the Proxmox limit): accented text takes more bytes than characters.
                if (Encoding.UTF8.GetByteCount(current) > BackupFileRules.AgentWriteLimit)
                    throw ApiException.InvalidState(string.Format(CultureInfo.CurrentCulture, Messages.BackupFiles_Refusal_ReplaceTooBig, BackupFileRules.BeforeSuffix));
                ct.ThrowIfCancellationRequested();
                await WriteAgentFileAsync(user, context, kept, current, true, CancellationToken.None);
            }

            // From the first write on, to the end even if the caller leaves: a file written in the VM is always read back and audited.
            await WriteAgentFileAsync(user, context, written, payload.Content, payload.Encode, CancellationToken.None);
            var verified = BackupFileRules.SameContent(bytes, await ReadAgentFileAsync(user, context, written, CancellationToken.None));
            var number = await AuditAsync(user, AuditActions.BackupFileRestore, context, true,
                $"{details}; écrit : {written}{(kept is null ? "" : $"; gardé : {kept}")}; relu : {(verified ? "identique" : "différent")}", stopwatch.Elapsed);
            if (!verified)
                logger.LogWarning("Fichier {Path} relu différent dans {Vm}", written, context.DisplayName);
            return new BackupFileRestoreResult { WrittenPath = written, KeptPath = kept, Size = bytes.Length, Verified = verified, OperationNumber = number };
        }
        catch (ApiException ex)
        {
            await AuditAsync(user, AuditActions.BackupFileRestore, context, false, $"{details}; {ex.Message}", stopwatch.Elapsed);
            throw;
        }
    }

    private TimeSpan OpenTimeout => TimeSpan.FromSeconds(Math.Max(10, settings.GetInteger(FichiersSauvegardeSettings.OpenSeconds)));

    public async Task<(GuestContext Guest, IReadOnlyList<string> Files)> ToSignAsync(string datacenterId, int vmId, BackupFilesPasskeyRequest request,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var (context, _, items) = await ResolveItemsAsync(datacenterId, vmId, request.Volume, request.Paths, ct);
        return (context, [.. items.Select(BackupFileRules.Encode)]);
    }

    private async Task<(GuestContext Context, string Storage, List<string> Items)> ResolveItemsAsync(string datacenterId, int vmId, string? volume,
        IReadOnlyList<string> paths, CancellationToken ct)
    {
        if (paths.Count == 0)
            throw ApiException.Validation(Messages.BackupFiles_Error_Path);
        var (context, storage, _) = await ResolveAsync(datacenterId, vmId, volume, "/", AuditActions.BackupFileDownload, ct);
        return (context, storage, paths.Select(p => BackupFileRules.Normalize(p) is { } n && n != "/" ? n : throw ApiException.Validation(Messages.BackupFiles_Error_Path))
            .Distinct(StringComparer.Ordinal).ToList());
    }

    /// <summary>Resolved VM (current node), backup of this VM (refused otherwise: permissions go VM by VM), clean path.</summary>
    private async Task<(GuestContext Context, string Storage, string Path)> ResolveAsync(string datacenterId, int vmId, string? volume, string? path,
        string action, CancellationToken ct)
    {
        var context = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        if (BackupFileRules.ParseVolume(volume) is not { } parsed)
            throw ApiException.Validation(Messages.BackupFiles_Error_NotBrowsable);
        if (parsed.VmId != vmId || parsed.Container != (context.Guest.Type == GuestType.Lxc))
            throw ApiException.NotFound(string.Format(CultureInfo.CurrentCulture, Messages.Error_Restore_BackupNotFound, volume, context.Guest.Name));
        // Backup of an earlier VM with the same no.: hidden from the limited person, 404 recorded.
        await guests.EnsureBackupShownAsync(datacenterId, vmId, volume, ct);
        // Storage shared with another datacenter: the number alone does not prove that the backup is that of this VM.
        await guests.EnsureBackupOwnedAsync(datacenterId, vmId, parsed.Storage, volume!, action, ct);
        var normalized = BackupFileRules.Normalize(string.IsNullOrEmpty(path) ? "/" : path) ?? throw ApiException.Validation(Messages.BackupFiles_Error_Path);
        return (context, parsed.Storage, normalized);
    }

    /// <summary>Entries of a folder, kept server side: one more click on the same folder does not open another PBS session.</summary>
    private Task<IReadOnlyList<BackupFileEntry>> ReadFolderAsync(ProxmoxClient reader, GuestContext context, string storage, string volume, string folder,
        CancellationToken ct) =>
        backupLists.FolderAsync(context.Datacenter.Id, context.Guest.Node, storage, volume, folder,
            token => ReadFolderUncachedAsync(reader, context, storage, volume, folder, token), ct);

    private async Task<IReadOnlyList<BackupFileEntry>> ReadFolderUncachedAsync(ProxmoxClient reader, GuestContext context, string storage, string volume,
        string folder, CancellationToken ct)
    {
        var query = new Dictionary<string, string?> { ["volume"] = volume, ["filepath"] = BackupFileRules.Encode(folder) };
        JsonElement data;
        try
        {
            data = await reader.GetAsync<JsonElement>(FileRestore(context, storage, "list"), query, OpenTimeout, ct);
        }
        catch (ProxmoxApiException ex) when (BackupFileRules.IsUnmountable(ex.Message) || BackupFileRules.IsUnmountable(ex.TechnicalDetails))
        {
            throw new ApiException(ApiErrorCodes.BackupFilesUnreadable, Messages.BackupFiles_Error_Encrypted, StatusCodes.Status409Conflict, ex.Message);
        }

        if (data.ValueKind != JsonValueKind.Array)
            return [];
        var entries = new List<BackupFileEntry>();
        foreach (var item in data.EnumerateArray())
        {
            var name = JsonRead.Str(item, "text");
            var entryPath = BackupFileRules.Normalize(BackupFileRules.Decode(JsonRead.Str(item, "filepath")) ?? (name is null ? null : BackupFileRules.Join(folder, name)));
            if (entryPath is null || entryPath == "/" || BackupFileRules.IsInternal(entryPath))
                continue;
            var kind = BackupFileRules.Kind(JsonRead.Str(item, "type"), entryPath);
            entries.Add(new BackupFileEntry
            {
                Path = entryPath,
                Name = BackupFileRules.Name(entryPath),
                Kind = kind,
                Size = kind == BackupFileKind.Directory ? null : Number(item, "size"),
                Modified = Number(item, "mtime") is { } mtime and > 0 ? DateTimeOffset.FromUnixTimeSeconds(mtime) : null
            });
        }

        return entries;
    }

    private static async Task<ProxmoxDownload> OpenAsync(ProxmoxClient reader, GuestContext context, string storage, string volume, string path, TimeSpan timeout,
        CancellationToken ct)
    {
        var query = new Dictionary<string, string?> { ["volume"] = volume, ["filepath"] = BackupFileRules.Encode(path), ["tar"] = "0" };
        try
        {
            return await reader.DownloadAsync(FileRestore(context, storage, "download"), query, timeout, ct);
        }
        catch (ProxmoxApiException ex) when (BackupFileRules.IsUnmountable(ex.Message) || BackupFileRules.IsUnmountable(ex.TechnicalDetails))
        {
            throw new ApiException(ApiErrorCodes.BackupFilesUnreadable, Messages.BackupFiles_Error_Encrypted, StatusCodes.Status409Conflict, ex.Message);
        }
    }

    private static string FileRestore(GuestContext context, string storage, string action) =>
        $"nodes/{context.Guest.Node}/storage/{Uri.EscapeDataString(storage)}/file-restore/{action}";

    /// <summary>
    ///     File of the VM read by the guest agent: action of the connector catalog, under arming (no. 13, never a free read); null
    ///     if it does not exist (any other error propagates: agent stopped, permissions).
    /// </summary>
    private async Task<string?> ReadAgentFileAsync(AppUser user, GuestContext context, string file, CancellationToken ct)
    {
        try
        {
            var data = await clients.GesteVmAsync(context.Datacenter, user,
                new Geste(GestesVm.LireFichier, CatalogueVm.LireFichier(context.Guest.Node, context.Guest.VmId, file)), ct);
            return data is { } lu ? JsonRead.Str(lu, "content") ?? "" : "";
        }
        catch (ProxmoxApiException ex) when (BackupFileRules.IsMissingFile(ex.Message) || BackupFileRules.IsMissingFile(ex.TechnicalDetails))
        {
            return null;
        }
    }

    /// <summary>
    ///     Write through the guest agent: action of the connector catalog (never a generic write), judged by its arming
    ///     veto.
    /// </summary>
    private Task WriteAgentFileAsync(AppUser user, GuestContext context, string file, string content, bool encode, CancellationToken ct) =>
        clients.GesteVmAsync(context.Datacenter, user,
            new Geste(GestesVm.EcrireFichier, CatalogueVm.EcrireFichier(context.Guest.Node, context.Guest.VmId, file, content, encode)), ct);

    private static async Task<byte[]> ReadAtMostAsync(Stream stream, int max, CancellationToken ct)
    {
        var buffer = new byte[max];
        var total = 0;
        int read;
        while (total < max && (read = await stream.ReadAsync(buffer.AsMemory(total, max - total), ct)) > 0)
            total += read;
        return buffer[..total];
    }

    private async Task<string?> AuditAsync(AppUser user, string action, GuestContext context, bool success, string details, TimeSpan duration)
    {
        var number = await audit.LogAsync(user, action, AuditEntityTypes.FromGuest(context.Guest.Type), context.Guest.VmId.ToString(CultureInfo.InvariantCulture),
            new AuditContext { EntityName = context.Guest.Name, Datacenter = context.Datacenter, Success = success, Details = details, Duration = duration });
        return string.IsNullOrEmpty(number) ? null : number;
    }

    private static long? Number(JsonElement item, string name) =>
        item.ValueKind == JsonValueKind.Object && item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var n)
            ? n
            : null;
}
