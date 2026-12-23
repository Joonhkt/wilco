using System.Globalization;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Data;

namespace Wilco.Api.Services;

/// <summary>"Disks without encryption" check: OSDs with neither dm-crypt nor SED enabled, and for each whether the disk can encrypt.</summary>
internal sealed partial class HealthService
{
    /// <summary>
    ///     One information item per datacenter with Ceph: OSDs encrypted neither by Ceph nor by their disk. The SED of each disk is read by the
    ///     SSH key (kept one hour by default); an unreadable node goes into the checks not done, its OSDs remain "SED not read".
    /// </summary>
    private async Task CheckDiskEncryptionAsync(DatacenterRecord dc, AddFinding add, List<LocalText> skipped, CancellationToken ct)
    {
        if (diskEncryption is null || !settings.GetBoolean(HealthSettings.DiskEncryptionEnabled))
            return;
        var encryption = await diskEncryption.CephAsync(dc, ct);
        foreach (var error in encryption.ErrorTexts)
            skipped.Add(error);
        AddAll(add, () => DiskEncryptionFinding(dc, encryption.Osds) is { } finding ? [finding] : []);
    }

    /// <summary>"See the disks" link: the Ceph page, list of the OSDs and their encryption.</summary>
    internal static string DiskEncryptionLink(string datacenterId) => AppLinks.Ceph(datacenterId) + "&view=" + HealthText.DisksView;

    /// <summary>"Disks without encryption" item of a datacenter (pure core), null if each OSD is encrypted or if Proxmox says nothing.</summary>
    internal static HealthFindingDto? DiskEncryptionFinding(DatacenterRecord dc, IReadOnlyList<CephOsdEncryptionDto> osds)
    {
        var plain = DiskSedRules.Unencrypted(osds);
        var unread = DiskSedRules.Unread(osds);
        if (plain.Count == 0 && unread.Count == 0)
            return null;
        var link = DiskEncryptionLink(dc.Id);
        // A SED not read remains "unknown" as on the Ceph page: never counted as "without encryption"; the reason is said here.
        var onlyUnread = plain.Count == 0;
        if (onlyUnread)
            plain = unread;
        return new HealthFindingDto
        {
            Severity = HealthSeverity.Info,
            Check = HealthCheckIds.DiskEncryption,
            Category = Messages.Sante_Category_Ceph,
            Title = string.Format(CultureInfo.CurrentCulture, onlyUnread ? Messages.Sante_DiskEncryptionUnread : Messages.Sante_DiskEncryption, plain.Count),
            Detail = onlyUnread ? Messages.Sante_DiskEncryptionUnreadDetail
                : unread.Count == 0 ? Messages.Sante_DiskEncryptionDetail
                : Messages.Sante_DiskEncryptionDetail + " " + string.Format(CultureInfo.CurrentCulture, Messages.Sante_DiskEncryptionUnreadMore, unread.Count),
            DatacenterName = dc.Name,
            Link = link,
            Items = plain.Select(o => new HealthItemDto
            {
                Label = string.Create(CultureInfo.InvariantCulture, $"osd.{o.OsdId}"),
                Link = AppLinks.Node(dc.Id, o.Host, "disks"),
                Note = DiskEncryptionNote(o)
            }).ToList()
        };
    }

    /// <summary>"Encrypt the network" link: the Ceph page, "Encrypt the Ceph network" dialog open.</summary>
    internal static string CephNetworkLink(string datacenterId) => AppLinks.Ceph(datacenterId) + "&action=" + HealthText.NetworkAction;

    /// <summary>
    ///     "Ceph network not encrypted between sites" item (pure core): two sites or more and ms_cluster_mode without "secure" preferred;
    ///     null otherwise, or if the modes have not been read.
    /// </summary>
    internal static HealthFindingDto? CephNetworkFinding(DatacenterRecord dc, CephOverviewDto ceph)
    {
        if (!CephNetworkRules.NeedsHealthInfo(ceph) || ceph.Network is not { } network)
            return null;
        return new HealthFindingDto
        {
            Severity = HealthSeverity.Info,
            Check = HealthCheckIds.CephNetworkEncryption,
            Category = Messages.Sante_Category_Ceph,
            // "secure crc": encryption preferred but not confirmed (daemon not restarted, CRC fallback allowed): the item stays.
            Title = string.Format(CultureInfo.CurrentCulture, CephNetworkRules.PrefersSecure(network.ClusterMode) ? Messages.Sante_CephNetworkPreferred : Messages.Sante_CephNetwork,
                CephSiteRules.SiteCount(ceph.Hosts)),
            Detail = string.Format(CultureInfo.CurrentCulture,
                CephNetworkRules.PrefersSecure(network.ClusterMode) ? Messages.Sante_CephNetworkPreferredDetail : Messages.Sante_CephNetworkDetail, network.ClusterMode),
            DatacenterName = dc.Name,
            Link = CephNetworkLink(dc.Id)
        };
    }

    /// <summary>"pve1 /dev/nvme1n1: SED possible (Opal 2.0), faster"; without SED: Ceph only; not read: said as is.</summary>
    private static string DiskEncryptionNote(CephOsdEncryptionDto osd)
    {
        var where = osd.DevPath is { } dev ? $"{osd.Host} {NodePlanRules.ShortDevice(dev)}" : osd.Host;
        return osd.Kind switch
        {
            DiskEncryptionKind.SedPossible => string.Format(CultureInfo.CurrentCulture, Messages.Sante_DiskEncryptionNote_Sed, where, osd.Sed?.Standard ?? "Opal"),
            DiskEncryptionKind.None => string.Format(CultureInfo.CurrentCulture, Messages.Sante_DiskEncryptionNote_DmCrypt, where),
            _ => string.Format(CultureInfo.CurrentCulture, Messages.Sante_DiskEncryptionNote_Unknown, where)
        };
    }
}
