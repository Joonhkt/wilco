using System.Collections.Concurrent;
using System.Globalization;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Services;

/// <summary>
///     Disk encryption: hardware (SED) read on the node by "disk-sed-scan" (SSH key, read-only: neither arming nor audit),
///     and Ceph (dm-crypt) read in GET /nodes/{node}/disks/list (osdencrypted). Disks tab of a node, Ceph page, Health, OSD creation.
/// </summary>
public interface IDiskEncryptionService
{
    /// <summary>
    ///     Hardware encryption of a node's disks, kept for the time of the setting noeuds.chiffrement.cache; unreadable: the reason. fresh: re-read
    ///     on the node without looking at the cache ("Hardware" OSD creation), the cache is updated.
    /// </summary>
    Task<NodeDiskSedDto> NodeAsync(DatacenterRecord datacenter, string node, CancellationToken ct, bool fresh = false);

    /// <summary>Encryption of each OSD of the datacenter (dm-crypt and SED of its disk); no Ceph or unreadable Ceph: empty.</summary>
    Task<CephEncryptionDto> CephAsync(DatacenterRecord datacenter, CancellationToken ct);
}

internal sealed class DiskEncryptionService(
    NodeSshService ssh,
    IProxmoxClientFactory clients,
    ICephService ceph,
    ISettingsService settings,
    TimeProvider time,
    ILogger<DiskEncryptionService> logger) : IDiskEncryptionService
{
    /// <summary>An unreadable node is re-read at the earliest after this delay (not an SSH connection at each opening).</summary>
    private static readonly TimeSpan _ErrorRetry = TimeSpan.FromMinutes(1);

    private readonly ConcurrentDictionary<(string Datacenter, string Node), (DateTimeOffset Until, NodeDiskSedDto Value)> _Cache = new();

    public async Task<NodeDiskSedDto> NodeAsync(DatacenterRecord datacenter, string node, CancellationToken ct, bool fresh = false)
    {
        var now = time.GetUtcNow();
        if (_Cache.TryGetValue((datacenter.Id, node), out var hit) && UseCached(fresh, hit.Until, now))
            return hit.Value;
        var value = await ReadNodeAsync(datacenter, node, ct);
        var keep = value.Error is null ? TimeSpan.FromMinutes(Math.Max(1, settings.GetInteger(NoeudsSettings.SedScanCacheMinutes))) : _ErrorRetry;
        _Cache[(datacenter.Id, node)] = (now + keep, value);
        return value;
    }

    /// <summary>Kept read still valid and no re-read requested (fresh: "Hardware" OSD creation).</summary>
    internal static bool UseCached(bool fresh, DateTimeOffset until, DateTimeOffset now) => !fresh && until > now;

    private async Task<NodeDiskSedDto> ReadNodeAsync(DatacenterRecord datacenter, string node, CancellationToken ct)
    {
        if (!await ssh.IsReadyAsync(ct))
            return new NodeDiskSedDto { Node = node, ErrorText = LocalText.Format(() => Messages.NodeSsh_NoKey) };
        // Never a first contact here: the host key is retained by "Try" (Integrations).
        if (!(await ssh.JoinedAsync(datacenter.Id, ct)).ContainsKey(node))
            return new NodeDiskSedDto { Node = node, ErrorText = LocalText.Format(() => Messages.NodeSsh_NotJoined, node) };
        var run = await ssh.RunAsync(datacenter, node, NodeSshCommand.DiskSedScan, AppUser.System, static _ => Task.CompletedTask, ct);
        if (!run.Success)
            return new NodeDiskSedDto
            {
                Node = node, ErrorText = run.ErrorText ?? ((run.Error ?? run.Tail) is { } raw ? (LocalText)raw : LocalText.Format(() => Messages.NodeSsh_NoKey))
            };
        return new NodeDiskSedDto { Node = node, Disks = DiskSedRules.Parse(run.Output) };
    }

    public async Task<CephEncryptionDto> CephAsync(DatacenterRecord datacenter, CancellationToken ct)
    {
        var overview = await ceph.GetOverviewAsync(datacenter.Id, false, ct);
        if (overview.Error is not null || overview.Hosts.Count == 0)
            return new CephEncryptionDto();
        var reader = clients.CreateReader(datacenter);
        var hosts = await Task.WhenAll(overview.Hosts.Where(h => h.Osds.Count > 0).Select(async host =>
        {
            var disksTask = ReadDisksAsync(reader, host.Name, ct);
            var sedTask = NodeAsync(datacenter, host.Name, ct);
            await Task.WhenAll(disksTask, sedTask);
            return (Host: host, Disks: disksTask.Result, Sed: sedTask.Result);
        }));

        var osds = new List<CephOsdEncryptionDto>();
        var errors = new List<LocalText>();
        foreach (var (host, disks, sed) in hosts)
        {
            if (sed.Error is not null)
                errors.Add(Unreadable(host.Name, sed));
            foreach (var osd in host.Osds)
            {
                var disk = disks?.FirstOrDefault(d => d.OsdIds?.Contains(osd.Id) == true || d.OsdId == osd.Id);
                var dmCrypt = disk is null ? null : NodeParsers.OsdEncrypted(disk);
                var diskSed = disk is null ? null : sed.Disks.FirstOrDefault(s => s.DevPath == disk.DevPath);
                osds.Add(new CephOsdEncryptionDto
                {
                    OsdId = osd.Id, Host = host.Name, DevPath = disk?.DevPath, DmCrypt = dmCrypt, Sed = diskSed, Kind = DiskSedRules.Kind(diskSed, dmCrypt)
                });
            }
        }

        return new CephEncryptionDto { Osds = osds.OrderBy(o => o.OsdId).ToList(), ErrorTexts = errors };
    }

    /// <summary>"pve1: disk encryption unreadable (reason)", the reason written at rendering, without repeating the node name it already carries.</summary>
    private static LocalText Unreadable(string host, NodeDiskSedDto sed) =>
        new(() => string.Format(CultureInfo.CurrentCulture, Messages.DiskSed_Unreadable, host, DiskSedRules.WithoutNodePrefix(sed.Error ?? "", host)));

    private async Task<List<PveDisk>?> ReadDisksAsync(ProxmoxClient reader, string node, CancellationToken ct)
    {
        try
        {
            return await reader.GetAsync<List<PveDisk>>($"nodes/{Uri.EscapeDataString(node)}/disks/list", ct: ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Chiffrement des OSD : disques de {Node} illisibles", node);
            return null;
        }
    }
}
