using System.Collections.Concurrent;
using System.Diagnostics;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Entities.Validation;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>ISO images of a datacenter: list, upload from the workstation, download by Proxmox, deletion; those a node sees.</summary>
public interface IIsoService
{
    /// <summary>Upload storage (setting, otherwise the one holding the most) and all ISOs of the storages that accept them.</summary>
    /// <remarks>
    ///     <paramref name="kept" /> (page readings): storage content reused if younger than the setting
    ///     <see cref="IsoSettings.ContentCacheSeconds" />; an action on the ISOs forgets it. False (default): re-read, for any action that depends on it.
    /// </remarks>
    Task<IsoLibraryDto> GetLibraryAsync(string datacenterId, CancellationToken ct, bool kept = false);

    /// <summary>
    ///     ISOs of all storages, content kept like the page (<see cref="IsoSettings.ContentCacheSeconds" />), without the VM drives or
    ///     the rights: the objects of the groups (rights) re-read the configuration of each VM (~50 Proxmox calls per opening).
    /// </summary>
    Task<IReadOnlyList<IsoFileDto>> GetFilesAsync(string datacenterId, CancellationToken ct);

    /// <summary>ISOs seen from a node (CD drive of a VM).</summary>
    Task<IReadOnlyList<IsoFileDto>> ForNodeAsync(DatacenterRecord datacenter, string node, CancellationToken ct);

    /// <summary>
    ///     Checks on an upload before sending the file (name, size, space, token right): otherwise Proxmox refuses before reading its
    ///     content and cuts the connection, and the browser would only see a disconnection.
    /// </summary>
    /// <returns>The targeted storage.</returns>
    Task<string> CheckUploadAsync(string datacenterId, string fileName, string? node, long length, CancellationToken ct);

    /// <summary>Sends an ISO from the workstation to the upload storage (streamed, without a copy on the API), audited, task followed.</summary>
    Task<OperationResult> UploadAsync(string datacenterId, string fileName, string? node, Stream content, long length, AppUser user, CancellationToken ct);

    /// <summary>Has Proxmox download an ISO (download-url) to the upload storage, audited, task followed.</summary>
    Task<OperationResult> DownloadAsync(string datacenterId, IsoDownloadRequest request, AppUser user, CancellationToken ct);

    /// <summary>Deletes an ISO (seen from <paramref name="node" /> for a local storage), audited.</summary>
    Task<OperationResult> DeleteAsync(string datacenterId, string volId, string? node, AppUser user, CancellationToken ct);

    /// <summary>
    ///     Renames an ISO with "iso-rename" of the node script, on each node holding a copy (only one for a shared
    ///     storage), refused if in a drive; partial failure: one line per copy. Failure of all copies: error.
    /// </summary>
    Task<IsoRenameResultDto> RenameAsync(string datacenterId, IsoRenameRequest request, AppUser user, CancellationToken ct);

    /// <summary>Refused (409) while a VM of another datacenter that sees this storage has the ISO in its drive, or may.</summary>
    Task EnsureUnusedElsewhereAsync(DatacenterRecord datacenter, IsoFileDto file, CancellationToken ct);

    /// <summary>
    ///     "Move to": the original of a copied and verified ISO removed through the API (veto, "ISO deleted" audit naming the
    ///     target); the original address follows the file when no copy keeps the old volume any more.
    /// </summary>
    Task RemoveMovedAsync(DatacenterRecord datacenter, IsoFileDto source, string targetVolId, bool lastCopy, AppUser user, CancellationToken ct);

    /// <summary>"Copy to": the original address also kept for the copy (the original keeps it).</summary>
    Task CopySourceAsync(string datacenterId, string sourceVolId, string targetVolId, CancellationToken ct);

    /// <summary>
    ///     "Move to" of an ISO only on another node: Proxmox downloads it again on the target from its original address (checksum
    ///     verified if kept), audited under <paramref name="action" />, awaited until the end of its task; the task state.
    /// </summary>
    Task<TaskState> RefetchAsync(DatacenterRecord datacenter, IsoFileDto source, string targetStorage, string node, string action, AppUser user, CancellationToken ct);
}

/// <summary>"iso-rename" of the node script: test seam on top of <see cref="NodeSshService" /> (arming veto, "ISO renamed" audit).</summary>
internal interface IIsoRenameShell
{
    Task<NodeSshRun> RunAsync(DatacenterRecord datacenter, string node, string argument, string auditDetails, AppUser user, CancellationToken ct);
}

internal sealed class IsoRenameShell(NodeSshService ssh) : IIsoRenameShell
{
    public Task<NodeSshRun> RunAsync(DatacenterRecord datacenter, string node, string argument, string auditDetails, AppUser user, CancellationToken ct) =>
        ssh.RunAsync(datacenter, node, NodeSshCommand.IsoRename, user, static _ => Task.CompletedTask, ct, argument, auditDetails: auditDetails, auditAction: AuditActions.IsoRename);
}

/// <summary>
///     Content read from the storages, per datacenter and set of storages, with its time. Each action (<see cref="Forget" />) changes the
///     generation of the
///     datacenter: a reading started before it does not store its result, which would show the state from before the action.
/// </summary>
internal sealed class IsoContentCache
{
    private readonly Lock _Gate = new();
    private readonly Dictionary<string, (DateTimeOffset ReadAt, IReadOnlyList<IsoFileDto> Files)> _Entries = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _Generations = new(StringComparer.Ordinal);

    /// <summary>Datacenter generation, to be noted before reading.</summary>
    public long Generation(string datacenterId)
    {
        lock (_Gate)
            return _Generations.GetValueOrDefault(datacenterId);
    }

    /// <summary>Content reused if younger than <paramref name="keep" />.</summary>
    public bool TryGet(string key, DateTimeOffset now, TimeSpan keep, out IReadOnlyList<IsoFileDto> files)
    {
        lock (_Gate)
        {
            if (_Entries.TryGetValue(key, out var hit) && now - hit.ReadAt < keep)
            {
                files = hit.Files;
                return true;
            }
        }

        files = [];
        return false;
    }

    /// <summary>Keeps the reading, unless an action took place since <paramref name="generation" />.</summary>
    public void Store(string datacenterId, string key, long generation, DateTimeOffset now, IReadOnlyList<IsoFileDto> files)
    {
        lock (_Gate)
        {
            if (_Generations.GetValueOrDefault(datacenterId) == generation)
                _Entries[key] = (now, files);
        }
    }

    /// <summary>An action on the datacenter: its kept content forgotten, readings in progress will not store it.</summary>
    public void Forget(string datacenterId)
    {
        lock (_Gate)
        {
            _Generations[datacenterId] = _Generations.GetValueOrDefault(datacenterId) + 1;
            foreach (var key in _Entries.Keys.Where(k => k.StartsWith(datacenterId + "|", StringComparison.Ordinal)).ToList())
                _Entries.Remove(key);
        }
    }
}

internal sealed class IsoService(
    IInventoryService inventory,
    IProxmoxClientFactory clients,
    ITaskTracker tracker,
    IAuditService audit,
    ISettingsService settings,
    IDbContextFactory<WilcoDbContext> contexts,
    IIsoRenameShell renamer,
    IPbsWriterService writers,
    IDatacenterRepository datacenters,
    TimeProvider time,
    ILogger<IsoService> logger) : IIsoService
{
    private readonly IsoContentCache _Contents = new();

    /// <summary>Names being sent ("datacenter|storage|node|name"), until the end of their Proxmox task: the storage does not list them yet.</summary>
    private readonly ConcurrentDictionary<string, byte> _Sending = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    ///     One sending at a time under a name: a second one would overwrite the first (409). The name is given back at the end of the Proxmox task, at
    ///     once if nothing started.
    /// </summary>
    private async Task<OperationResult> SendAsync(DatacenterRecord datacenter, IsoLibraryDto library, string target, string fileName, Func<Task<OperationResult>> send)
    {
        var key = $"{datacenter.Id}|{library.Storage}|{(library.Shared ? "" : target)}|{fileName}";
        if (!_Sending.TryAdd(key, 0))
            throw ApiException.Conflict(F(Messages.Iso_BeingSent, fileName, library.Storage));
        string? upid = null;
        try
        {
            var result = await send();
            upid = result.Upid;
            return result;
        }
        finally
        {
            if (upid is null)
                _Sending.TryRemove(key, out _);
            else
                _ = GiveBackAsync(key, upid);
        }
    }

    private async Task GiveBackAsync(string key, string upid)
    {
        try
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(Math.Max(1, settings.GetInteger(IsoSettings.UploadMinutes))));
            await tracker.WaitAsync(upid, limit.Token);
        }
        catch (Exception ex) when (ex is ApiException or OperationCanceledException)
        {
            logger.LogInformation("Fin de l'envoi d'ISO {Upid} non suivie : {Message}", upid, ex.Message);
        }
        finally
        {
            _Sending.TryRemove(key, out _);
        }
    }

    public async Task<IsoLibraryDto> GetLibraryAsync(string datacenterId, CancellationToken ct, bool kept = false)
    {
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        return await LibraryAsync(datacenter, ct, kept: kept);
    }

    public async Task<IReadOnlyList<IsoFileDto>> GetFilesAsync(string datacenterId, CancellationToken ct)
    {
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        return await ContentsAsync(datacenter, await IsoStoragesAsync(datacenter, ct), true, ct);
    }

    /// <summary>Content reused if younger than the setting (page readings only), otherwise re-read and kept.</summary>
    private async Task<IReadOnlyList<IsoFileDto>> ContentsAsync(DatacenterRecord datacenter, IReadOnlyList<StorageSummary> storages, bool kept, CancellationToken ct)
    {
        var keep = TimeSpan.FromSeconds(Math.Clamp(settings.GetInteger(IsoSettings.ContentCacheSeconds), 0, 600));
        var key = $"{datacenter.Id}|{string.Join(',', storages.Select(s => $"{s.Storage}@{s.Node}"))}";
        var now = time.GetUtcNow();
        if (kept && keep > TimeSpan.Zero && _Contents.TryGet(key, now, keep, out var hit))
            return hit;
        var generation = _Contents.Generation(datacenter.Id);
        var files = await ReadAsync(datacenter, storages, ct);
        if (keep > TimeSpan.Zero)
            _Contents.Store(datacenter.Id, key, generation, now, files);
        return files;
    }

    /// <summary>An action on the datacenter's ISOs (upload, download, deletion, renaming, copy, move): its kept content forgotten.</summary>
    private void ForgetContents(string datacenterId) => _Contents.Forget(datacenterId);

    public async Task<IReadOnlyList<IsoFileDto>> ForNodeAsync(DatacenterRecord datacenter, string node, CancellationToken ct) =>
        // Without the answer ISOs of the Windows installations (administrator password): only their own job mounts them.
        [.. (await ReadAsync(datacenter, [.. (await IsoStoragesAsync(datacenter, ct)).Where(s => s.Node == node)], ct)).Where(f => !ReadyTemplateRules.IsAnswerIso(f.VolId))];

    public async Task<string> CheckUploadAsync(string datacenterId, string fileName, string? node, long length, CancellationToken ct) =>
        (await PrepareUploadAsync(datacenterId, fileName, node, length, ct)).Library.Storage!;

    public async Task<OperationResult> UploadAsync(string datacenterId, string fileName, string? node, Stream content, long length, AppUser user,
        CancellationToken ct)
    {
        var (datacenter, library, target) = await PrepareUploadAsync(datacenterId, fileName, node, length, ct);
        var timeout = TimeSpan.FromMinutes(settings.GetInteger(IsoSettings.UploadMinutes));
        var uploaded = await SendAsync(datacenter, library, target, fileName, () => WriteAsync(datacenter, user, AuditActions.IsoUpload, fileName,
            $"{fileName} ({DisplayFormat.Bytes(length)}) → {library.Storage}{(library.Shared ? "" : $" ({target})")}",
            F(Messages.Task_IsoUpload, fileName, library.Storage),
            writer => writer.UploadAsync($"nodes/{target}/storage/{Uri.EscapeDataString(library.Storage!)}/upload", [new("content", "iso")], "filename",
                fileName, content, length, timeout, ct)));
        await ForgetSourceAsync(datacenter.Id, IsoRules.VolId(library.Storage!, fileName), ct);
        return uploaded;
    }

    public async Task<OperationResult> DownloadAsync(string datacenterId, IsoDownloadRequest request, AppUser user, CancellationToken ct)
    {
        if ((ProxmoxValidator.IsoUrl(request.Url) ?? ProxmoxValidator.IsoFileName(request.FileName) ?? ProxmoxValidator.IsoChecksum(request.Checksum)) is { } error)
            throw ApiException.Validation(error);
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var library = await LibraryAsync(datacenter, ct, usage: false);
        var target = Target(library, request.Node, request.FileName);
        await EnsureTemplateRightAsync(datacenter, library.Storage!, ct);
        var result = await SendAsync(datacenter, library, target, request.FileName, () => WriteAsync(datacenter, user, AuditActions.IsoUpload, request.FileName,
            $"{IsoRules.ForAudit(request.Url)} → {library.Storage}{(library.Shared ? "" : $" ({target})")}",
            F(Messages.Task_IsoDownload, request.FileName, library.Storage),
            writer => writer.PostAsync($"nodes/{target}/storage/{Uri.EscapeDataString(library.Storage!)}/download-url", DownloadFields(request), ct)));
        await KeepSourceAsync(datacenter.Id, IsoRules.VolId(library.Storage!, request.FileName), request, ct);
        return result;
    }

    /// <summary>
    ///     Database of original addresses unreadable (PostgreSQL silent: <see cref="System.Data.Common.DbException" />, context unavailable, write
    ///     refused):
    ///     the address is then not kept, but the download already started does not fail.
    /// </summary>
    public static bool IsSourceStoreFailure(Exception ex) => ex is DbUpdateException or InvalidOperationException or System.Data.Common.DbException;

    /// <summary>Keeps the original address of the started download; unreadable database: the download remains started, without a kept address.</summary>
    private async Task KeepSourceAsync(string datacenterId, string volId, IsoDownloadRequest request, CancellationToken ct)
    {
        var checksum = string.IsNullOrWhiteSpace(request.Checksum) ? null : request.Checksum.Trim().ToLowerInvariant();
        // Address with credentials: never kept (nor re-read by those who read the library); neither is the old address of the same volume.
        if (IsoRules.KeepableUrl(request.Url) is not { } url)
        {
            await ForgetSourceAsync(datacenterId, volId, ct);
            return;
        }

        try
        {
            await using var db = await contexts.CreateDbContextAsync(ct);
            var row = await db.IsoSources.FindAsync([datacenterId, volId], ct);
            if (row is null)
                db.IsoSources.Add(row = new IsoSourceRow { DatacenterId = datacenterId, VolId = volId });
            (row.Url, row.Checksum, row.DownloadedAt) = (url, checksum, time.GetUtcNow());
            await db.SaveChangesAsync(ct);
        }
        catch (Exception ex) when (IsSourceStoreFailure(ex))
        {
            logger.LogWarning(ex, "Adresse d'origine de l'ISO {VolId} non gardée", volId);
        }
    }

    /// <summary>Forgets the original address of a volume (ISO deleted or replaced by an upload): a file from elsewhere does not keep the address of
    /// the old one.</summary>
    private async Task ForgetSourceAsync(string datacenterId, string volId, CancellationToken ct)
    {
        try
        {
            await using var db = await contexts.CreateDbContextAsync(ct);
            await db.IsoSources.Where(r => r.DatacenterId == datacenterId && r.VolId == volId).ExecuteDeleteAsync(ct);
        }
        catch (Exception ex) when (IsSourceStoreFailure(ex))
        {
            logger.LogWarning(ex, "Adresse d'origine de l'ISO {VolId} non oubliée", volId);
        }
    }

    /// <summary>Original addresses of the ISOs downloaded by URL on this datacenter; unreadable database: none.</summary>
    private async Task<IReadOnlyDictionary<string, (string Url, string? Checksum)>> SourcesAsync(string datacenterId, CancellationToken ct)
    {
        try
        {
            await using var db = await contexts.CreateDbContextAsync(ct);
            var rows = await db.IsoSources.AsNoTracking().Where(r => r.DatacenterId == datacenterId).ToListAsync(ct);
            return rows.ToDictionary(r => r.VolId, r => (r.Url, r.Checksum), StringComparer.Ordinal);
        }
        catch (Exception ex) when (IsSourceStoreFailure(ex))
        {
            logger.LogWarning(ex, "Adresses d'origine des ISO du datacenter {Datacenter} illisibles", datacenterId);
            return new Dictionary<string, (string, string?)>(StringComparer.Ordinal);
        }
    }

    /// <summary>Fields of download-url; with a checksum, Proxmox verifies the file (checksum + checksum-algorithm) and refuses it if it differs.</summary>
    private static List<KeyValuePair<string, string?>> DownloadFields(IsoDownloadRequest request)
    {
        var fields = new List<KeyValuePair<string, string?>> { new("content", "iso"), new("filename", request.FileName), new("url", request.Url.Trim()) };
        if (!string.IsNullOrWhiteSpace(request.Checksum))
        {
            fields.Add(new("checksum", request.Checksum.Trim().ToLowerInvariant()));
            fields.Add(new("checksum-algorithm", "sha256"));
        }

        return fields;
    }

    public async Task<OperationResult> DeleteAsync(string datacenterId, string volId, string? node, AppUser user, CancellationToken ct)
    {
        if (ProxmoxValidator.IsoVolume(volId) is { } error)
            throw ApiException.Validation(error);
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var unread = new List<(string Node, string Name)>();
        var library = await LibraryAsync(datacenter, ct, unread: unread);
        // Local storage with several copies: the node is said, never guessed.
        if (string.IsNullOrEmpty(node) && library.Files.Where(f => f.VolId == volId && !f.Shared).Select(f => f.Node).Distinct(StringComparer.Ordinal).Count() > 1)
            throw ApiException.Validation(F(Messages.Iso_NodeRequired, volId[..volId.IndexOf(':', StringComparison.Ordinal)]));
        var file = library.Files.FirstOrDefault(f => f.VolId == volId && (f.Shared || string.IsNullOrEmpty(node) || f.Node == node))
                   ?? throw ApiException.NotFound(F(Messages.Iso_NotFound, volId));
        // An ISO in a VM drive: deleting it would prevent the VM from booting; eject it first.
        if (file.UsedBy.Count > 0)
        {
            throw ApiException.InvalidState(F(Messages.Iso_InUse, file.Name,
                ObjectList.Block(file.UsedBy.Select(v => v.Name))));
        }

        EnsureUsageRead(file, unread);
        await EnsureUnusedElsewhereAsync(datacenter, file, ct);
        // Without Datastore.Allocate on the storage, Proxmox refuses: say so beforehand.
        if (library.DeletableStorages is { } deletable && !deletable.Contains(file.Storage, StringComparer.Ordinal))
            throw ApiException.InvalidState(F(Messages.Iso_MissingDeleteRight, datacenter.Name, $"/storage/{file.Storage}"));

        var deleted = await WriteAsync(datacenter, user, AuditActions.IsoDelete, file.Name, file.Shared ? file.VolId : $"{file.VolId} ({file.Node})",
            F(Messages.Task_IsoDelete, file.Name),
            writer => writer.DeleteAsync($"nodes/{file.Node}/storage/{Uri.EscapeDataString(file.Storage)}/content/{Uri.EscapeDataString(file.VolId)}", ct: ct));
        // Local storage: other nodes may keep a copy of the same volume; the original address stays for them ("download again").
        if (IsoRules.IsLastCopy(library.Files, file.VolId))
            await ForgetSourceAsync(datacenter.Id, file.VolId, ct);
        return deleted;
    }

    public async Task<IsoRenameResultDto> RenameAsync(string datacenterId, IsoRenameRequest request, AppUser user, CancellationToken ct)
    {
        if ((ProxmoxValidator.IsoVolume(request.VolId) ?? ProxmoxValidator.IsoFileName(request.NewName)) is { } error)
            throw ApiException.Validation(error);
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        // Only the ISO's storage is re-read (its copies, the VM drives of the nodes that see it), not the library.
        var unread = new List<(string Node, string Name)>();
        var files = await StorageFilesAsync(datacenter, request.VolId[..request.VolId.IndexOf(':', StringComparison.Ordinal)], unread, ct);
        var all = files.Where(f => f.VolId == request.VolId).ToList();
        var copies = all.Where(f => f.Shared || string.IsNullOrEmpty(request.Node) || f.Node == request.Node).Take(all.Any(f => f.Shared) ? 1 : int.MaxValue).ToList();
        if (copies.Count == 0)
            throw ApiException.NotFound(F(Messages.Iso_NotFound, request.VolId));
        var file = copies[0];
        if (string.Equals(file.Name, request.NewName, StringComparison.Ordinal))
            throw ApiException.Validation(Messages.Iso_RenameSame);
        // In a VM drive (on any copy): renaming it would break its drive, like deleting it.
        if (all.SelectMany(f => f.UsedBy).DistinctBy(v => v.VmId).ToList() is { Count: > 0 } used)
            throw ApiException.InvalidState(F(Messages.Iso_RenameInUse, file.Name, ObjectList.Block(used.Select(v => v.Name))));
        foreach (var copy in copies)
            EnsureUsageRead(copy, unread);
        await EnsureUnusedElsewhereAsync(datacenter, file, ct);
        // Name taken: said before sending anything (on each targeted node for a local storage).
        if (files.Any(f => f.Storage == file.Storage && f.Name.Equals(request.NewName, StringComparison.OrdinalIgnoreCase) && (f.Shared || copies.Any(c => c.Node == f.Node))))
            throw ApiException.Conflict(F(Messages.Iso_AlreadyExists, request.NewName, file.Storage));
        var argument = IsoRules.RenameArgument(file.Storage, file.Name, request.NewName) ?? throw ApiException.Validation(Messages.Validation_IsoFileName);

        var results = new List<IsoRenameNodeDto>();
        foreach (var copy in copies.OrderBy(c => c.Node, StringComparer.Ordinal))
        {
            var run = await renamer.RunAsync(datacenter, copy.Node, argument, $"{file.Name} → {request.NewName} ({file.Storage})", user, ct);
            ForgetContents(datacenter.Id);
            var reason = run.Success ? null : (run.Stderr.Length > 0 ? run.Stderr : run.Error) ?? Messages.Iso_RenameNoNode;
            results.Add(new IsoRenameNodeDto(copy.Node, run.Success, reason));
        }

        if (results.All(r => !r.Renamed))
            throw ApiException.InvalidState(F(Messages.Iso_RenameFailed, results[0].Node, results[0].Error));
        // No copy left under the old name: the original address follows the file.
        if (all.Count == copies.Count && results.All(r => r.Renamed))
            await MoveSourceAsync(datacenter.Id, file.VolId, IsoRules.VolId(file.Storage, request.NewName), ct);
        return new IsoRenameResultDto { VolId = file.VolId, NewName = request.NewName, Nodes = results };
    }

    public async Task RemoveMovedAsync(DatacenterRecord datacenter, IsoFileDto source, string targetVolId, bool lastCopy, AppUser user, CancellationToken ct)
    {
        var unread = new List<(string Node, string Name)>();
        await UsageAsync(datacenter, ct, unread: unread);
        EnsureUsageRead(source, unread);
        await EnsureUnusedElsewhereAsync(datacenter, source, ct);
        await WriteAsync(datacenter, user, AuditActions.IsoDelete, source.Name, $"{(source.Shared ? source.VolId : $"{source.VolId} ({source.Node})")} → {targetVolId}",
            F(Messages.Task_IsoDelete, source.Name),
            writer => writer.DeleteAsync($"nodes/{source.Node}/storage/{Uri.EscapeDataString(source.Storage)}/content/{Uri.EscapeDataString(source.VolId)}", ct: ct));
        await MoveSourceAsync(datacenter.Id, source.VolId, targetVolId, ct, keepOld: !lastCopy);
    }

    public Task CopySourceAsync(string datacenterId, string sourceVolId, string targetVolId, CancellationToken ct)
    {
        ForgetContents(datacenterId);
        return MoveSourceAsync(datacenterId, sourceVolId, targetVolId, ct, keepOld: true);
    }

    public async Task<TaskState> RefetchAsync(DatacenterRecord datacenter, IsoFileDto source, string targetStorage, string node, string action, AppUser user,
        CancellationToken ct)
    {
        if (source.SourceUrl is not { } url)
            throw ApiException.InvalidState(F(Messages.Iso_Move_NoSource, source.Name));
        await EnsureTemplateRightAsync(datacenter, targetStorage, ct);
        var request = new IsoDownloadRequest { Url = url, FileName = source.Name, Node = node, Checksum = source.SourceChecksum };
        var started = await WriteAsync(datacenter, user, action, source.Name, $"{IsoRules.ForAudit(url)} → {IsoRules.VolId(targetStorage, source.Name)} ({node})",
            F(Messages.Task_IsoDownload, source.Name, targetStorage),
            writer => writer.PostAsync($"nodes/{node}/storage/{Uri.EscapeDataString(targetStorage)}/download-url", DownloadFields(request), ct));
        return started.Upid is { } upid ? (await tracker.WaitAsync(upid, ct)).State : TaskState.Error;
    }

    private async Task MoveSourceAsync(string datacenterId, string oldVolId, string newVolId, CancellationToken ct, bool keepOld = false)
    {
        try
        {
            await using var db = await contexts.CreateDbContextAsync(ct);
            if (await db.IsoSources.FindAsync([datacenterId, oldVolId], ct) is not { } row)
                return;
            if (await db.IsoSources.FindAsync([datacenterId, newVolId], ct) is { } stale)
                db.IsoSources.Remove(stale);
            if (!keepOld)
                db.IsoSources.Remove(row);
            db.IsoSources.Add(new IsoSourceRow { DatacenterId = datacenterId, VolId = newVolId, Url = row.Url, Checksum = row.Checksum, DownloadedAt = row.DownloadedAt });
            await db.SaveChangesAsync(ct);
        }
        catch (Exception ex) when (IsSourceStoreFailure(ex))
        {
            logger.LogWarning(ex, "Adresse d'origine de l'ISO {VolId} non déplacée", oldVolId);
        }
    }

    // Name, size, space on the node's system disk (transit), token right: everything that can be checked before sending the file.
    private async Task<(DatacenterRecord Datacenter, IsoLibraryDto Library, string Target)> PrepareUploadAsync(string datacenterId, string fileName,
        string? node, long length, CancellationToken ct)
    {
        if (ProxmoxValidator.IsoFileName(fileName) is { } error)
            throw ApiException.Validation(error);
        var max = settings.GetInteger(IsoSettings.UploadMaxGb) << 30;
        if (length <= 0)
            throw ApiException.Validation(Messages.Iso_Empty);
        if (length > max)
            throw ApiException.Validation(F(Messages.Iso_TooLarge, DisplayFormat.Bytes(max)));

        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var library = await LibraryAsync(datacenter, ct, usage: false);
        var target = Target(library, node, fileName);
        target = await RoomAsync(datacenter, library.Shared && string.IsNullOrEmpty(node) ? library.Nodes : [target], length, ct) ?? target;
        await EnsureTemplateRightAsync(datacenter, library.Storage!, ct);
        return (datacenter, library, target);
    }

    /// <summary>
    ///     Does the token have <c>Datastore.AllocateTemplate</c> on the storage (ISO upload and download)? Without it, Proxmox refuses the upload
    ///     before reading its content and cuts the connection. Unreadable rights: no refusal (Proxmox will decide).
    /// </summary>
    private async Task EnsureTemplateRightAsync(DatacenterRecord datacenter, string storage, CancellationToken ct)
    {
        if (await StorageRightsAsync(datacenter, storage, ct) is { } granted && !granted.Contains(TokenCommands.IsoPrivilege))
            throw ApiException.InvalidState(F(Messages.Iso_MissingRight, datacenter.Name, $"/storage/{storage}"));
    }

    /// <summary>Privileges of the token on "/storage/{stockage}"; null if they are unreadable.</summary>
    private async Task<IReadOnlySet<string>?> StorageRightsAsync(DatacenterRecord datacenter, string storage, CancellationToken ct)
    {
        var path = $"/storage/{storage}";
        try
        {
            return await TokenPrivileges.ReadAsync(clients.CreateReader(datacenter), path, ct);
        }
        catch (ProxmoxApiException ex)
        {
            logger.LogInformation("Droits du jeton de {Datacenter} sur {Path} illisibles : {Message}", datacenter.Name, path, ex.Message);
            return null;
        }
    }

    /// <summary>
    ///     ISO storages where the token can delete (<c>Datastore.Allocate</c>); null if one of the rights is unreadable (Delete remains
    ///     offered, Proxmox will decide).
    /// </summary>
    private async Task<IReadOnlyList<string>?> DeletableStoragesAsync(DatacenterRecord datacenter, IEnumerable<string> storages, CancellationToken ct)
    {
        var read = await Task.WhenAll(storages.Distinct(StringComparer.Ordinal)
            .Select(async s => (Storage: s, Rights: await StorageRightsAsync(datacenter, s, ct))));
        return read.Any(r => r.Rights is null)
            ? null
            : [.. read.Where(r => r.Rights!.Contains(TokenCommands.IsoDeletePrivilege)).Select(r => r.Storage).Order(StringComparer.Ordinal)];
    }

    /// <remarks>
    ///     <c>usage</c> set to false for an upload or a download: they do not read "in the drive of", and save themselves reading the
    ///     configuration of each VM of the datacenter (one per VM, twice per upload).
    /// </remarks>
    private async Task<IsoLibraryDto> LibraryAsync(DatacenterRecord datacenter, CancellationToken ct, bool usage = true, bool kept = false,
        List<(string Node, string Name)>? unread = null)
    {
        var storages = await IsoStoragesAsync(datacenter, ct);
        var files = await ContentsAsync(datacenter, storages, kept, ct);
        var candidates = storages.GroupBy(s => s.Storage, StringComparer.Ordinal).Select(g => (g.Key, g.Any(s => s.Shared))).ToList();
        var (storage, source) = IsoRules.ChooseStorage(candidates, files, settings.GetText(IsoSettings.Storage));
        var target = storages.Where(s => s.Storage == storage).ToList();
        var drivers = settings.GetText(IsoSettings.DriversUrl);
        files = IsoRules.WithSources(IsoRules.WithUsage(files, usage ? await UsageAsync(datacenter, ct, unread: unread) : []), await SourcesAsync(datacenter.Id, ct));
        var deletable = await DeletableStoragesAsync(datacenter, files.Select(f => f.Storage), ct);
        return new IsoLibraryDto
        {
            DeletableStorages = deletable,
            DatacenterId = datacenter.Id, Storage = storage, Shared = target.Any(s => s.Shared), Source = source,
            StorageTotal = target.FirstOrDefault()?.Total ?? 0, StorageUsed = target.FirstOrDefault()?.Used ?? 0,
            Nodes = [.. target.Select(s => s.Node).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)],
            Files = files, MaxUploadBytes = settings.GetInteger(IsoSettings.UploadMaxGb) << 30,
            UploadMinutes = (int)settings.GetInteger(IsoSettings.UploadMinutes),
            Storages = [.. storages.Select(s => new IsoStorageDto(s.Storage, s.Node, s.Shared, s.Total, s.Used))],
            MoveMarginPercent = (int)settings.GetInteger(IsoSettings.MoveMarginPercent),
            DriversUrl = TextRules.NullIfBlank(drivers), ReadAt = time.GetUtcNow()
        };
    }

    /// <summary>Write node: the requested one if it sees the storage, otherwise the only possible one (a shared storage: the first).</summary>
    /// <summary>
    ///     Node receiving the upload: the candidate whose system disk has the most space (Proxmox drops the file there before
    ///     copying it); refused if even that one would keep less than the margin in the Settings. Null: disks unreadable, the upload goes to the
    ///     planned target.
    /// </summary>
    private async Task<string?> RoomAsync(DatacenterRecord datacenter, IReadOnlyList<string> candidates, long length, CancellationToken ct)
    {
        var reader = clients.CreateReader(datacenter);
        var roots = new List<(string Node, long Total, long Available)>();
        foreach (var candidate in candidates)
        {
            try
            {
                var status = NodeParsers.Status(await reader.GetAsync<System.Text.Json.JsonElement>($"nodes/{Uri.EscapeDataString(candidate)}/status", ct: ct));
                if (status.RootTotal > 0)
                    roots.Add((candidate, status.RootTotal, status.RootAvailable));
            }
            catch (ProxmoxApiException ex)
            {
                logger.LogInformation("Disque système de {Node} illisible : {Message}", candidate, ex.Message);
            }
        }

        if (roots.Count == 0)
            return null;
        var best = roots.MaxBy(r => r.Available);
        var margin = settings.GetInteger(IsoSettings.RootMarginPercent);
        return IsoRules.UploadFits(length, best.Total, best.Available, margin)
            ? best.Node
            : throw ApiException.Validation(F(Messages.Iso_NoRoom, best.Node, DisplayFormat.Bytes(best.Available)));
    }

    private static string Target(IsoLibraryDto library, string? node, string fileName)
    {
        if (library.Storage is not { } storage)
            throw ApiException.Validation(Messages.Iso_NoStorage);
        if (library.Nodes.Count == 0)
            throw ApiException.Validation(F(Messages.Iso_StorageNotOnNode, storage));
        string target;
        if (!string.IsNullOrEmpty(node))
        {
            target = library.Nodes.Contains(node, StringComparer.Ordinal)
                ? node
                : throw ApiException.Validation(F(Messages.Iso_StorageNotOnNode, storage));
        }
        else
        {
            target = library.Shared || library.Nodes.Count == 1
                ? library.Nodes[0]
                : throw ApiException.Validation(F(Messages.Iso_NodeRequired, storage));
        }

        if (library.Files.Any(f => f.Storage == storage && (library.Shared || f.Node == target) && f.Name.Equals(fileName, StringComparison.OrdinalIgnoreCase)))
            throw ApiException.Conflict(F(Messages.Iso_AlreadyExists, fileName, storage));
        return target;
    }

    /// <summary>Before an ISO is removed or renamed: a VM that may have it in its drive but could not be read refuses the action (409, named).</summary>
    private static void EnsureUsageRead(IsoFileDto file, IEnumerable<(string Node, string Name)> unread)
    {
        if (unread.Where(v => file.Shared || v.Node == file.Node).Select(v => v.Name).ToList() is { Count: > 0 } names)
            throw ApiException.InvalidState(F(Messages.Iso_UsageUnread, file.Name, ObjectList.Block(names)));
    }

    /// <summary>
    ///     The same in the drives of the other datacenters that see this storage, or may; their VMs are not named, the person may not see them. One that
    ///     does not answer: refused.
    /// </summary>
    public async Task EnsureUnusedElsewhereAsync(DatacenterRecord datacenter, IsoFileDto file, CancellationToken ct)
    {
        var sharing = await writers.BackupStorageSharingAsync(datacenter, file.Storage, ct);
        if (sharing.Alone)
            return;
        var others = (await datacenters.GetAllAsync(ct)).Where(d => d.Id != datacenter.Id && sharing.Others.Contains(d.Id, StringComparer.Ordinal)).ToList();
        if (others.Count == 0)
            throw Unread(datacenter.Name);
        foreach (var other in others)
        {
            var volumes = sharing.OtherStorages.Where(s => s.DatacenterId == other.Id).Select(s => IsoRules.VolId(s.Storage, file.Name)).ToHashSet(StringComparer.Ordinal);
            var unread = new List<(string Node, string Name)>();
            IReadOnlyList<(string VolId, string Node, IsoUseDto Vm)> loaded;
            try
            {
                loaded = await UsageAsync(other, ct, unread: unread);
            }
            catch (ApiException ex)
            {
                logger.LogInformation("ISO {Name}: the drives of {Datacenter} cannot be read ({Message})", file.Name, other.Name, ex.Message);
                throw Unread(other.Name);
            }

            if (loaded.Any(l => volumes.Contains(l.VolId)))
                throw ApiException.InvalidState(F(Messages.Iso_InUseElsewhere, file.Name, other.Name));
            if (volumes.Count == 0 || unread.Count > 0)
                throw Unread(other.Name);
        }

        ApiException Unread(string name) => ApiException.InvalidState(F(Messages.Iso_ElsewhereUnread, file.Name, name));
    }

    /// <summary>
    ///     ISOs in a CD drive of each VM and template (configurations read a few at a time): volume, VM node, VM. An unreadable
    ///     configuration does not count in the drive; it is added to <paramref name="unread" />.
    /// </summary>
    private async Task<IReadOnlyList<(string VolId, string Node, IsoUseDto Vm)>> UsageAsync(DatacenterRecord datacenter, CancellationToken ct,
        IReadOnlySet<string>? nodes = null, List<(string Node, string Name)>? unread = null)
    {
        var reader = clients.CreateReader(datacenter);
        var silent = new ConcurrentBag<(string Node, string Name)>();
        var vms = (await inventory.GetGuestsAsync(datacenter, ct)).Where(g => g.Type == GuestType.Qemu && (nodes is null || nodes.Contains(g.Node)))
            .ToList();
        using var gate = new SemaphoreSlim(8);
        var loaded = await Task.WhenAll(vms.Select(async g =>
        {
            await gate.WaitAsync(ct);
            try
            {
                var config = PveJson.TextMap(await reader.GetAsync<System.Text.Json.JsonElement>($"nodes/{g.Node}/qemu/{g.VmId}/config", ct: ct));
                return IsoRules.Loaded(GuestConfigParser.Parse(GuestType.Qemu, config).Disks)
                    .Select(d => (VolId: $"{d.Storage}:{d.Volume}", g.Node, Vm: new IsoUseDto(g.VmId, g.Name)));
            }
            catch (ApiException ex)
            {
                logger.LogDebug("ISO : configuration de {Guest} illisible ({Message})", g.Name, ex.Message);
                silent.Add((g.Node, g.Name));
                return [];
            }
            finally
            {
                gate.Release();
            }
        }));
        unread?.AddRange(silent.OrderBy(v => v.Name, StringComparer.OrdinalIgnoreCase));
        return [.. loaded.SelectMany(l => l)];
    }

    /// <summary>ISOs of a single storage (each node that sees it), with the VMs that have them in a drive: renaming.</summary>
    private async Task<IReadOnlyList<IsoFileDto>> StorageFilesAsync(DatacenterRecord datacenter, string storage, List<(string Node, string Name)> unread,
        CancellationToken ct)
    {
        var storages = (await IsoStoragesAsync(datacenter, ct)).Where(s => string.Equals(s.Storage, storage, StringComparison.Ordinal)).ToList();
        if (storages.Count == 0)
            return [];
        var files = await ReadAsync(datacenter, storages, ct);
        return IsoRules.WithUsage(files, await UsageAsync(datacenter, ct,
            storages.Any(s => s.Shared) ? null : storages.Select(s => s.Node).ToHashSet(StringComparer.Ordinal), unread));
    }

    /// <summary>Active storages that accept ISOs, on the online nodes.</summary>
    private async Task<IReadOnlyList<StorageSummary>> IsoStoragesAsync(DatacenterRecord datacenter, CancellationToken ct)
    {
        var nodesTask = inventory.GetNodesAsync(datacenter, ct);
        var storages = await inventory.GetStoragesAsync(datacenter, ct);
        var online = (await nodesTask).Where(n => n.Online).Select(n => n.Name).ToHashSet(StringComparer.Ordinal);
        return
        [
            .. storages.Where(s => s.Active && online.Contains(s.Node) && s.Accepts("iso"))
                .OrderBy(s => s.Node, StringComparer.Ordinal)
        ];
    }

    /// <summary>
    ///     ISOs of each storage: a shared storage is read once, from the first node that sees it; a local storage, on each
    ///     node. An unreadable storage is skipped (noted in the log).
    /// </summary>
    private async Task<IReadOnlyList<IsoFileDto>> ReadAsync(DatacenterRecord datacenter, IReadOnlyList<StorageSummary> storages, CancellationToken ct)
    {
        var files = await IsoStorageContent.ReadAsync(clients.CreateReader(datacenter), storages, "iso", "ISO", logger, (group, volumes) =>
            volumes.Where(IsoStorageContent.IsIso).Select(c => new IsoFileDto
            {
                Storage = group[0].Storage, Node = group[0].Node, Shared = group[0].Shared, VolId = c.VolId, Name = NewVmRules.IsoName(c.VolId), Size = c.Size ?? 0,
                CTime = c.CTime ?? 0
            }), ct);
        return [.. files.OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase).ThenBy(f => f.Node, StringComparer.Ordinal)];
    }

    /// <summary>Write to Proxmox: audited (success and failure), task followed in the banner.</summary>
    private async Task<OperationResult> WriteAsync(DatacenterRecord datacenter, AppUser user, string action, string name, string details, string description,
        Func<ProxmoxClient, Task<string?>> write)
    {
        var stopwatch = Stopwatch.StartNew();
        var context = new AuditContext { EntityName = name, Datacenter = datacenter, Details = details };
        try
        {
            string? upid;
            try
            {
                upid = await write(clients.CreateWriter(datacenter, user));
            }
            finally
            {
                ForgetContents(datacenter.Id);
            }

            await audit.LogAsync(user, action, AuditEntityTypes.Datacenter, datacenter.Id, context with { Duration = stopwatch.Elapsed, Upid = upid });
            logger.LogInformation("ISO : {Action} {Name} sur {Datacenter} par {User}", action, name, datacenter.Name, user.Email);
            return upid is not null && upid.StartsWith("UPID:", StringComparison.Ordinal)
                ? new OperationResult { Upid = upid, Task = await tracker.TrackAsync(datacenter, upid, description, user) }
                : new OperationResult();
        }
        catch (Exception ex)
        {
            // Also an interrupted upload (browser closed, stream broken) after Proxmox started receiving: audited like any failure.
            await audit.LogAsync(user, action, AuditEntityTypes.Datacenter, datacenter.Id,
                context.Failed(ex is OperationCanceledException ? Messages.Iso_WriteInterrupted : ex.Message, stopwatch.Elapsed));
            throw;
        }
    }
}
