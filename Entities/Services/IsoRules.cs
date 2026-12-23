using System.Globalization;
using Entities.Localization;
using Entities.Models;
using Entities.Validation;

namespace Entities.Services;

/// <summary>VirtIO drivers to download: ISO storage of the node, file name, address; the volume they will have.</summary>
public sealed record DriversDownload(string Storage, string FileName, string Url)
{
    /// <summary>Proxmox volume once downloaded ("local:iso/virtio-win.iso").</summary>
    public string Volume => $"{Storage}:iso/{FileName}";
}

/// <summary>
///     ISO images: CD drive of a VM (insert, eject), storage to send them to, file name derived from an address, order of the choices.
/// </summary>
public static partial class IsoRules
{
    /// <summary>Last number of a SCSI drive accepted by Proxmox (scsi0 to scsi30).</summary>
    public const int MaxScsi = 30;

    /// <summary>
    ///     An upload from the computer fits on the system disk of the node (Proxmox puts the file there, in /var/tmp, before copying it): at least
    ///     <paramref name="marginPercent" /> % stays free afterwards. Otherwise the disk fills up and Ceph or pve-cluster stop.
    /// </summary>
    public static bool UploadFits(long length, long rootTotal, long rootAvailable, long marginPercent) =>
        rootTotal > 0 && rootAvailable - length >= rootTotal * Math.Clamp(marginPercent, 0, 100) / 100;

    /// <summary>
    ///     The ISOs come from several storages (a copy on "nas", the original on "cephfs"): each line then says its own;
    ///     on a single storage, nothing to add.
    /// </summary>
    public static bool SpansStorages(IEnumerable<IsoFileDto> files)
    {
        ArgumentNullException.ThrowIfNull(files);
        return files.Select(f => f.Storage).Distinct(StringComparer.Ordinal).Take(2).Count() > 1;
    }

    /// <summary>Value of an empty CD drive (the drive stays, the ISO is removed).</summary>
    public const string EjectValue = "none,media=cdrom";

    /// <summary>Value of a CD drive that holds the ISO.</summary>
    public static string CdValue(string volId) => $"{volId},media=cdrom";

    /// <summary>
    ///     VMs offered by "Insert" of an ISO (ISO page): QEMU VMs excluding templates, except those that already have it in a drive (Proxmox
    ///     would refuse), by name.
    /// </summary>
    public static IReadOnlyList<GuestSummary> InsertCandidates(IEnumerable<GuestSummary> guests, IsoFileDto file)
    {
        ArgumentNullException.ThrowIfNull(guests);
        ArgumentNullException.ThrowIfNull(file);
        var loaded = file.UsedBy.Select(u => u.VmId).ToHashSet();
        return [.. guests.Where(g => g is { Type: GuestType.Qemu, IsTemplate: false } && !loaded.Contains(g.VmId)).OrderBy(g => g.Name, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>CD drives that hold an ISO (neither empty, nor physical drive, nor cloud-init drive), in the order of the keys.</summary>
    public static IReadOnlyList<GuestDisk> Loaded(IEnumerable<GuestDisk> disks) =>
        [.. disks.Where(d => d is { IsCdrom: true, Storage: not null, IsCloudInit: false }).OrderBy(d => d.Key, StringComparer.Ordinal)];

    /// <summary>Drive that already holds this ISO (null: none); inserting it again would add a 2nd drive with the same image.</summary>
    public static string? LoadedIn(IEnumerable<GuestDisk> disks, string volId) =>
        Loaded(disks).FirstOrDefault(d => string.Equals($"{d.Storage}:{d.Volume}", volId, StringComparison.Ordinal))?.Key;

    /// <summary>"Replace the CD": the first drive that holds an ISO (null: none, the ISO goes into an empty or new drive).</summary>
    public static string? ReplaceTarget(IEnumerable<GuestDisk> disks) => Loaded(disks) is [var first, ..] ? first.Key : null;

    /// <summary>
    ///     Drive to insert an ISO into: the first empty CD drive, otherwise a new SCSI drive at the first free number (hot-added);
    ///     never a drive that already holds an ISO. Null: no free SCSI number left.
    /// </summary>
    /// <param name="disks">Disks of the configuration.</param>
    /// <param name="configKeys">All the keys of the configuration (a taken number is not reused).</param>
    public static (string Key, bool Added)? InsertTarget(IEnumerable<GuestDisk> disks, IEnumerable<string> configKeys)
    {
        if (disks.Where(d => d is { IsCdrom: true, Storage: null, Volume: "none" }).OrderBy(d => d.Key, StringComparer.Ordinal).FirstOrDefault() is { } empty)
            return (empty.Key, false);
        var used = configKeys.ToHashSet(StringComparer.Ordinal);
        for (var i = 0; i <= MaxScsi; i++)
        {
            var key = string.Create(CultureInfo.InvariantCulture, $"scsi{i}");
            if (!used.Contains(key))
                return (key, true);
        }

        return null;
    }

    /// <summary>Volume of an ISO downloaded into a storage ("local:iso/debian-13.iso"), key of its original address.</summary>
    public static string VolId(string storage, string fileName) => $"{storage}:iso/{fileName}";

    /// <summary>
    ///     Argument of "iso-rename": "storage:old:new"; null if one of the three is invalid or if the name does not change
    ///     (nothing is sent; the script redoes the same checks).
    /// </summary>
    public static string? RenameArgument(string storage, string oldName, string newName) =>
        ProxmoxValidator.IsoFileName(oldName) is null && ProxmoxValidator.IsoFileName(newName) is null && !string.Equals(oldName, newName, StringComparison.Ordinal)
        && RenameStorageRegex().IsMatch(storage)
            ? $"{storage}:{oldName}:{newName}"
            : null;

    [System.Text.RegularExpressions.GeneratedRegex("^[A-Za-z][A-Za-z0-9._-]{0,63}\\z")]
    private static partial System.Text.RegularExpressions.Regex RenameStorageRegex();

    /// <summary>
    ///     Address to keep for "Download to another datacenter": the given address, unless it carries a credential
    ///     ("https://account:secret@host/…") or query parameters ("?token=…", signed addresses), which must neither be kept in the database nor
    ///     be read by those who read the library: null then.
    /// </summary>
    public static string? KeepableUrl(string? url) =>
        Uri.TryCreate(url?.Trim(), UriKind.Absolute, out var uri) && uri.UserInfo.Length == 0 && uri.Query.Length == 0 ? url!.Trim() : null;

    /// <summary>Address for the audit: the credential of an "https://account:secret@host/…" address is masked ("https://***@host/…").</summary>
    public static string ForAudit(string? url)
    {
        var text = url?.Trim() ?? "";
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || (uri.UserInfo.Length == 0 && uri.Query.Length == 0 && uri.Fragment.Length == 0))
            return text;
        // Query parameters ("?token=…", signed address) and fragment masked too: they do not go into the audit.
        var builder = new UriBuilder(uri) { Fragment = "" };
        if (uri.UserInfo.Length > 0)
            (builder.UserName, builder.Password) = ("***", "");
        if (uri.Query.Length > 0)
            builder.Query = "***";
        return builder.Uri.ToString();
    }

    /// <summary>Original address and checksum of each ISO downloaded by URL, by its volume; the others stay without an address.</summary>
    public static IReadOnlyList<IsoFileDto> WithSources(IEnumerable<IsoFileDto> files, IReadOnlyDictionary<string, (string Url, string? Checksum)> sources)
    {
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(sources);
        // An old line kept before the sorting of KeepableUrl is not read back if it carries a credential or parameters.
        return [.. files.Select(f => sources.TryGetValue(f.VolId, out var s) && KeepableUrl(s.Url) is { } url ? f with { SourceUrl = url, SourceChecksum = s.Checksum } : f)];
    }

    /// <summary>Last copy of this volume in the library (a local storage has one per node): its original address can be forgotten.</summary>
    public static bool IsLastCopy(IEnumerable<IsoFileDto> files, string volId) => files.Count(f => f.VolId == volId) <= 1;

    /// <summary>
    ///     VMs that have each ISO copy in a drive: on a shared storage, all those that load the volume; on a local
    ///     storage, only those of the node of the copy (the same volume name there designates a file specific to each node).
    /// </summary>
    /// <param name="files">ISO copies read.</param>
    /// <param name="loads">Loaded drives: volume, node of the VM, VM.</param>
    public static IReadOnlyList<IsoFileDto> WithUsage(IEnumerable<IsoFileDto> files, IEnumerable<(string VolId, string Node, IsoUseDto Vm)> loads)
    {
        var byVolume = loads.ToLookup(l => l.VolId, StringComparer.Ordinal);
        return
        [
            .. files.Select(f =>
            {
                var vms = byVolume[f.VolId].Where(l => f.Shared || string.Equals(l.Node, f.Node, StringComparison.Ordinal))
                    .Select(l => l.Vm).DistinctBy(v => v.VmId).OrderBy(v => v.Name, StringComparer.OrdinalIgnoreCase).ToList();
                return vms.Count == 0 ? f : f with { UsedBy = vms };
            })
        ];
    }

    /// <summary>
    ///     ISOs offered for the drive of a VM: the VirtIO drivers first for Windows, then the most recent; an ISO seen by two
    ///     storages only appears once per storage.
    /// </summary>
    public static IReadOnlyList<IsoFileDto> Choices(IEnumerable<IsoFileDto> isos, bool windows) =>
    [
        .. isos.DistinctBy(i => i.VolId, StringComparer.Ordinal)
            .OrderByDescending(i => windows && NewVmRules.IsDriversIso(i.Name))
            .ThenByDescending(i => i.CTime)
            .ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase)
    ];

    /// <summary>
    ///     Storage to send ISOs to: that of the parameter if it is filled in; otherwise the one that already holds the most (a shared one first
    ///     on a tie), otherwise the first shared one, otherwise "local", otherwise the first. Null: no storage accepts ISOs.
    /// </summary>
    /// <param name="candidates">Active storages that accept ISOs (one per name).</param>
    /// <param name="files">ISOs already present.</param>
    /// <param name="configured">"operations.iso.stockage" parameter (empty: automatic).</param>
    public static (string? Storage, IsoStorageSource Source) ChooseStorage(IReadOnlyList<(string Storage, bool Shared)> candidates,
        IEnumerable<IsoFileDto> files, string? configured)
    {
        if (!string.IsNullOrWhiteSpace(configured))
            return (configured.Trim(), IsoStorageSource.Configured);
        if (candidates.Count == 0)
            return (null, IsoStorageSource.Auto);

        var counts = files.GroupBy(f => f.Storage, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
        var best = candidates.OrderByDescending(c => counts.GetValueOrDefault(c.Storage))
            .ThenByDescending(c => c.Shared)
            .ThenByDescending(c => c.Storage == "local")
            .ThenBy(c => c.Storage, StringComparer.Ordinal)
            .First();
        return (best.Storage, IsoStorageSource.Auto);
    }

    /// <summary>
    ///     Name accepted by Proxmox for a file from the computer: spaces and special characters replaced by "_", accents removed
    ///     ("Win Server 2022 (FR).iso" → "Win_Server_2022_FR_.iso").
    /// </summary>
    public static string SafeFileName(string name)
    {
        var plain = TextFold.Strip(name.Trim());
        var safe = new string([.. plain.Select(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-' ? c : '_')]);
        while (safe.Contains("__", StringComparison.Ordinal))
            safe = safe.Replace("__", "_", StringComparison.Ordinal);
        return safe.TrimStart('.', '_', '-');
    }

    /// <summary>
    ///     VirtIO drivers to have downloaded by the node of a new Windows VM: ISO storage of the node (that of the parameter if it
    ///     is there, otherwise chosen as for the ISO page), file name derived from the address (prefixed "virtio-win-" to be recognized later).
    ///     Null: address refused, without an .iso file, or no ISO storage on the node.
    /// </summary>
    /// <param name="url">"operations.iso.pilotes-virtio" parameter.</param>
    /// <param name="nodeStorages">Active storages of the node that accept ISOs.</param>
    /// <param name="isoVolumes">ISOs already seen from the node (to choose the best stocked storage).</param>
    /// <param name="configured">"operations.iso.stockage" parameter (empty: automatic).</param>
    public static DriversDownload? DriversDownload(string? url, IReadOnlyList<(string Storage, bool Shared)> nodeStorages, IEnumerable<string> isoVolumes,
        string? configured)
    {
        if (ProxmoxValidator.IsoUrl(url) is not null || !FileNameFromUrl(url).EndsWith(".iso", StringComparison.OrdinalIgnoreCase)
                                                                 || nodeStorages.Count == 0)
            return null;
        var name = SafeFileName(FileNameFromUrl(url));
        if (!NewVmRules.IsDriversIso(name))
            name = "virtio-win-" + name;
        if (ProxmoxValidator.IsoFileName(name) is not null)
            return null;
        var wanted = configured?.Trim();
        var storage = nodeStorages.Any(s => s.Storage == wanted)
            ? wanted!
            : ChooseStorage(nodeStorages, isoVolumes.Select(v => new IsoFileDto { Storage = NewVmRules.IsoStorage(v) ?? "" }), null).Storage!;
        return new DriversDownload(storage, name, url!.Trim());
    }

    /// <summary>File name at the end of an address ("…/virtio-win.iso?x=1" → "virtio-win.iso"), empty if it does not end in .iso or .img.</summary>
    public static string FileNameFromUrl(string? url)
    {
        if (!Uri.TryCreate(url?.Trim(), UriKind.Absolute, out var uri))
            return "";
        var name = Uri.UnescapeDataString(uri.Segments.LastOrDefault() ?? "").Trim('/');
        return name.EndsWith(".iso", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".img", StringComparison.OrdinalIgnoreCase) ? name : "";
    }
}
