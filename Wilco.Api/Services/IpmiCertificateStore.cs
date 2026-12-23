using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Auth;
using Wilco.Api.Data;

namespace Wilco.Api.Services;

/// <summary>Fingerprints of the IPMI certificates: recorded on first contact, refusal noted and audited, new certificate accepted.</summary>
internal interface IIpmiCertificateStore
{
    /// <summary>Records the fingerprint on the first successful contact; never over an already recorded fingerprint.</summary>
    Task PinAsync(string datacenterId, string node, string fingerprint, CancellationToken ct);

    /// <summary>Notes the other fingerprint presented (connection refused); audited once per new fingerprint.</summary>
    Task RecordChangedAsync(DatacenterRecord datacenter, string node, string presented, CancellationToken ct);

    /// <summary>The recorded certificate is presented again: the other noted fingerprint is cleared. No write if there is none.</summary>
    Task ClearPresentedAsync(string datacenterId, string node, string pinned, CancellationToken ct);

    /// <summary>IPMIs of a datacenter whose presented certificate differs from the recorded one.</summary>
    Task<IReadOnlyList<NodeManagementCardRow>> ChangedAsync(string datacenterId, CancellationToken ct);

    /// <summary>Replaces the recorded fingerprint with the presented and refused one (if it is still that one); audited with both fingerprints.</summary>
    Task<bool> AcceptAsync(DatacenterRecord datacenter, string node, string presented, AppUser user, CancellationToken ct);
}

internal sealed class IpmiCertificateStore(IDbContextFactory<WilcoDbContext> contexts, IAuditService audit, TimeProvider time,
    ILogger<IpmiCertificateStore> logger) : IIpmiCertificateStore
{
    public async Task PinAsync(string datacenterId, string node, string fingerprint, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var now = time.GetUtcNow();
        // Conditional update: parallel readings on first contact record only one fingerprint.
        var pinned = await db.NodeManagementCards
            .Where(c => c.DatacenterId == datacenterId && c.Node == node && c.CertificateFingerprint == null)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.CertificateFingerprint, fingerprint).SetProperty(c => c.CertificatePinnedAt, now), ct);
        if (pinned > 0)
            logger.LogInformation("Empreinte du certificat de l'IPMI de {Node} retenue ({Fingerprint})", node, fingerprint);
    }

    public async Task RecordChangedAsync(DatacenterRecord datacenter, string node, string presented, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        if (await db.NodeManagementCards.AsNoTracking().FirstOrDefaultAsync(c => c.DatacenterId == datacenter.Id && c.Node == node, ct) is not { } row
            || IpmiCertificateRules.Same(row.PresentedFingerprint, presented))
            return;
        // Conditional update (like PinAsync): parallel readings of the same card all see the old fingerprint; only one
        // writes the new one, hence a single audit line per new fingerprint.
        var (seen, now) = (row.PresentedFingerprint, time.GetUtcNow());
        if (await db.NodeManagementCards.Where(c => c.DatacenterId == datacenter.Id && c.Node == node && c.PresentedFingerprint == seen)
                .ExecuteUpdateAsync(s => s.SetProperty(c => c.PresentedFingerprint, presented).SetProperty(c => c.PresentedAt, now), ct) == 0)
            return;
        logger.LogWarning("Certificat de l'IPMI de {Node} changé : {Presented} au lieu de {Pinned}, connexion refusée", node, presented, row.CertificateFingerprint);
        await audit.LogAsync(AppUser.System, AuditActions.NodeIpmiCertificate, AuditEntityTypes.Node, node, new AuditContext
        {
            EntityName = node, Datacenter = datacenter, Success = false,
            Detail = AuditDetail.Of(nameof(Messages.AuditText_Ipmi_CertificateRefused), row.CertificateFingerprint ?? "", presented)
        });
    }

    public async Task ClearPresentedAsync(string datacenterId, string node, string pinned, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        // Conditional: nothing if no foreign fingerprint is noted, or if the recorded fingerprint changed in the meantime ("Accept").
        var cleared = await db.NodeManagementCards
            .Where(c => c.DatacenterId == datacenterId && c.Node == node && c.CertificateFingerprint == pinned && c.PresentedFingerprint != null)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.PresentedFingerprint, (string?)null).SetProperty(c => c.PresentedAt, (DateTimeOffset?)null), ct);
        if (cleared > 0)
            logger.LogInformation("Certificat retenu de l'IPMI de {Node} de nouveau présenté : l'autre empreinte notée est effacée", node);
    }

    public async Task<IReadOnlyList<NodeManagementCardRow>> ChangedAsync(string datacenterId, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        return await db.NodeManagementCards.AsNoTracking()
            .Where(c => c.DatacenterId == datacenterId && c.PresentedFingerprint != null && c.CertificateFingerprint != null)
            .OrderBy(c => c.Node).ToListAsync(ct);
    }

    public async Task<bool> AcceptAsync(DatacenterRecord datacenter, string node, string presented, AppUser user, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        if (await db.NodeManagementCards.FirstOrDefaultAsync(c => c.DatacenterId == datacenter.Id && c.Node == node, ct) is not { } row
            || !IpmiCertificateRules.Same(row.PresentedFingerprint, presented))
            return false;
        var previous = row.CertificateFingerprint ?? "";
        (row.CertificateFingerprint, row.CertificatePinnedAt, row.PresentedFingerprint, row.PresentedAt) = (row.PresentedFingerprint, time.GetUtcNow(), null, null);
        await db.SaveChangesAsync(ct);
        await audit.LogAsync(user, AuditActions.NodeIpmiCertificate, AuditEntityTypes.Node, node, new AuditContext
        {
            EntityName = node, Datacenter = datacenter, Detail = AuditDetail.Of(nameof(Messages.AuditText_Ipmi_CertificateAccepted), previous, presented)
        });
        return true;
    }
}
