using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace Wilco.Api.Services;

/// <summary>Free user-data of a VM: read for the Cloud-init window, written or removed before saving the cloud-init.</summary>
public interface ICloudInitUserDataService
{
    /// <summary>wilco file in place, "user=" set by hand, storages of the node that accept snippets, maximum size.</summary>
    Task<CloudInitUserDataDto> GetAsync(string datacenterId, int vmId, CancellationToken ct);

    /// <summary>
    ///     <see cref="CloudInitUpdateRequest.UserData" />: null, nothing; empty, wilco "user=" removed then only its file; otherwise checked
    ///     (size, "#cloud-config", YAML), written on the node by the script (arming veto, audit of the hash) then referenced in "user=".
    /// </summary>
    /// <returns>Why the old file was kept although this VM no longer refers to it; null otherwise.</returns>
    Task<string?> ApplyAsync(string datacenterId, int vmId, CloudInitUpdateRequest request, AppUser user, CancellationToken ct);
}

/// <summary>Verb of the nodes' script for user-data ("snippet-user", "snippet-user-remove"): test seam above <see cref="NodeSshService" />.
/// </summary>
internal interface ICloudInitUserDataShell
{
    Task<NodeSshRun> RunAsync(DatacenterRecord datacenter, string node, NodeSshCommand command, AppUser user, string argument, string? input, string auditDetails,
        NodeSshAuditGuest guest, CancellationToken ct);
}

/// <summary>Through the maintenance SSH key: arming veto (command that modifies the node), audit under "Cloud-init" with the given detail,
/// never the input.</summary>
internal sealed class CloudInitUserDataShell(NodeSshService ssh) : ICloudInitUserDataShell
{
    public Task<NodeSshRun> RunAsync(DatacenterRecord datacenter, string node, NodeSshCommand command, AppUser user, string argument, string? input,
        string auditDetails, NodeSshAuditGuest guest, CancellationToken ct) =>
        ssh.RunAsync(datacenter, node, command, user, static _ => Task.CompletedTask, ct, argument, input: input, auditDetails: auditDetails, auditGuest: guest,
            auditAction: AuditActions.CloudInit);
}

/// <summary>
///     Free user-data: the file "wilco-&lt;n°&gt;-user.yaml" on a storage that already accepts snippets (never enabled here), written by
///     the script of the VM's node, then "cicustom: user=" set by <see cref="IGuestOperationsService.ConfigureAsync" /> (veto, audit); the
///     content only goes through the script's standard input, the audit keeps only its hash.
/// </summary>
internal sealed class CloudInitUserDataService(
    IInventoryService inventory,
    IProxmoxClientFactory clients,
    IGuestOperationsService guests,
    ISettingsService settings,
    ICloudInitUserDataShell shell,
    IPbsWriterService writers) : ICloudInitUserDataService
{
    public async Task<CloudInitUserDataDto> GetAsync(string datacenterId, int vmId, CancellationToken ct)
    {
        var context = await QemuAsync(datacenterId, vmId, ct);
        var cicustom = (await ConfigAsync(context, ct)).GetValueOrDefault("cicustom");
        var storages = await inventory.GetStoragesAsync(context.Datacenter, ct);
        var ours = CloudInitUserDataRules.WilcoStorage(cicustom, vmId);
        return new CloudInitUserDataDto
        {
            Storage = ours, Foreign = ours is null ? CloudInitUserDataRules.UserVolume(cicustom) : null, Node = context.Guest.Node,
            Storages = CloudInitUserDataRules.Storages(context.Guest.Node, storages), MaxBytes = MaxBytes()
        };
    }

    public async Task<string?> ApplyAsync(string datacenterId, int vmId, CloudInitUpdateRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.UserData is null)
            return null;
        var context = await QemuAsync(datacenterId, vmId, ct);
        var raw = await ConfigAsync(context, ct);
        var cicustom = raw.GetValueOrDefault("cicustom");
        var guest = new NodeSshAuditGuest(vmId, context.Guest.Name, GuestType.Qemu);
        if (request.UserData.Length == 0)
            return await RemoveAsync(context, cicustom, guest, user, ct);

        if ((raw.GetValueOrDefault("ostype") ?? "").StartsWith("win", StringComparison.Ordinal))
            throw ApiException.Validation(Messages.CloudInitUserData_Windows);
        var content = request.UserData.Replace("\r\n", "\n", StringComparison.Ordinal);
        if ((CloudInitUserDataRules.Refusal(content, MaxBytes()) ?? YamlRefusal(content)) is { } refusal)
            throw ApiException.Validation(refusal);

        var previous = CloudInitUserDataRules.WilcoStorage(cicustom, vmId);
        var storage = (string.IsNullOrWhiteSpace(request.UserDataStorage) ? previous : request.UserDataStorage.Trim()) ?? "";
        var node = context.Guest.Node;
        var accepted = CloudInitUserDataRules.Storages(node, await inventory.GetStoragesAsync(context.Datacenter, ct));
        if (accepted.Count == 0)
            throw ApiException.Validation(string.Format(CultureInfo.CurrentCulture, Messages.CloudInitUserData_NoStorage, node));
        if (!accepted.Contains(storage, StringComparer.Ordinal) || CloudInitUserDataRules.Argument(storage, vmId) is not { } argument)
            throw ApiException.Validation(string.Format(CultureInfo.CurrentCulture, Messages.CloudInitUserData_StorageRefused, storage, node));
        // The file only carries the number of the VM: on a storage of two datacenters it would be that of the other VM too, run as root.
        if (await writers.IsFileStorageSharedAsync(context.Datacenter, storage, ct))
            throw ApiException.InvalidState(string.Format(CultureInfo.CurrentCulture, Messages.CloudInitUserData_StorageShared, storage));

        var run = await shell.RunAsync(context.Datacenter, node, NodeSshCommand.SnippetUser, user, argument, CloudInitUserDataRules.Input(content),
            CloudInitUserDataRules.AuditDetails(content) + "; " + CloudInitUserDataRules.Volume(storage, vmId), guest, ct);
        if (!run.Success)
            throw ApiException.InvalidState(string.Format(CultureInfo.CurrentCulture, Messages.CloudInitUserData_NotWritten, node, run.Error ?? ""));

        var next = CloudInitUserDataRules.WithUser(cicustom, storage, vmId);
        if (next != cicustom)
            await guests.ConfigureAsync(datacenterId, vmId, new Dictionary<string, string?> { ["cicustom"] = next }, AuditActions.CloudInit, $"cicustom={next}", user, ct);
        // Storage changed: the old wilco file of this VM, no longer referenced, is removed (that one only).
        if (previous is null || previous == storage || CloudInitUserDataRules.Argument(previous, vmId) is not { } old
            || await writers.IsFileStorageSharedAsync(context.Datacenter, previous, ct))
            return null;
        if (await KeptAsync(context, CloudInitUserDataRules.Volume(previous, vmId), ct) is { } kept)
            return kept;
        await shell.RunAsync(context.Datacenter, node, NodeSshCommand.SnippetUserRemove, user, old, null, CloudInitUserDataRules.Volume(previous, vmId), guest, ct);
        return null;
    }

    /// <summary>wilco "user=" removed from "cicustom" (the other parts kept), then only its file; a "user=" set by hand is not touched.</summary>
    private async Task<string?> RemoveAsync(GuestContext context, string? cicustom, NodeSshAuditGuest guest, AppUser user, CancellationToken ct)
    {
        var vmId = context.Guest.VmId;
        if (CloudInitUserDataRules.WilcoStorage(cicustom, vmId) is not { } storage || CloudInitUserDataRules.WithoutUser(cicustom, vmId) is not { } next
                                                                                 || CloudInitUserDataRules.Argument(storage, vmId) is not { } argument)
            return null;
        var values = next.Length == 0
            ? new Dictionary<string, string?> { ["delete"] = "cicustom" }
            : new Dictionary<string, string?> { ["cicustom"] = next };
        await guests.ConfigureAsync(context.Datacenter.Id, vmId, values, AuditActions.CloudInit, next.Length == 0 ? "cicustom retiré" : $"cicustom={next}", user, ct);
        // Storage of two datacenters: the file may be the one the VM with the same number of the other starts with, it stays.
        if (await writers.IsFileStorageSharedAsync(context.Datacenter, storage, ct))
            return null;
        if (await KeptAsync(context, CloudInitUserDataRules.Volume(storage, vmId), ct) is { } kept)
            return kept;
        var run = await shell.RunAsync(context.Datacenter, context.Guest.Node, NodeSshCommand.SnippetUserRemove, user, argument, null,
            CloudInitUserDataRules.Volume(storage, vmId), guest, ct);
        if (!run.Success)
            throw ApiException.InvalidState(string.Format(CultureInfo.CurrentCulture, Messages.CloudInitUserData_NotWritten, context.Guest.Node, run.Error ?? ""));
        return null;
    }

    /// <summary>
    ///     Why the file must stay: another VM or template (a copy keeps the "cicustom" of its model), or a snapshot, those of this VM included,
    ///     refers to it, and would no longer start without it. Something unreadable keeps it too. Null: nothing refers to it any more.
    /// </summary>
    private async Task<string?> KeptAsync(GuestContext context, string volume, CancellationToken ct)
    {
        var users = new ConcurrentBag<string>();
        var unread = 0;
        try
        {
            var vms = (await inventory.GetGuestsAsync(context.Datacenter, ct)).Where(g => g.Type == GuestType.Qemu);
            var reads = new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, (int)settings.GetInteger(HealthSettings.SnapshotReads)), CancellationToken = ct };
            await Parallel.ForEachAsync(vms, reads, async (vm, token) =>
            {
                try
                {
                    if (await ReferringAsync(new GuestContext(context.Datacenter, vm), context.Guest.VmId, volume, token) is { } name)
                        users.Add(name);
                }
                catch (ApiException)
                {
                    Interlocked.Increment(ref unread);
                }
            });
        }
        catch (ApiException)
        {
            unread++;
        }

        if (users.Min() is { } user)
            return string.Format(CultureInfo.CurrentCulture, Messages.CloudInitUserData_KeptUsed, volume, user);
        return unread > 0 ? string.Format(CultureInfo.CurrentCulture, Messages.CloudInitUserData_KeptUnsure, volume) : null;
    }

    /// <summary>Name of this VM, with its snapshot, if one of its configurations refers to the file; the present one of <paramref name="own" /> does not count.</summary>
    private async Task<string?> ReferringAsync(GuestContext vm, int own, string volume, CancellationToken ct)
    {
        if (vm.Guest.VmId != own && Refers(await ConfigAsync(vm, ct), volume))
            return vm.DisplayName;
        var reader = clients.CreateReader(vm.Datacenter);
        foreach (var snapshot in await reader.GetAsync<List<PveSnapshot>>($"{vm.Path}/snapshot", ct: ct))
            if (snapshot.Name != "current" && Refers(PveJson.TextMap(await reader.GetAsync<JsonElement>($"{vm.Path}/config",
                    new Dictionary<string, string?> { ["snapshot"] = snapshot.Name }, ct)), volume))
                return $"{vm.DisplayName}, snapshot {snapshot.Name}";
        return null;
    }

    private static bool Refers(IReadOnlyDictionary<string, string> config, string volume) =>
        (config.GetValueOrDefault("cicustom") ?? "").Split(',').Any(part => part.Split('=', 2) is [_, var file] && file.Trim() == volume);

    /// <summary>"Cloud-init: free user-data size" setting, in bytes, bounded by the script.</summary>
    private int MaxBytes() => (int)Math.Clamp(settings.GetInteger(ModelesSettings.UserDataMaxKb) * 1024, 1024, CloudInitUserDataRules.ScriptMaxBytes);

    /// <summary>The YAML parses and its root is a mapping (cloud-init accepts nothing else); otherwise the refusal, with the line.</summary>
    internal static string? YamlRefusal(string content)
    {
        try
        {
            var stream = new YamlStream();
            stream.Load(new StringReader(content));
            return stream.Documents.Count == 1 && stream.Documents[0].RootNode is YamlMappingNode
                ? null
                : string.Format(CultureInfo.CurrentCulture, Messages.CloudInitUserData_BadYaml, 1, "mapping expected");
        }
        catch (YamlException ex)
        {
            return string.Format(CultureInfo.CurrentCulture, Messages.CloudInitUserData_BadYaml, ex.Start.Line, ex.Message);
        }
        catch (InvalidOperationException ex)
        {
            // Nested too deeply: the reader gives up without a position.
            return string.Format(CultureInfo.CurrentCulture, Messages.CloudInitUserData_BadYaml, 1, ex.Message);
        }
    }

    private async Task<GuestContext> QemuAsync(string datacenterId, int vmId, CancellationToken ct)
    {
        var context = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        return context.Guest.Type == GuestType.Qemu
            ? context
            : throw ApiException.Validation(string.Format(CultureInfo.CurrentCulture, Messages.CloudInit_NoDrive, context.Guest.Name));
    }

    private async Task<IReadOnlyDictionary<string, string>> ConfigAsync(GuestContext context, CancellationToken ct) =>
        await clients.RawConfigAsync(context, ct);
}
