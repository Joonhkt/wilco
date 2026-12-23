using Entities.Models;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Data;

namespace Wilco.Api.Services;

/// <summary>Last HTTPS certificate sent by the interface ("Self-signed interface" health item).</summary>
public interface IWebCertificateStore
{
    Task<WebCertificateStateDto?> GetAsync(CancellationToken ct);

    Task SaveAsync(WebCertificateStateDto state, CancellationToken ct);

    /// <summary>Forgets the retained state: the interface no longer serves HTTPS, the health item has nothing more to say.</summary>
    Task ClearAsync(CancellationToken ct);
}

internal sealed class WebCertificateStore(IDbContextFactory<WilcoDbContext> contexts, TimeProvider time, ILogger<WebCertificateStore> logger) : IWebCertificateStore
{
    public async Task<WebCertificateStateDto?> GetAsync(CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        return await db.WebCertificates.AsNoTracking().Where(r => r.Id == 1).Select(r => new WebCertificateStateDto
        {
            SelfSigned = r.SelfSigned, Subject = r.Subject, Issuer = r.Issuer, NotAfter = r.NotAfter, Fingerprint = r.Fingerprint, ReportedAt = r.ReportedAt
        }).FirstOrDefaultAsync(ct);
    }

    public async Task ClearAsync(CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        await db.WebCertificates.Where(r => r.Id == 1).ExecuteDeleteAsync(ct);
    }

    public async Task SaveAsync(WebCertificateStateDto state, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = await db.WebCertificates.FirstOrDefaultAsync(r => r.Id == 1, ct);
        var changed = row is null || row.Fingerprint != state.Fingerprint;
        if (row is null)
            db.WebCertificates.Add(row = new WebCertificateRow { Subject = state.Subject, Issuer = state.Issuer, Fingerprint = state.Fingerprint });
        (row.SelfSigned, row.Subject, row.Issuer, row.NotAfter, row.Fingerprint, row.ReportedAt) =
            (state.SelfSigned, state.Subject, state.Issuer, state.NotAfter, state.Fingerprint, time.GetUtcNow());
        await db.SaveChangesAsync(ct);
        if (changed)
            logger.LogInformation("Certificat de l'interface reçu : {Subject}, {Kind}, valable jusqu'au {NotAfter:yyyy-MM-dd}, empreinte {Fingerprint}", state.Subject,
                state.SelfSigned ? "auto-signé" : "signé par " + state.Issuer, state.NotAfter, state.Fingerprint);
    }
}
