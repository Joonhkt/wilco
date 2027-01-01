using System.Globalization;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Services;

/// <summary>
///     "IPMI certificate changed": "Accept the new certificate" replaces the retained fingerprint with the one presented and refused.
///     Infra admin only, under the datacenter arming, audited with both fingerprints (code 2354); never done on its own.
/// </summary>
internal sealed class IpmiCertificateAcceptFix(IDatacenterRepository datacenters, IProxmoxClientFactory clients, IIpmiCertificateStore certificates) : IHealthFix
{
    public IReadOnlyCollection<string> Checks { get; } = [HealthCheckIds.IpmiCertificate];
    public bool IsSafeAuto => false;
    public bool IsDeletion => false;

    private async Task<NodeManagementCardRow?> FindAsync(HealthFixContext context, CancellationToken ct) =>
        (await certificates.ChangedAsync(context.TargetId, ct)).FirstOrDefault(r => string.Equals(r.Node, context.Subject, StringComparison.Ordinal));

    private static bool IsAdminInfra(AppUser user) => user.Roles.Contains(UserRoles.DevOps, StringComparer.Ordinal);

    public async Task<HealthFixDiagnosis> DiagnoseAsync(HealthFixContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (await FindAsync(context, ct) is not { } row)
            return new HealthFixDiagnosis(HealthFixService.CauseOf(context.Finding), Blocker: Messages.Sante_Fix_Ipmi_Gone);
        var cause = string.Format(CultureInfo.CurrentCulture, Messages.Sante_Fix_Ipmi_Cause, row.Node);
        var pinned = row.CertificateFingerprint ?? "";
        var presented = row.PresentedFingerprint ?? "";
        HealthFixComparisonDto[] comparisons =
        [
            new(Messages.Sante_Fix_Ipmi_Pinned, pinned, presented, row.CertificatePinnedAt, false),
            new(Messages.Sante_Fix_Ipmi_Presented, presented, pinned, row.PresentedAt, true)
        ];
        var target = string.Format(CultureInfo.CurrentCulture, Messages.Sante_Fix_Ipmi_Target, row.Node);
        return new HealthFixDiagnosis(cause, Messages.Sante_Fix_Ipmi_Gesture, "bi-shield-check", target,
            IsAdminInfra(context.User) ? null : Messages.Sante_Fix_Ipmi_AdminOnly, comparisons, presented);
    }

    public async Task<OperationResult> ApplyAsync(HealthFixContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!IsAdminInfra(context.User))
            throw ApiException.Forbidden(Messages.Sante_Fix_Ipmi_AdminOnly);
        if (await datacenters.GetAsync(context.TargetId, ct) is not { } datacenter || await FindAsync(context, ct) is not { PresentedFingerprint: { } presented } row)
            throw ApiException.InvalidState(Messages.Sante_Fix_Ipmi_Gone);
        // Only the fingerprint the admin saw gets pinned: a 3rd certificate read since the dialog was opened is refused.
        if (!string.Equals(context.Shown, presented, StringComparison.Ordinal))
            throw ApiException.Conflict(Messages.Sante_Fix_Changed);
        // Datacenter arming veto, like any action on an IPMI.
        await clients.EnsureArmedAsync(datacenter, context.User, OperationCodes.ForAudit(AuditActions.NodeIpmiCertificate, null), ct);
        if (!await certificates.AcceptAsync(datacenter, row.Node, presented, context.User, ct))
            throw ApiException.InvalidState(Messages.Sante_Fix_Ipmi_Gone);
        return new OperationResult();
    }
}
