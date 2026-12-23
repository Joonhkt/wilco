using System.Globalization;
using System.Text.Json;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Data;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Services;

/// <summary>
///     Health page, PBS part: rights of the token of each server, and backup groups with an inconsistent owner (the next
///     backups of these VMs will fail). Called from <see cref="HealthService" />.
/// </summary>
internal sealed partial class HealthService
{
    /// <summary>Family of the PBS items (like the other checks of PBS servers).</summary>
    private static string PbsCategory => Messages.Sante_Category_Pbs;

    /// <summary>
    ///     PBS token missing a read right (Datastore.Audit, Sys.Audit): the PBS page cannot show everything. A missing action
    ///     right (GC, verification) is not reported: it is a read-only choice.
    /// </summary>
    private static IEnumerable<HealthFindingDto> CheckPbsAccess(IReadOnlyList<PbsOverviewDto> servers)
    {
        foreach (var server in servers.Where(s => s is { Reachable: true, Access.PermissionsRead: true }))
        {
            var access = server.Access!;
            if (PbsPrivileges.Summary(access.TokenId, access.Checks) is not { } summary)
                continue;
            yield return new HealthFindingDto
            {
                Severity = HealthSeverity.Warning,
                Check = HealthCheckIds.PbsAccess,
                Category = PbsCategory,
                Title = string.Format(CultureInfo.CurrentCulture, Messages.Pbs_Health_Access, server.Server.Name),
                Detail = summary,
                DatacenterName = server.Server.Name,
                Link = AppLinks.Pbs(server.Server.Id)
            };
        }
    }

    /// <summary>PBS servers whose token cannot read its own rights: "Checks not done".</summary>
    private static IEnumerable<LocalText> PbsAccessSkipped(IReadOnlyList<PbsOverviewDto> servers) =>
        servers.Where(s => s is { Reachable: true, Access.PermissionsRead: false })
            .Select(s => LocalText.Format(() => Messages.Pbs_Health_SkippedAccess, s.Server.Name, (object?)s.Access!.PermissionsErrorText ?? s.Access.PermissionsError));

    /// <summary>
    ///     PBS that serves its default certificate (subject = issuer, as on the Certificates page): information item that leads to the
    ///     Certificates page. A single extra reading per reachable PBS. Token without <c>Sys.Audit</c> (Proxmox answers 403): the item goes
    ///     into "Checks not done" (missing right), like the other checks without a right, without an error in the log.
    /// </summary>
    private async Task<IReadOnlyList<HealthFindingDto>> CheckPbsDefaultCertificateAsync(DatacenterRecord server, List<LocalText> skipped, CancellationToken ct)
    {
        var certificates = await ReadPbsCertificatesAsync(clients.CreateReader(server), time.GetUtcNow(), CertificateWarningDays, CertificateCriticalDays, ct);
        if (certificates is null)
        {
            lock (skipped)
                skipped.Add(LocalText.Format(() => Messages.Pbs_Health_SkippedCertificate, server.Name));
            return [];
        }

        var served = certificates.FirstOrDefault(c => c.Filename == "proxy.pem") ?? (certificates.Count > 0 ? certificates[0] : null);
        if (served is null || served.Subject != served.Issuer)
            return [];
        return HealthTexts.InEachLanguage(() => new[]
        {
            new HealthFindingDto
            {
                Severity = HealthSeverity.Info, Check = HealthCheckIds.NodeCertificateDefault, Subject = server.Name, Category = Messages.Sante_Category_Certificates,
                Title = string.Format(CultureInfo.CurrentCulture, Messages.Health_NodeCertificateDefault, server.Name), Detail = Messages.Health_NodeCertificateDefault_Detail,
                DatacenterName = server.Name, Link = "/certificates"
            }
        });
    }

    /// <summary>Certificates served by the PBS; null if Proxmox answers 403 (token without <c>Sys.Audit</c>): missing right, not an error.</summary>
    internal static async Task<IReadOnlyList<NodeCertificateDto>?> ReadPbsCertificatesAsync(ProxmoxClient reader, DateTimeOffset now, int warningDays,
        int criticalDays, CancellationToken ct)
    {
        try
        {
            return NodeParsers.Certificates(await reader.GetAsync<JsonElement>("nodes/localhost/certificates/info", ct: ct), now, warningDays, criticalDays);
        }
        catch (ProxmoxApiException ex) when (ex.ProxmoxStatus == StatusCodes.Status403Forbidden)
        {
            return null;
        }
    }

    /// <summary>
    ///     Groups whose owner is not the user of the PVE storage that backs up into them (one item per datastore): critical
    ///     if a recent vzdump failure confirms it ("backup owner check failed"), warning otherwise.
    /// </summary>
    private async Task<IReadOnlyList<HealthFindingDto>> CheckPbsOwnersAsync(IReadOnlyList<PbsOverviewDto> servers, CancellationToken ct)
    {
        var alerts = await pbs.GetOwnerAlertsAsync(servers, ct);
        var max = MaxItems;
        return HealthTexts.InEachLanguage(() => alerts
            .GroupBy(a => (a.Server.Id, a.Store))
            .Select(g =>
            {
                var first = g.First();
                var confirmed = g.Any(a => a.Group.OwnerAlert!.ConfirmedByTask);
                return new HealthFindingDto
                {
                    Severity = confirmed ? HealthSeverity.Critical : HealthSeverity.Warning,
                    Check = HealthCheckIds.PbsOwner,
                    Subject = first.Store,
                    Category = PbsCategory,
                    Title = g.Count() == 1 ? Messages.Pbs_Health_OwnerOne : string.Format(CultureInfo.CurrentCulture, Messages.Pbs_Health_Owner, g.Count()),
                    Detail = Messages.Pbs_Health_OwnerDetail,
                    DatacenterName = first.Server.Name,
                    Link = AppLinks.Pbs(first.Server.Id, first.Store) + "&filter=owner",
                    Items = g.Take(max).Select(a => OwnerItem(a.Group)).ToList()
                };
            }));
    }

    /// <summary>
    ///     Groups whose last backup is abnormally smaller than the previous one: one item per datastore, warning;
    ///     <c>pbs.taille.chute</c> threshold.
    /// </summary>
    private async Task<IReadOnlyList<HealthFindingDto>> CheckPbsSizeDropsAsync(IReadOnlyList<PbsOverviewDto> servers, CancellationToken ct)
    {
        var percent = (int)settings.GetInteger(PbsSettings.SizeDropPercent);
        var drops = await pbs.GetSizeDropsAsync(servers, percent, ct);
        var max = MaxItems;
        return HealthTexts.InEachLanguage(() => drops
            .GroupBy(a => (a.Server.Id, a.Store))
            .Select(g =>
            {
                var first = g.First();
                return new HealthFindingDto
                {
                    Severity = HealthSeverity.Warning,
                    Check = HealthCheckIds.PbsSizeDrop,
                    Subject = first.Store,
                    Category = PbsCategory,
                    Title = g.Count() == 1 ? Messages.Pbs_Health_SizeDropOne : string.Format(CultureInfo.CurrentCulture, Messages.Pbs_Health_SizeDrop, g.Count()),
                    Detail = string.Format(CultureInfo.CurrentCulture, Messages.Pbs_Health_SizeDropDetail, percent),
                    DatacenterName = first.Server.Name,
                    Link = AppLinks.Pbs(first.Server.Id, first.Store),
                    Items = g.Take(max).Select(a => SizeDropItem(a.Group, percent)).ToList()
                };
            }));
    }

    private static HealthItemDto SizeDropItem(PbsGroupDto group, int percent)
    {
        var match = group.Match;
        var label = $"{group.BackupType}/{group.BackupId}" + (match.Name is { } name ? $" ({name}, {match.DatacenterName})" : "");
        return new HealthItemDto
        {
            Label = label,
            Link = match is { DatacenterId: { } dc, VmId: { } vmId } ? AppLinks.Guest(dc, vmId, "backups") : null,
            Note = string.Format(CultureInfo.CurrentCulture, Messages.Pbs_Health_SizeDropNote, DisplayFormat.Bytes(group.LastSize ?? 0),
                DisplayFormat.Bytes(group.PreviousSize ?? 0), PbsContentRules.SizeDrop(group.LastSize, group.PreviousSize, percent), PbsContentRules.NamespaceLabel(group.Namespace))
        };
    }

    private static HealthItemDto OwnerItem(PbsGroupDto group)
    {
        var alert = group.OwnerAlert!;
        var match = group.Match;
        var label = $"{group.BackupType}/{group.BackupId}" + (match.Name is { } name ? $" ({name}, {match.DatacenterName})" : "");
        return new HealthItemDto
        {
            Label = label,
            Link = match is { DatacenterId: { } dc, VmId: { } vmId } ? AppLinks.Guest(dc, vmId, "backups") : null,
            Note = string.Format(CultureInfo.CurrentCulture, Messages.Pbs_Health_OwnerNote, alert.Owner, alert.ExpectedOwner, alert.Storage ?? "—",
                PbsContentRules.NamespaceLabel(group.Namespace))
        };
    }
}
